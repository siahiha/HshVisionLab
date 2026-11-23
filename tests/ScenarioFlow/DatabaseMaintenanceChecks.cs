using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using HshDetectionEngin.Identity;
using HshDetectionService;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

static class DatabaseMaintenanceChecks
{
    public static async Task Run(Action<bool, string> check, string root)
    {
        Directory.CreateDirectory(root);
        var settings = new DatabaseMaintenanceSettings { Enabled = true, MinimumFreeMb = 1, MinimumFreePercent = 1 };
        var now = new DateTimeOffset(2026, 11, 23, 4, 0, 0, TimeSpan.Zero);
        check(settings.NextRun(now, null, TimeZoneInfo.Utc) == new DateTimeOffset(now.Date.AddHours(3), TimeSpan.Zero), "First scheduled run must catch up today's missed time");
        check(settings.NextRun(now, now, TimeZoneInfo.Utc) == new DateTimeOffset(now.Date.AddDays(1).AddHours(3), TimeSpan.Zero), "A completed or failed attempt must not run repeatedly on the same day");
        settings.IntervalDays = 7;
        check(settings.NextRun(now, now, TimeZoneInfo.Utc) == new DateTimeOffset(now.Date.AddDays(7).AddHours(3), TimeSpan.Zero), "Weekly schedule must preserve local time");
        settings.Enabled = false;
        check(settings.NextRun(now, null, TimeZoneInfo.Utc) is null, "Disabled schedule must never run automatically");
        settings.Enabled = true;

        var paths = new ServicePaths(Path.Combine(root, "new-stores")); paths.EnsureDirectories();
        using (var events = new EventStore(paths))
        using (var identities = IdentityDatabase.Load(paths.IdentityDatabasePath))
        {
            check(SqliteDatabaseMaintenance.Inspect("events", events.DatabasePath).AutoVacuum == 2, "New event stores must support incremental shrinking");
            check(SqliteDatabaseMaintenance.Inspect("identity", identities.DatabasePath).AutoVacuum == 2, "New identity stores must support incremental shrinking");
        }

        // Keep the application's connection open throughout every maintenance run.
        foreach (bool legacy in new[] { true, false })
        {
            string path = Path.Combine(root, legacy ? "legacy.db" : "incremental.db");
            using var application = Seed(path, legacy);
            var before = SqliteDatabaseMaintenance.Inspect("events", path);
            check(before.FreeBytes > 8 * 1024 * 1024, "Fixture must contain substantial free pages");
            var reports = new List<DatabaseFileStatus>();
            var reads = 0;
            var timer = Stopwatch.StartNew();
            var job = Task.Run(() => SqliteDatabaseMaintenance.Shrink("events", path, settings, true, reports.Add, CancellationToken.None));
            while (!job.IsCompleted)
            {
                check(Scalar(application, "SELECT COUNT(*) FROM Data") == 128, "Concurrent reads must preserve records");
                reads++;
                await Task.Delay(10);
            }
            var result = await job;
            check(result.State == "Completed", $"Shrink must finish for {(legacy ? "NONE" : "INCREMENTAL")}: {result.State}/{result.Error}");
            check(result.SizeBytes < before.SizeBytes / 2 && result.ReclaimedBytes > 8 * 1024 * 1024, "Shrink must physically reclaim space while application connection stays open");
            check(result.AutoVacuum == 2, "Legacy conversion must leave incremental vacuum enabled");
            Execute(application, "INSERT INTO Data(Id,Body) VALUES(9999,zeroblob(16384));");
            check(Scalar(application, "SELECT COUNT(*) FROM Data WHERE Id=9999") == 1, "Original application connection must remain writable after shrink");
            check(Scalar(application, "SELECT COUNT(*) FROM Child") == 128 && Scalar(application, "SELECT COUNT(*) FROM pragma_foreign_key_check") == 0, "Relationships must survive shrinking");
            check(Text(application, "PRAGMA integrity_check") == "ok", "Shrunk database must pass SQLite integrity check");
            check(reads > 0, "Reader concurrency must actually be exercised");
            Console.WriteLine($"Maintenance {(legacy ? "conversion" : "incremental")}: {before.SizeBytes / 1024} -> {result.SizeBytes / 1024} KiB, {timer.ElapsedMilliseconds} ms");
        }

        using (var application = Seed(Path.Combine(root, "busy.db"), false))
        {
            using var transaction = application.BeginTransaction();
            var timer = Stopwatch.StartNew();
            var result = await SqliteDatabaseMaintenance.Shrink("events", application.DataSource, settings, true, _ => { }, CancellationToken.None);
            check(result.State == "Deferred" && result.Error == "database_busy", "An active writer must defer maintenance");
            check(timer.Elapsed < TimeSpan.FromSeconds(4), "Maintenance must not wait indefinitely for a busy writer");
            transaction.Rollback();
        }

        using (var application = Seed(Path.Combine(root, "cancel.db"), false))
        {
            using var cancellation = new CancellationTokenSource();
            cancellation.CancelAfter(80);
            var result = await SqliteDatabaseMaintenance.Shrink("events", application.DataSource, settings, true, _ => { }, cancellation.Token);
            check(result.State == "Cancelled", "Incremental shrink must honour cancellation between small batches");
            check(Scalar(application, "SELECT COUNT(*) FROM Data") == 128 && Text(application, "PRAGMA integrity_check") == "ok", "Cancellation must retain all live rows and integrity");
            var resumed = await SqliteDatabaseMaintenance.Shrink("events", application.DataSource, settings, true, _ => { }, CancellationToken.None);
            check(resumed.State == "Completed", "Cancelled maintenance must be resumable");
        }

        using (var application = Seed(Path.Combine(root, "threshold.db"), false))
        {
            var largeThreshold = new DatabaseMaintenanceSettings { MinimumFreeMb = 1024 };
            var result = await SqliteDatabaseMaintenance.Shrink("events", application.DataSource, largeThreshold, false, _ => { }, CancellationToken.None);
            check(result.State == "Skipped" && result.FreeBytes > 8 * 1024 * 1024, "Scheduled run must honour minimum free space");
        }
        using (var application = Seed(Path.Combine(root, "cancel-vacuum.db"), true, 512, 262144, 384))
        {
            using var cancellation = new CancellationTokenSource();
            var result = await Task.Run(() => SqliteDatabaseMaintenance.Shrink("events", application.DataSource, settings, true,
                _ => cancellation.CancelAfter(30), cancellation.Token));
            check(result.State == "Cancelled", "The one-time legacy rebuild must be cancellable inside SQLite");
            check(Scalar(application, "SELECT COUNT(*) FROM Data") == 384 && Text(application, "PRAGMA integrity_check") == "ok", "Interrupted legacy rebuild must roll back without data loss");
            Execute(application, "INSERT INTO Data(Id,Body) VALUES(9999,zeroblob(100));");
            check(Scalar(application, "SELECT COUNT(*) FROM Data") == 385, "Legacy writer must recover after interrupted VACUUM");
        }
        using (var application = Seed(Path.Combine(root, "reader.db"), false))
        using (var readerConnection = new SqliteConnection($"Data Source={application.DataSource};Cache=Private;Pooling=False"))
        {
            readerConnection.Open();
            using var query = readerConnection.CreateCommand(); query.CommandText = "SELECT * FROM Data";
            using (var reader = query.ExecuteReader())
            {
                check(reader.Read(), "WAL fixture must have an active reader");
                var result = await SqliteDatabaseMaintenance.Shrink("events", application.DataSource, settings, true, _ => { }, CancellationToken.None);
                check(result.State == "Deferred" && result.Error == "checkpoint_busy", "A pinned WAL must not be reported as physically reclaimed");
            }
            var retry = await SqliteDatabaseMaintenance.Shrink("events", application.DataSource, settings, true, _ => { }, CancellationToken.None);
            check(retry.WalBytes == 0 && retry.SizeBytes < 4 * 1024 * 1024, "Next run must reclaim the WAL once the reader releases it");
        }
        string missing = Path.Combine(root, "missing.db");
        check((await SqliteDatabaseMaintenance.Shrink("identity", missing, settings, true, _ => { }, CancellationToken.None)).State == "Missing" && !File.Exists(missing), "Maintenance must never create missing databases");
        await HttpChecks(check, Path.Combine(root, "http"));
    }

