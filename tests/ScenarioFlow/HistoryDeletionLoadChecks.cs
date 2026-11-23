using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using HshDetectionService;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

static class HistoryDeletionLoadChecks
{
    public static async Task Run(Action<bool, string> check, string root)
    {
        CheckBatches(check, Path.Combine(root, "batches"));
        var paths = new ServicePaths(root);
        paths.EnsureDirectories();
        using var store = new EventStore(paths);
        // Use bulk SQL only to seed disposable history quickly. The measured
        // deletion runs through the real HTTP handler and EventStore.
        using (var db = new SqliteConnection($"Data Source={store.DatabasePath};Foreign Keys=True"))
        {
            db.Open();
            using var seed = db.CreateCommand();
            seed.CommandText = """
                BEGIN;
                WITH RECURSIVE n(x) AS (VALUES(1) UNION ALL SELECT x+1 FROM n WHERE x<2000)
                INSERT INTO DetectionEvents(Sequence,EventId,EventType,Scenario,OccurredAtUtc,PayloadJson,RecordKind,CameraId)
                SELECT x,'processing-'||x,'PlateDetected','PlateOnly','2026-01-01T00:00:00.0000000Z','{}','Detection','test' FROM n;
                INSERT INTO DetectionEvents(Sequence,EventId,EventType,Scenario,OccurredAtUtc,PayloadJson,RecordKind,CameraId)
                SELECT Sequence+2000,'scenario-'||Sequence,'ScenarioMatched','PlateFaceAssociation',OccurredAtUtc,'{}','Scenario','test' FROM DetectionEvents WHERE RecordKind='Detection';
                INSERT INTO ScenarioCompletions SELECT 'completion-'||Sequence,Sequence FROM DetectionEvents WHERE RecordKind='Scenario';
                INSERT INTO ScenarioDetections SELECT Sequence,'plate',Sequence-2000 FROM DetectionEvents WHERE RecordKind='Scenario';
                WITH RECURSIVE n(x) AS (VALUES(1) UNION ALL SELECT x+1 FROM n WHERE x<10000)
                INSERT INTO DetectionEvents(Sequence,EventId,EventType,Scenario,OccurredAtUtc,PayloadJson,RecordKind,CameraId)
                SELECT x+4000,'legacy-'||x,'Legacy','PlateOnly','2026-01-01T00:00:00.0000000Z','{}','Legacy','test' FROM n;
                INSERT INTO InvocationJobs(EventSequence,EventId,InvocationId,Status,CreatedAtUtc)
                SELECT Sequence,EventId,'first','Completed',OccurredAtUtc FROM DetectionEvents WHERE RecordKind!='Detection';
                INSERT INTO InvocationJobs(EventSequence,EventId,InvocationId,Status,CreatedAtUtc)
                SELECT Sequence,EventId,'second','Completed',OccurredAtUtc FROM DetectionEvents WHERE RecordKind='Scenario';
                INSERT INTO InvocationLogs(JobId,EventSequence,EventId,InvocationId,InvocationName,StepOrder,Status,Attempt,StartedAtUtc,Method,Target,RequestPayload)
                SELECT JobId,EventSequence,EventId,InvocationId,'test',1,'Completed',1,CreatedAtUtc,'POST','test',hex(zeroblob(1024)) FROM InvocationJobs;
                COMMIT;
                """;
            seed.ExecuteNonQuery();
            // Simulate an existing installation with the old schema. Opening
            // the upgraded store must add both indexes without changing data.
            seed.CommandText = "DROP INDEX IX_InvocationLogs_JobId; DROP INDEX IX_ScenarioCompletions_EventSequence;";
            seed.ExecuteNonQuery();
        }
        using (var upgraded = new EventStore(paths)) check(upgraded.CurrentSequence() == 14000, "Schema upgrade must retain existing history while adding cascade indexes");
        using (var db = new SqliteConnection($"Data Source={store.DatabasePath}"))
        {
            db.Open();
            foreach (var lookup in new[] { "InvocationLogs WHERE JobId=1", "ScenarioCompletions WHERE EventSequence=1" })
            {
                using var plan = db.CreateCommand(); plan.CommandText = "EXPLAIN QUERY PLAN SELECT rowid FROM " + lookup;
                using var reader = plan.ExecuteReader();
                check(reader.Read() && reader.GetString(3).Contains("SEARCH", StringComparison.Ordinal), "Foreign-key cascade lookup must seek an index instead of scanning all dependent rows: " + lookup);
            }
        }
        Console.WriteLine("History deletion load: disposable history seeded; starting HTTP deletion and concurrent status probes.");
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { Args = [], ContentRootPath = root });
        builder.Logging.ClearProviders();
        builder.WebHost.ConfigureKestrel(server => server.Listen(IPAddress.Loopback, 0));
        builder.Services.AddSingleton(store);
        builder.Services.AddSingleton(new ArtifactStore(paths));
        builder.Services.AddSingleton<EventDeletionService>();
        builder.Services.AddHostedService(services => services.GetRequiredService<EventDeletionService>());
        await using var app = builder.Build();
        ServiceApi.MapEventDeletion(app);
        // This is the EventStore access performed by the service status route.
        app.MapGet("/probe", () => store.CurrentSequence());
        await app.StartAsync();
        try
        {
            var address = app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.Single();
            using var client = new HttpClient { BaseAddress = new Uri(address), Timeout = TimeSpan.FromSeconds(90) };
            await client.GetStringAsync("/probe");
            var clock = Stopwatch.StartNew();
            Task<HttpResponseMessage> deletion = client.DeleteAsync("/api/v1/events?recordKind=Scenario");
            var latencies = new List<double>();
            do
            {
                await Task.Delay(10);
                var probe = Stopwatch.StartNew();
                await client.GetStringAsync("/probe");
                latencies.Add(probe.Elapsed.TotalMilliseconds);
            } while (!deletion.IsCompleted);
            using var response = await deletion;
            var body = await response.Content.ReadFromJsonAsync<JsonObject>();
            Console.WriteLine($"History deletion load: 2000 scenarios, 14000 logs; delete={clock.Elapsed.TotalMilliseconds:F0}ms, max-status-wait={latencies.Max():F0}ms, probes={latencies.Count}");
            check(response.IsSuccessStatusCode && body?["deletedCount"]?.GetValue<int>() == 2000, "Bulk HTTP deletion must remove every selected scenario at volume");
            check(latencies.Max() < 1500, "History deletion must not hold the shared event-store lock for seconds and freeze service status");
            using var db = new SqliteConnection($"Data Source={store.DatabasePath};Foreign Keys=True"); db.Open();
            using var verify = db.CreateCommand();
            verify.CommandText = "SELECT (SELECT COUNT(*) FROM DetectionEvents WHERE RecordKind='Detection')=2000 AND (SELECT COUNT(*) FROM DetectionEvents WHERE RecordKind='Legacy')=10000 AND (SELECT COUNT(*) FROM InvocationLogs)=10000;";
            check(Convert.ToInt32(verify.ExecuteScalar()) == 1, "Bulk scenario deletion must preserve processing and unrelated legacy invocation logs");
            verify.CommandText = "PRAGMA foreign_key_check;";
            using var reader = verify.ExecuteReader();
            check(!reader.Read(), "Large deletion must leave no dangling references");
        }
        finally { await app.StopAsync(); }
    }

    private static void CheckBatches(Action<bool, string> check, string root)
    {
        using var store = new EventStore(new ServicePaths(root));
        DetectionEventEnvelope Observation(string id) => store.Append(new() {
            EventId = id, RecordKind = "Detection", Scenario = "PlateOnly", OccurredAtUtc = DateTime.UtcNow,
            Source = new() { ["cameraId"] = "test", ["taskId"] = "plate-task" },
            Components = new() { ["plate"] = new JsonObject { ["plateText"] = id } },
        });
        DetectionEventEnvelope Scenario(string id, DetectionEventEnvelope observation) => store.Append(new() {
            EventId = id, RecordKind = "Scenario", ScenarioId = id, Scenario = "PlateOnly", OccurredAtUtc = DateTime.UtcNow,
            DetectionIds = new() { ["plate"] = observation.Sequence },
        });
        var observations = Enumerable.Range(1, 5).Select(i => Observation("plate-" + i)).ToArray();
        foreach (var observation in observations) Scenario("scenario-" + observation.EventId, observation);
        long watermark = store.CurrentSequence();
        var first = store.DeleteBatch(null, null, "Detection", null, new(TaskId: "plate-task"), 0, watermark, 1);
        check(first.EventIds.Count == 2 && first.LastSequence == observations[0].Sequence,
            "Batch cursor must follow selected processing rows, not the higher IDs of cascaded scenarios");
        check(store.Get(observations[1].EventId) is not null, "One batch must release the store while later matching rows still exist");
        var newObservation = Observation("new-arrival");
        var newDependent = Scenario("late-linked-scenario", observations[1]);
        long cursor = first.LastSequence;
        var deleted = first.EventIds.ToList();
        while (cursor < watermark)
        {
            var batch = store.DeleteBatch(null, null, "Detection", null, new(TaskId: "plate-task"), cursor, watermark, 1);
            if (batch.EventIds.Count == 0) break;
            cursor = batch.LastSequence;
            deleted.AddRange(batch.EventIds);
        }
        check(deleted.Count == 11 && deleted.Distinct().Count() == 11, "Batched processing deletion must remove all selected roots and their dependencies exactly once");
        check(store.Get(newObservation.EventId) is not null, "The fixed deletion watermark must preserve independent arrivals during deletion");
        check(store.Get(newDependent.EventId) is null, "Dependent scenarios must cascade even when created after the deletion watermark");
    }
}
