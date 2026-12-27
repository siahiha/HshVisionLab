using System.Diagnostics;
using Microsoft.Data.Sqlite;

namespace HshDetectionService;

/// <summary>
/// Never uses a store's connection/gate. Private cache preserves WAL readers;
/// short transactions, VM interruption and a cooperative run budget limit writer delays.
/// </summary>
public static class SqliteDatabaseMaintenance
{
    public static readonly TimeSpan StatementBudget = TimeSpan.FromSeconds(2);
    public static readonly TimeSpan RunBudget = TimeSpan.FromMinutes(5);

    private static SqliteConnection Open(string path)
    {
        var db = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = path,
            Mode = SqliteOpenMode.ReadWrite,
            Cache = SqliteCacheMode.Private,
            Pooling = false,
            DefaultTimeout = 1
        }.ToString());
        try
        {
            db.Open();
            Execute(db, "PRAGMA cache_size=-2048; PRAGMA temp_store=FILE; PRAGMA busy_timeout=100;");
            return db;
        }
        catch
        {
            db.Dispose();
            throw;
        }
    }

    public static DatabaseFileStatus Inspect(string id, string path)
    {
        if (!File.Exists(path)) return new(id, Path.GetFileName(path), "Missing");
        try
        {
            using var db = Open(path);
            return Read(db, id, path) with { State = "Ready" };
        }
        catch (SqliteException ex)
        {
            return new(id, Path.GetFileName(path), ex.SqliteErrorCode is 5 or 6 ? "Deferred" : "Failed", Error: ErrorCode(ex));
        }
        catch (IOException) { return new(id, Path.GetFileName(path), "Failed", Error: "file_access"); }
        catch (UnauthorizedAccessException)
        {
            return new(id, Path.GetFileName(path), "Failed", Error: "file_access");
        }
    }

    public static async Task<DatabaseFileStatus> Shrink(
        string id,
        string path,
        DatabaseMaintenanceSettings settings,
        bool manual,
        Action<DatabaseFileStatus> report,
        CancellationToken token)
    {
        var before = Inspect(id, path);
        if (before.State != "Ready") return before;
        var current = before with { BeforeBytes = before.SizeBytes + before.WalBytes, State = "Running" };
        var elapsed = Stopwatch.StartNew();
        report(current);
        try
        {
            token.ThrowIfCancellationRequested();
            using var db = Open(path);
            bool eligible = before.FreeBytes > 0 && (manual ||
                (before.FreeBytes >= settings.MinimumFreeMb * 1024L * 1024 &&
                 before.FreeBytes * 100d / Math.Max(1, before.LogicalBytes) >= settings.MinimumFreePercent));
            if (eligible)
            {
                // Changing NONE to INCREMENTAL requires one rebuild. Abort and
                // defer if it cannot finish within the same short writer budget.
                // SQLite rolls back an interrupted VACUUM atomically.
                if (before.AutoVacuum == 0)
                    Bounded(db, "PRAGMA auto_vacuum=INCREMENTAL; VACUUM;", token);
                else
                {
                    Execute(db, "PRAGMA auto_vacuum=INCREMENTAL;");
                    long initialFree = Scalar(db, "freelist_count");
                    long removed = 0;
                    int batches = 0;
                    while (removed < initialFree && elapsed.Elapsed < RunBudget)
                    {
                        token.ThrowIfCancellationRequested();
                        long free = Scalar(db, "freelist_count");
                        if (free == 0) break;
                        Bounded(db, $"PRAGMA incremental_vacuum({Math.Min(256, initialFree - removed)});", token);
                        long remaining = Scalar(db, "freelist_count");
                        removed += Math.Max(1, free - remaining);
                        if (++batches % 16 == 0)
                        {
                            Bounded(db, "PRAGMA wal_checkpoint(PASSIVE);", token);
                            report(Measure(db, current, path, "Running"));
                        }
                        await Task.Delay(20, token);
                    }
                }
            }
            // TRUNCATE is best-effort: another reader may pin the WAL. Its busy
            // result is surfaced, never interpreted as a successful disk reclaim.
            int busy = Checkpoint(db, token);
            current = Measure(db, current, path, eligible ? "Completed" : "Skipped");
            if (busy != 0) return current with { State = "Deferred", Error = "checkpoint_busy" };
            if (eligible && current.FreeBytes >= 4096 && elapsed.Elapsed >= RunBudget)
                return current with { State = "Partial", Error = "time_budget" };
            return current;
        }
        catch (OperationCanceledException) { return Refresh(current, path, "Cancelled"); }
        catch (SqliteException ex)
        {
            string state = token.IsCancellationRequested ? "Cancelled" : ex.SqliteErrorCode is 5 or 6 or 9 ? "Deferred" : "Failed";
            return Refresh(current, path, state) with { Error = state == "Cancelled" ? null : ErrorCode(ex) };
        }
        catch (IOException) { return Refresh(current, path, "Failed") with { Error = "file_access" }; }
        catch (UnauthorizedAccessException) { return current with { State = "Failed", Error = "file_access" }; }
    }

    private static DatabaseFileStatus Refresh(DatabaseFileStatus current, string path, string state)
    {
        var read = Inspect(current.Id, path);
        if (read.State != "Ready") return current with { State = state };
        return read with
        {
            State = state,
            BeforeBytes = current.BeforeBytes,
            ReclaimedBytes = Math.Max(0, current.BeforeBytes!.Value - read.SizeBytes - read.WalBytes)
        };
    }

    private static DatabaseFileStatus Measure(SqliteConnection db, DatabaseFileStatus current, string path, string state)
    {
        var read = Read(db, current.Id, path);
        return read with
        {
            State = state,
            BeforeBytes = current.BeforeBytes,
            ReclaimedBytes = Math.Max(0, current.BeforeBytes!.Value - read.SizeBytes - read.WalBytes)
        };
    }

    private static DatabaseFileStatus Read(SqliteConnection db, string id, string path)
    {
        long pageSize = Scalar(db, "page_size");
        return new(id, Path.GetFileName(path), SizeBytes: FileSize(path), WalBytes: FileSize(path + "-wal"),
            FreeBytes: Scalar(db, "freelist_count") * pageSize, LogicalBytes: Scalar(db, "page_count") * pageSize,
            AutoVacuum: (int)Scalar(db, "auto_vacuum"));
    }

    private static long FileSize(string path) => File.Exists(path) ? new FileInfo(path).Length : 0;

    private static long Scalar(SqliteConnection db, string pragma)
    {
        using var command = db.CreateCommand();
        command.CommandText = "PRAGMA " + pragma;
        return Convert.ToInt64(command.ExecuteScalar());
    }

    private static void Execute(SqliteConnection db, string sql)
    {
        using var command = db.CreateCommand();
        command.CommandText = sql;
        command.ExecuteNonQuery();
    }

    private static void Bounded(SqliteConnection db, string sql, CancellationToken token)
    {
        var timer = Stopwatch.StartNew();
        SQLitePCL.raw.sqlite3_progress_handler(db.Handle, 1000,
            _ => token.IsCancellationRequested || timer.Elapsed >= StatementBudget ? 1 : 0, null);
        try
        {
            token.ThrowIfCancellationRequested();
            Execute(db, sql);
        }
        finally { SQLitePCL.raw.sqlite3_progress_handler(db.Handle, 0, null, null); }
    }

    private static int Checkpoint(SqliteConnection db, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        using var command = db.CreateCommand();
        command.CommandText = "PRAGMA wal_checkpoint(TRUNCATE);";
        using var reader = command.ExecuteReader();
        return reader.Read() ? reader.GetInt32(0) : 1;
    }

    private static string ErrorCode(SqliteException ex) => ex.SqliteErrorCode switch
    {
        5 or 6 => "database_busy",
        9 => "time_budget",
        13 => "disk_full",
        11 or 26 => "database_invalid",
        _ => "database_error"
    };
}