    private static async Task HttpChecks(Action<bool, string> check, string root)
    {
        var paths = new ServicePaths(root); paths.EnsureDirectories();
        using var application = Seed(paths.EventDatabasePath, false);
        var settings = new ServiceSettingsStore(paths);
        var original = settings.Service;
        original.DatabaseMaintenance.Identity = false;
        settings.SaveService(original, original.Revision);
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { Args = [], ContentRootPath = root });
        builder.Logging.ClearProviders();
        builder.WebHost.ConfigureKestrel(server => server.Listen(IPAddress.Loopback, 0));
        builder.Services.AddSingleton(paths); builder.Services.AddSingleton(settings);
        builder.Services.AddSingleton<DatabaseMaintenanceService>();
        builder.Services.AddHostedService(sp => sp.GetRequiredService<DatabaseMaintenanceService>());
        await using var app = builder.Build();
        DatabaseMaintenanceApi.Map(app);
        await app.StartAsync();
        try
        {
            var address = app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.Single();
            using var client = new HttpClient { BaseAddress = new Uri(address), Timeout = TimeSpan.FromSeconds(5) };
            var config = new DatabaseMaintenanceSettings { Identity = false, Enabled = false, IntervalDays = 7, LocalTime = "04:15" };
            using var saved = await client.PutAsJsonAsync("/api/v1/database-maintenance", new { revision = settings.Service.Revision, settings = config });
            check(saved.IsSuccessStatusCode && settings.Service.DatabaseMaintenance.IntervalDays == 7, "Dedicated settings endpoint must persist schedule without reloading cameras");
            check(settings.Service.Security.ApiKey == original.Security.ApiKey, "Maintenance settings must preserve unrelated configuration");
            using var stale = await client.PutAsJsonAsync("/api/v1/database-maintenance", new { revision = 0, settings = config });
            check(stale.StatusCode == HttpStatusCode.Conflict, "Stale settings updates must be rejected");
            using var started = await client.PostAsync("/api/v1/database-maintenance/run", null);
            check(started.StatusCode == HttpStatusCode.Accepted, "Manual shrink must start asynchronously");
            using var duplicate = await client.PostAsync("/api/v1/database-maintenance/run", null);
            check(duplicate.StatusCode == HttpStatusCode.Conflict, "Concurrent shrink requests must not overlap");
            var timer = Stopwatch.StartNew();
            using var status = await client.GetAsync("/api/v1/database-maintenance");
            check(status.IsSuccessStatusCode && timer.Elapsed < TimeSpan.FromSeconds(1), "Status API must stay responsive during maintenance");
            using var cancelled = await client.PostAsync("/api/v1/database-maintenance/cancel", null);
            check(cancelled.IsSuccessStatusCode, "Cancel API must remain responsive");
            var maintenance = app.Services.GetRequiredService<DatabaseMaintenanceService>();
            var deadline = DateTime.UtcNow.AddSeconds(5);
            while (maintenance.Status.IsRunning && DateTime.UtcNow < deadline) await Task.Delay(10);
            check(maintenance.Status.State == "Cancelled", "Cancel API must stop the active job");
            await maintenance.StopAsync(CancellationToken.None);
            using var restored = new DatabaseMaintenanceService(paths, settings, Microsoft.Extensions.Logging.Abstractions.NullLogger<DatabaseMaintenanceService>.Instance);
            check(restored.Status.State == "Cancelled" && restored.Status.FinishedAtUtc.HasValue, "Last result must survive service restart");
            var loaded = new ServiceSettingsStore(paths);
            check(loaded.Service.DatabaseMaintenance.LocalTime == "04:15" && !loaded.Service.DatabaseMaintenance.Enabled, "Schedule must survive settings reload");
        }
        finally { await app.StopAsync(); }

