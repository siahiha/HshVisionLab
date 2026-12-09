using System.Globalization;
using Microsoft.Data.Sqlite;

namespace HshDetectionEngin;

public sealed record ParkingHistoryEvent(long Sequence, string Id, string CameraId, string CameraName,
    string SpotId, string SpotName, string State, DateTime FirstObservedAtUtc, DateTime ConfirmedAtUtc,
    string PeriodId, bool HasPhoto, string TargetType = ParkingTarget.Vehicle);

public sealed record ParkingHistoryPage(IReadOnlyList<ParkingHistoryEvent> Items, long? NextBefore);

public sealed record ParkingPresencePeriod(string PeriodId, string SpotId, string SpotName, string TargetType,
    DateTime? ArrivalUtc, DateTime? DepartureUtc, long? DurationMs, long SpotTotalMs);
public sealed record ParkingPresencePage(IReadOnlyList<ParkingPresencePeriod> Items, long Through, long? NextOffset, long TotalMs);

public sealed record ParkingPresenceGroup(string SpotId, string SpotName, long TotalMs);
public sealed record ParkingPresenceGroupPage(IReadOnlyList<ParkingPresenceGroup> Items, long Through, long? NextOffset, long TotalMs);

public enum ParkingMergeMode { None, ShortEmpty, ShortOccupied, Both }
public readonly record struct ParkingPresenceMerge(ParkingMergeMode Mode, int Minutes)
{
    public const int DefaultMinutes = 5;
}

public sealed class ParkingHistoryStore
{
    private const string CreateCheckpoints = """
        CREATE TABLE IF NOT EXISTS parking_spot_checkpoints (
            camera_id TEXT COLLATE NOCASE NOT NULL, spot_id TEXT NOT NULL,
            target_type TEXT NOT NULL DEFAULT 'vehicle' CHECK(target_type IN ('vehicle','person')),
            state TEXT NOT NULL CHECK(state IN ('occupied','empty')),
            confirmed_at_utc TEXT NOT NULL, period_id TEXT, photo_path TEXT,
            PRIMARY KEY(camera_id, target_type, spot_id)
        );
        """;
    private readonly string _connectionString;
    private readonly string _photoDirectory;
    private readonly object _photoGate = new();
    private long _nextPhotoAttempt;

    public ParkingHistoryStore(string databasePath, string photoDirectory)
    {
        string path = Path.GetFullPath(databasePath);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        _connectionString = new SqliteConnectionStringBuilder { DataSource = path, DefaultTimeout = 5 }.ToString();
        _photoDirectory = Path.GetFullPath(photoDirectory);
        using var connection = Open();
        using var setup = connection.CreateCommand();
        setup.CommandText = "SELECT COUNT(*) FROM sqlite_schema WHERE type='table'";
        bool newDatabase = (long)setup.ExecuteScalar()! == 0;
        setup.CommandText = (newDatabase ? "PRAGMA auto_vacuum=INCREMENTAL;" : "") + """
            PRAGMA journal_mode=WAL;
            CREATE TABLE IF NOT EXISTS parking_spot_events (
                sequence INTEGER PRIMARY KEY AUTOINCREMENT, id TEXT NOT NULL UNIQUE,
                camera_id TEXT COLLATE NOCASE NOT NULL, camera_name TEXT NOT NULL,
                spot_id TEXT NOT NULL, spot_name TEXT NOT NULL,
                state TEXT NOT NULL CHECK(state IN ('occupied','empty')),
                first_observed_at_utc TEXT NOT NULL, confirmed_at_utc TEXT NOT NULL,
                period_id TEXT NOT NULL, photo_path TEXT,
                target_type TEXT NOT NULL DEFAULT 'vehicle' CHECK(target_type IN ('vehicle','person'))
            );
            CREATE INDEX IF NOT EXISTS ix_parking_spot_events_camera_sequence
                ON parking_spot_events(camera_id, sequence DESC);
            CREATE TABLE IF NOT EXISTS parking_pending_photos (photo_path TEXT PRIMARY KEY, jpeg BLOB NOT NULL);
            """ + CreateCheckpoints;
        setup.ExecuteNonQuery();
        using (var transaction = connection.BeginTransaction(deferred: false))
        {
            setup.Transaction = transaction;
            setup.CommandText = "SELECT COUNT(*) FROM pragma_table_info('parking_spot_events') WHERE name='target_type'";
            if ((long)setup.ExecuteScalar()! == 0)
            {
                setup.CommandText = "ALTER TABLE parking_spot_events ADD COLUMN target_type TEXT NOT NULL DEFAULT 'vehicle' CHECK(target_type IN ('vehicle','person'))";
                setup.ExecuteNonQuery();
            }
            setup.CommandText = "SELECT COUNT(*) FROM pragma_table_info('parking_spot_checkpoints') WHERE name='target_type'";
            if ((long)setup.ExecuteScalar()! == 0)
            {
                setup.CommandText = "ALTER TABLE parking_spot_checkpoints RENAME TO parking_checkpoints_legacy;" + CreateCheckpoints + """
                    INSERT INTO parking_spot_checkpoints(camera_id,spot_id,state,confirmed_at_utc,period_id,photo_path)
                    SELECT camera_id,spot_id,state,confirmed_at_utc,period_id,photo_path FROM parking_checkpoints_legacy;
                    DROP TABLE parking_checkpoints_legacy;
                    """;
                setup.ExecuteNonQuery();
            }
            transaction.Commit();
        }

        // The event and its photo bytes commit together. Recover a process exit between
        // that commit and the atomic publication of the JPEG file.
        PublishPendingPhotos(32);
    }