        var service = settings.Service;
        service.DatabaseMaintenance.Enabled = true;
        service.DatabaseMaintenance.LocalTime = "00:00";
        settings.SaveService(service, service.Revision);
        using var scheduler = new DatabaseMaintenanceService(paths, settings, Microsoft.Extensions.Logging.Abstractions.NullLogger<DatabaseMaintenanceService>.Instance);
        await scheduler.StartAsync(CancellationToken.None);
        var scheduledDeadline = DateTime.UtcNow.AddSeconds(8);
        var previousStart = scheduler.Status.StartedAtUtc;
        while (scheduler.Status.StartedAtUtc == previousStart && DateTime.UtcNow < scheduledDeadline) await Task.Delay(20);
        while (scheduler.Status.IsRunning && DateTime.UtcNow < scheduledDeadline) await Task.Delay(20);
        check(scheduler.Status.StartedAtUtc != previousStart, "An enabled due schedule must actually start a job without an HTTP request");
        check(scheduler.Status.NextRunAtUtc > DateTimeOffset.UtcNow, "Scheduled attempt must advance the next run");
        await scheduler.StopAsync(CancellationToken.None);
        using var restarted = new DatabaseMaintenanceService(paths, settings, Microsoft.Extensions.Logging.Abstractions.NullLogger<DatabaseMaintenanceService>.Instance);
        check(restarted.Status.NextRunAtUtc == scheduler.Status.NextRunAtUtc, "Restart must preserve the next scheduled run");
    }

    private static SqliteConnection Seed(string path, bool legacy, int rows = 1024, int blobBytes = 16384, int liveRows = 128)
    {
        var db = new SqliteConnection($"Data Source={path};Pooling=False;Cache=Shared"); db.Open();
        Execute(db, $"PRAGMA auto_vacuum={(legacy ? 0 : 2)}; PRAGMA journal_mode=WAL; PRAGMA foreign_keys=ON;");
        Execute(db, $"""
            CREATE TABLE Data(Id INTEGER PRIMARY KEY,Body BLOB NOT NULL);
            CREATE TABLE Child(Id INTEGER PRIMARY KEY, ParentId INTEGER NOT NULL REFERENCES Data(Id));
            WITH RECURSIVE n(x) AS (VALUES(1) UNION ALL SELECT x+1 FROM n WHERE x<{rows})
            INSERT INTO Data SELECT x,zeroblob({blobBytes}) FROM n;
            INSERT INTO Child SELECT Id,Id FROM Data WHERE Id<={liveRows};
            DELETE FROM Data WHERE Id>{liveRows};
            PRAGMA wal_checkpoint(TRUNCATE);
            """);
        return db;
    }
    private static void Execute(SqliteConnection db, string text) { using var sql = db.CreateCommand(); sql.CommandText = text; sql.ExecuteNonQuery(); }
    private static long Scalar(SqliteConnection db, string text) { using var sql = db.CreateCommand(); sql.CommandText = text; return Convert.ToInt64(sql.ExecuteScalar()); }
    private static string? Text(SqliteConnection db, string text) { using var sql = db.CreateCommand(); sql.CommandText = text; return sql.ExecuteScalar()?.ToString(); }
}