    private SqliteConnection Open()
    {
        var connection = new SqliteConnection(_connectionString);
        connection.Open();
        return connection;
    }

    public IReadOnlyDictionary<string, ParkingSpotState> ReadCheckpoints(ParkingCamera camera)
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT spot_id, state, confirmed_at_utc FROM parking_spot_checkpoints WHERE camera_id=$camera AND target_type=$target";
        command.Parameters.AddWithValue("$camera", camera.Id);
        command.Parameters.AddWithValue("$target", camera.TargetType);
        using var reader = command.ExecuteReader();
        var spots = new Dictionary<string, ParkingSpotState>(StringComparer.Ordinal);
        while (reader.Read())
        {
            string id = reader.GetString(0);
            spots.Add(id, new(id, reader.GetString(1)) { SavedAtUtc = ParseUtc(reader.GetString(2)) });
        }
        return spots;
    }

    public ParkingSample ReadInitialSample(ParkingCamera camera) =>
        ParkingSample.FromCheckpoints(camera, camera.Spots.Length == 0 ? null : ReadCheckpoints(camera));

    public void Apply(ParkingHistoryObservation observation)
    {
        if (observation.State is not ("occupied" or "empty"))
            throw new ArgumentException("Expected a confirmed parking state.", nameof(observation));
        DateTime first = observation.FirstObservedAtUtc.ToUniversalTime();
        DateTime confirmed = observation.ConfirmedAtUtc.ToUniversalTime();
        if (first > confirmed) throw new ArgumentException("Invalid parking observation times.", nameof(observation));
        string confirmation = confirmed.ToString("O", CultureInfo.InvariantCulture);

        using var connection = Open();
        string? photo;
        using (var transaction = connection.BeginTransaction(deferred: false))
        using (var command = connection.CreateCommand())
        {
            command.Transaction = transaction;
            command.Parameters.AddWithValue("$camera", observation.CameraId);
            command.Parameters.AddWithValue("$target", observation.TargetType);
            command.Parameters.AddWithValue("$spot", observation.SpotId);
            command.CommandText = """
                SELECT state, confirmed_at_utc, period_id, photo_path FROM parking_spot_checkpoints
                WHERE camera_id=$camera AND target_type=$target AND spot_id=$spot
                """;
            string? previous = null, lastConfirmation = null, period = null;
            photo = null;
            using (var reader = command.ExecuteReader())
            {
                if (reader.Read())
                {
                    previous = reader.GetString(0);
                    lastConfirmation = reader.GetString(1);
                    period = reader.IsDBNull(2) ? null : reader.GetString(2);
                    photo = reader.IsDBNull(3) ? null : reader.GetString(3);
                }
            }

            if (string.CompareOrdinal(confirmation, lastConfirmation) > 0)
            {
                bool occupied = observation.State == "occupied";
                if (previous != observation.State && occupied)
                {
                    period = Guid.NewGuid().ToString("N");
                    photo = observation.VehicleJpeg is { Length: > 0 } ? period + ".jpg" : null;
                    if (photo is not null)
                    {
                        using var stage = connection.CreateCommand();
                        stage.Transaction = transaction;
                        stage.CommandText = "INSERT INTO parking_pending_photos(photo_path, jpeg) VALUES ($photo, $jpeg)";
                        stage.Parameters.AddWithValue("$photo", photo);
                        stage.Parameters.AddWithValue("$jpeg", observation.VehicleJpeg!);
                        stage.ExecuteNonQuery();
                    }
                }

                command.Parameters.AddWithValue("$confirmed", confirmation);
                command.Parameters.AddWithValue("$state", observation.State);
                command.Parameters.AddWithValue("$period", (object?)period ?? DBNull.Value);
                command.Parameters.AddWithValue("$photo", (object?)photo ?? DBNull.Value);
                if (previous is not null && previous != observation.State)
                {
                    command.CommandText = """
                        INSERT INTO parking_spot_events
                        (id,camera_id,camera_name,spot_id,spot_name,state,first_observed_at_utc,confirmed_at_utc,period_id,photo_path,target_type)
                        VALUES ($id,$camera,$cameraName,$spot,$spotName,$state,$first,$confirmed,$period,$photo,$target)
                        """;
                    command.Parameters.AddWithValue("$id", Guid.NewGuid().ToString("N"));
                    command.Parameters.AddWithValue("$cameraName", observation.CameraName);
                    command.Parameters.AddWithValue("$spotName", observation.SpotName);
                    command.Parameters.AddWithValue("$first", first.ToString("O", CultureInfo.InvariantCulture));
                    command.ExecuteNonQuery();
                }

                command.CommandText = """
                    INSERT INTO parking_spot_checkpoints(camera_id,target_type,spot_id,state,confirmed_at_utc,period_id,photo_path)
                    VALUES ($camera,$target,$spot,$state,$confirmed,$period,$photo)
                    ON CONFLICT(camera_id,target_type,spot_id) DO UPDATE SET state=excluded.state, confirmed_at_utc=excluded.confirmed_at_utc,
                        period_id=excluded.period_id, photo_path=excluded.photo_path
                    """;
                if (!occupied)
                {
                    command.Parameters["$period"].Value = DBNull.Value;
                    command.Parameters["$photo"].Value = DBNull.Value;
                }
                command.ExecuteNonQuery();
            }
            transaction.Commit();
        }
        PublishPendingPhotos(2);
    }

    private static void BindRange(SqliteCommand command, DateTimeOffset? fromUtc, DateTimeOffset? untilUtc)
    {
        command.Parameters.AddWithValue("$from", (object?)fromUtc?.UtcDateTime.ToString("O", CultureInfo.InvariantCulture) ?? DBNull.Value);
        command.Parameters.AddWithValue("$until", (object?)untilUtc?.UtcDateTime.ToString("O", CultureInfo.InvariantCulture) ?? DBNull.Value);
    }

    public ParkingHistoryPage Read(string cameraId, long? before = null, int limit = 50,
        DateTimeOffset? fromUtc = null, DateTimeOffset? untilUtc = null)
    {
        limit = Math.Clamp(limit, 1, 100);
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT sequence,id,camera_id,camera_name,spot_id,spot_name,state,first_observed_at_utc,confirmed_at_utc,
                period_id,photo_path IS NOT NULL,target_type FROM parking_spot_events
            WHERE camera_id=$camera AND sequence < $before
              AND ($from IS NULL OR first_observed_at_utc >= $from)
              AND ($until IS NULL OR first_observed_at_utc < $until)
            ORDER BY sequence DESC LIMIT $limit
            """;
        BindRange(command, fromUtc, untilUtc);
        command.Parameters.AddWithValue("$camera", cameraId);
        command.Parameters.AddWithValue("$before", before ?? long.MaxValue);
        command.Parameters.AddWithValue("$limit", limit + 1);
        using var reader = command.ExecuteReader();
        var items = new List<ParkingHistoryEvent>(limit);
        while (reader.Read())
        {
            if (items.Count == limit) return new(items, items[^1].Sequence);
            items.Add(new(reader.GetInt64(0), reader.GetString(1), reader.GetString(2), reader.GetString(3),
                reader.GetString(4), reader.GetString(5), reader.GetString(6), ParseUtc(reader.GetString(7)),
                ParseUtc(reader.GetString(8)), reader.GetString(9), reader.GetBoolean(10), reader.GetString(11)));
        }
        return new(items, null);
    }

    public ParkingPresencePage ReadPresence(string cameraId, long offset = 0, long? through = null, int limit = 50,
        DateTimeOffset? fromUtc = null, DateTimeOffset? untilUtc = null, string? spotId = null, ParkingPresenceMerge merge = default)
    {
        const string query = """
            , page AS (
                SELECT *,COALESCE(SUM(ms) OVER (PARTITION BY spot_id,target_type),0) AS subtotal
                FROM durations JOIN names USING (spot_id,target_type)
                ORDER BY spot_name COLLATE NOCASE,spot_id,target_type,last_sequence DESC LIMIT $limit OFFSET $offset
            )
            SELECT total,period_id,spot_id,spot_name,target_type,arrival,departure,ms,subtotal
            FROM (SELECT COALESCE(SUM(ms),0) AS total FROM durations) LEFT JOIN page ON 1
            ORDER BY spot_name COLLATE NOCASE,spot_id,target_type,last_sequence DESC
            """;
        var page = QueryPresence(cameraId, offset, through, limit, fromUtc, untilUtc, spotId, merge, query,
            r => new ParkingPresencePeriod(r.GetString(1), r.GetString(2), r.GetString(3), r.GetString(4),
                r.IsDBNull(5) ? null : ParseUtc(r.GetString(5)), r.IsDBNull(6) ? null : ParseUtc(r.GetString(6)),
                r.IsDBNull(7) ? null : r.GetInt64(7), r.GetInt64(8)));
        return new(page.Items, page.Through, page.NextOffset, page.TotalMs);
    }

    public ParkingPresenceGroupPage ReadPresenceGroups(string cameraId, long offset = 0, long? through = null, int limit = 50,
        DateTimeOffset? fromUtc = null, DateTimeOffset? untilUtc = null, ParkingPresenceMerge merge = default)
    {
        const string query = """
            , spot_names AS (
                SELECT spot_id,spot_name,MAX(sequence) FROM events GROUP BY spot_id
            ), groups_by_spot AS (
                SELECT spot_id,COALESCE(SUM(ms),0) AS subtotal FROM durations GROUP BY spot_id
            ), page AS (
                SELECT * FROM groups_by_spot JOIN spot_names USING (spot_id)
                ORDER BY spot_name COLLATE NOCASE,spot_id LIMIT $limit OFFSET $offset
            )
            SELECT total,spot_id,spot_name,subtotal
            FROM (SELECT COALESCE(SUM(subtotal),0) AS total FROM groups_by_spot) LEFT JOIN page ON 1
            ORDER BY spot_name COLLATE NOCASE,spot_id
            """;
        var page = QueryPresence(cameraId, offset, through, limit, fromUtc, untilUtc, null, merge, query,
            r => new ParkingPresenceGroup(r.GetString(1), r.GetString(2), r.GetInt64(3)));
        return new(page.Items, page.Through, page.NextOffset, page.TotalMs);
    }

    private (List<T> Items, long Through, long? NextOffset, long TotalMs) QueryPresence<T>(
        string cameraId, long offset, long? through, int limit, DateTimeOffset? fromUtc, DateTimeOffset? untilUtc,
        string? spotId, ParkingPresenceMerge merge, string query, Func<SqliteDataReader, T> readItem)
    {
        offset = Math.Max(0, offset);
        limit = Math.Clamp(limit, 1, 100);
        using var connection = Open();
        using var transaction = connection.BeginTransaction(deferred: true);
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.Parameters.AddWithValue("$camera", cameraId);
        command.CommandText = "SELECT COALESCE(MAX(sequence),0) FROM parking_spot_events WHERE camera_id=$camera";
        long snapshot = (long)command.ExecuteScalar()!;
        snapshot = Math.Clamp(through ?? snapshot, 0, snapshot);
        connection.CreateFunction<string?, string?, long?>("presence_ms", (start, end) =>
        {
            if (start is null || end is null) return null;
            long ticks = (ParseUtc(end) - ParseUtc(start)).Ticks;
            return ticks < 0 ? null : ticks / TimeSpan.TicksPerMillisecond;
        }, isDeterministic: true);
        string spotFilter = spotId is null ? "" : "AND spot_id=$spot";
        if (spotId is not null) command.Parameters.AddWithValue("$spot", spotId);
        bool merging = merge.Mode != ParkingMergeMode.None && merge.Minutes > 0;
        if (merging)
        {
            command.Parameters.AddWithValue("$thresholdMs", (long)merge.Minutes * 60000);
            command.Parameters.AddWithValue("$mergeEmpty", merge.Mode is ParkingMergeMode.ShortEmpty or ParkingMergeMode.Both);
            command.Parameters.AddWithValue("$mergeOccupied", merge.Mode is ParkingMergeMode.ShortOccupied or ParkingMergeMode.Both);
        }
        // SQLite takes spot_name from the row with MAX(sequence) in each names group.
        command.CommandText = $"""
            WITH events AS (
                SELECT sequence,spot_id,spot_name,target_type,period_id,state,first_observed_at_utc
                FROM parking_spot_events WHERE camera_id=$camera AND sequence <= $through {spotFilter}
            ), names AS (
                SELECT spot_id,target_type,spot_name,MAX(sequence) FROM events GROUP BY spot_id,target_type
            ), { (merging ? MergedPresenceEvents : "") } periods AS (
                SELECT spot_id,target_type,period_id,MAX(sequence) AS last_sequence,
                    MIN(CASE WHEN state='occupied' THEN first_observed_at_utc END) AS arrival,
                    MAX(CASE WHEN state='empty' THEN first_observed_at_utc END) AS departure
                FROM {(merging ? "merged_events" : "events")} GROUP BY spot_id,target_type,period_id
            ), durations AS (
                SELECT *,presence_ms(CASE WHEN arrival < $from THEN $from ELSE arrival END,
                                     CASE WHEN departure > $until THEN $until ELSE departure END) AS ms
                FROM periods
                WHERE ($until IS NULL OR COALESCE(arrival,departure) < $until)
                  AND ($from IS NULL OR departure > $from OR COALESCE(arrival,departure) >= $from
                    OR (departure IS NULL AND $from <= $now))
            )
            """ + query;
        BindRange(command, fromUtc, untilUtc);
        command.Parameters.AddWithValue("$through", snapshot);
        command.Parameters.AddWithValue("$now", DateTime.UtcNow.ToString("O", CultureInfo.InvariantCulture));
        command.Parameters.AddWithValue("$limit", limit + 1);
        command.Parameters.AddWithValue("$offset", offset);
        using var reader = command.ExecuteReader();
        var items = new List<T>(limit);
        long total = 0;
        while (reader.Read())
        {
            total = reader.GetInt64(0);
            if (reader.IsDBNull(1)) break;
            if (items.Count == limit) return (items, snapshot, offset + limit, total);
            items.Add(readItem(reader));
        }
        return (items, snapshot, null, total);
    }

    // Break the sequence at missing or out-of-order transitions. Within a continuous
    // sequence, keep the previous state through short excursions, then pair the
    // surviving transitions using the first arrival's period id.
    private const string MergedPresenceEvents = """
        neighbors AS (
            SELECT *,LAG(state) OVER w AS prev_state,LAG(period_id) OVER w AS prev_id,
                LAG(first_observed_at_utc) OVER w AS prev_time
            FROM events WINDOW w AS (PARTITION BY spot_id,target_type ORDER BY sequence)
        ), segments AS (
            SELECT *,SUM(CASE WHEN state=prev_state OR first_observed_at_utc < prev_time
                OR (prev_state='occupied' AND state='empty' AND period_id<>prev_id) THEN 1 ELSE 0 END)
                OVER (PARTITION BY spot_id,target_type ORDER BY sequence) AS segment
            FROM neighbors
        ), spans AS (
            SELECT *,LEAD(first_observed_at_utc) OVER w AS next_time,FIRST_VALUE(state) OVER w AS first_state
            FROM segments WINDOW w AS (PARTITION BY spot_id,target_type,segment ORDER BY sequence)
        ), sustained AS (
            SELECT *,LAG(state) OVER (PARTITION BY spot_id,target_type,segment ORDER BY sequence) AS prior_kept
            FROM spans WHERE next_time IS NULL OR presence_ms(first_observed_at_utc,next_time) >= $thresholdMs
                OR (state='empty' AND NOT $mergeEmpty) OR (state='occupied' AND NOT $mergeOccupied)
        ), transitions AS (
            SELECT *,LAG(period_id) OVER (PARTITION BY spot_id,target_type,segment ORDER BY sequence) AS paired_id
            FROM sustained WHERE state<>COALESCE(prior_kept,CASE first_state WHEN 'occupied' THEN 'empty' ELSE 'occupied' END)
        ), merged_events AS (
            SELECT sequence,spot_id,target_type,state,first_observed_at_utc,
                CASE WHEN state='empty' THEN COALESCE(paired_id,period_id) ELSE period_id END AS period_id
            FROM transitions
        ),
        """;

    private static DateTime ParseUtc(string value) =>
        DateTime.ParseExact(value, "O", CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind);

    public Stream? OpenPhoto(string eventId)
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT photo_path FROM parking_spot_events WHERE id=$id";
        command.Parameters.AddWithValue("$id", eventId);
        if (command.ExecuteScalar() is not string photo) return null;
        string path = PhotoPath(photo);
        if (ReadFile(path) is { } file) return file;
        PublishPendingPhotos(1, photo);
        if (ReadFile(path) is { } published) return published;
        command.CommandText = "SELECT jpeg FROM parking_pending_photos WHERE photo_path=$photo";
        command.Parameters.AddWithValue("$photo", photo);
        // A concurrent publisher can replace the staged bytes with a file between these reads.
        return command.ExecuteScalar() is byte[] bytes ? new MemoryStream(bytes, writable: false) : ReadFile(path);
    }

    private static FileStream? ReadFile(string path)
    {
        try { return new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
    }

    private string PhotoPath(string photo)
    {
        if (photo.Length != 36 || !photo.EndsWith(".jpg", StringComparison.Ordinal) ||
            !Guid.TryParseExact(photo[..32], "N", out _))
            throw new InvalidDataException("Invalid parking photo name.");
        return Path.Combine(_photoDirectory, photo);
    }

    private void PublishPendingPhotos(int limit, string? requested = null)
    {
        lock (_photoGate)
        {
            if (Environment.TickCount64 < _nextPhotoAttempt) return;
            try
            {
                using var connection = Open();
                using var command = connection.CreateCommand();
                var pending = new List<string>(limit);
                if (requested is null)
                {
                    command.CommandText = "SELECT photo_path FROM parking_pending_photos ORDER BY rowid LIMIT $limit";
                    command.Parameters.AddWithValue("$limit", limit);
                    using var reader = command.ExecuteReader();
                    while (reader.Read()) pending.Add(reader.GetString(0));
                }
                else pending.Add(requested);
                foreach (string photo in pending) Materialize(connection, photo);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or SqliteException)
            {
                // The bytes and event already committed. Keep recording, and throttle
                // publication attempts when the media volume is offline or full.
                _nextPhotoAttempt = Environment.TickCount64 + 5000;
                System.Diagnostics.Trace.TraceWarning("Parking photo publication deferred ({0}).", ex.GetType().Name);
            }
        }
    }

    private void Materialize(SqliteConnection connection, string photo)
    {
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT jpeg FROM parking_pending_photos WHERE photo_path=$photo";
        command.Parameters.AddWithValue("$photo", photo);
        if (command.ExecuteScalar() is not byte[] bytes) return;
        string path = PhotoPath(photo);
        Directory.CreateDirectory(_photoDirectory);
        string temporary = path + ".tmp";
        using (var output = new FileStream(temporary, FileMode.Create, FileAccess.Write, FileShare.None))
        {
            output.Write(bytes);
            output.Flush(flushToDisk: true);
        }
        File.Move(temporary, path, overwrite: true);
        command.CommandText = "DELETE FROM parking_pending_photos WHERE photo_path=$photo";
        command.ExecuteNonQuery();
    }
}
