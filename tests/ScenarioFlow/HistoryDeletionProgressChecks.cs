using System.Net;
using System.Net.Http.Json;
using HshDetectionService;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

static class HistoryDeletionProgressChecks
{
    public static async Task Run(Action<bool, string> check, string root)
    {
        CheckOldestFirst(check, Path.Combine(root, "order"));
        var paths = new ServicePaths(Path.Combine(root, "http"));
        paths.EnsureDirectories();
        using var store = new EventStore(paths);
        using var db = new SqliteConnection($"Data Source={store.DatabasePath};Foreign Keys=True");
        db.Open();
        using var sql = db.CreateCommand();
        // Reverse insertion and occurrence order so an ID-ordered implementation fails.
        sql.CommandText = """
            WITH RECURSIVE nums(n) AS (VALUES(1) UNION ALL SELECT n+1 FROM nums WHERE n<20000)
            INSERT INTO DetectionEvents(EventId,EventType,Scenario,OccurredAtUtc,PayloadJson,RecordKind)
            SELECT 'ordered-'||n,'test','PlateOnly',strftime('%Y-%m-%dT%H:%M:%f0000Z','2026-01-01','+'||(20000-n)||' seconds'),'{}','Legacy' FROM nums;
            """;
        sql.ExecuteNonQuery();
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { Args = [], ContentRootPath = paths.Root });
        builder.Logging.ClearProviders();
        builder.WebHost.ConfigureKestrel(server => server.Listen(IPAddress.Loopback, 0));
        builder.Services.AddSingleton(store);
        builder.Services.AddSingleton(new ArtifactStore(paths));
        builder.Services.AddSingleton<EventDeletionService>();
        builder.Services.AddHostedService(services => services.GetRequiredService<EventDeletionService>());
        await using var app = builder.Build();
        ServiceApi.MapEventDeletion(app);
        await app.StartAsync();
        try
        {
            var address = app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.Single();
            using var client = new HttpClient { BaseAddress = new Uri(address), Timeout = TimeSpan.FromSeconds(10) };
            foreach (var invalid in new EventDeletionRequest[] { new(RecordKind: "typo"), new(EventId: " "), new(DateTime.UtcNow.AddDays(1), DateTime.UtcNow) })
            {
                using var response = await client.PostAsJsonAsync("/api/v1/event-deletions", invalid);
                check(response.StatusCode == HttpStatusCode.BadRequest, "Invalid async deletion must be rejected before starting a worker");
            }
            var selection = new EventDeletionRequest(RecordKind: "Legacy", OperationId: Guid.NewGuid());
            using var started = await client.PostAsJsonAsync("/api/v1/event-deletions", selection);
            var status = (await started.Content.ReadFromJsonAsync<EventDeletionStatus>())!;
            check(started.StatusCode == HttpStatusCode.Accepted && status.Id == selection.OperationId!.Value.ToString("N"), "Start must promptly return a pollable operation ID");
            using (var duplicate = await client.PostAsJsonAsync("/api/v1/event-deletions", selection))
                check((await duplicate.Content.ReadFromJsonAsync<EventDeletionStatus>())!.Id == status.Id, "Retrying the same start must not create a second deletion");
            using (var conflict = await client.PostAsJsonAsync("/api/v1/event-deletions", selection with { RecordKind = "Detection" }))
                check(conflict.StatusCode == HttpStatusCode.Conflict, "An operation ID must not be reused for a different scope");
            using (var conflict = await client.PostAsJsonAsync("/api/v1/event-deletions", selection with { OperationId = Guid.NewGuid() }))
                check(conflict.StatusCode == HttpStatusCode.Conflict, "Concurrent jobs must not overwrite each other's deletion queues");

            var deadline = DateTime.UtcNow.AddSeconds(10);
            long last = 0;
            do
            {
                status = (await client.GetFromJsonAsync<EventDeletionStatus>($"/api/v1/event-deletions/{status.Id}"))!;
                check(status.ProcessedCount >= last, "Reported deletion progress must be monotonic");
                last = status.ProcessedCount;
                if (status.ProcessedCount > 0) break;
                await Task.Delay(5);
            } while (DateTime.UtcNow < deadline);
            check(status.TotalCount == 20000 && status.ProcessedCount is > 0 and < 20000, "Progress must expose real completed work before the job finishes");
            var arrival = store.Append(new() { EventId = "independent-arrival", RecordKind = "Legacy", OccurredAtUtc = DateTime.UtcNow.AddYears(-10) });
            using var cancel = await client.PostAsync($"/api/v1/event-deletions/{status.Id}/cancel", null);
            check(cancel.IsSuccessStatusCode, "Cancel must be accepted while deletion is running");
            status = await Finish(client, status.Id);
            check(status.State == "Cancelled" && status.DeletedCount is > 0 and < 20000, "Cancellation must preserve completed batches and stop before the remaining history");
            sql.CommandText = "SELECT COUNT(*) FROM DetectionEvents WHERE EventId LIKE 'ordered-%';";
            check(Convert.ToInt64(sql.ExecuteScalar()) + status.DeletedCount == 20000, "Final cancelled count must match committed deletions exactly");
            sql.CommandText = "SELECT MAX(Sequence) FROM DetectionEvents WHERE EventId LIKE 'ordered-%';";
            check(Convert.ToInt64(sql.ExecuteScalar()) == 20000 - status.DeletedCount, "Cancellation must leave only newer records, even when insertion order is reversed");
            check(store.Get(arrival.EventId) is not null, "An older-dated independent arrival after the snapshot must survive");
            await Task.Delay(50);
            check((await client.GetFromJsonAsync<EventDeletionStatus>($"/api/v1/event-deletions/{status.Id}")) == status, "No deletion may continue after cancelled status is acknowledged");
            using (var repeatedCancel = await client.PostAsync($"/api/v1/event-deletions/{status.Id}/cancel", null))
                check((await repeatedCancel.Content.ReadFromJsonAsync<EventDeletionStatus>()) == status, "Cancellation must be idempotent");

            using var single = await client.PostAsJsonAsync("/api/v1/event-deletions", new EventDeletionRequest(EventId: arrival.Sequence.ToString()));
            var singleStatus = (await single.Content.ReadFromJsonAsync<EventDeletionStatus>())!;
            singleStatus = await Finish(client, singleStatus.Id);
            check(singleStatus.State == "Completed" && singleStatus.DeletedCount == 1 && store.Get(arrival.EventId) is null, "Async single deletion must resolve numeric history links");
            using var empty = await client.PostAsJsonAsync("/api/v1/event-deletions", new EventDeletionRequest(RecordKind: "Detection"));
            var emptyStatus = (await empty.Content.ReadFromJsonAsync<EventDeletionStatus>())!;
            emptyStatus = await Finish(client, emptyStatus.Id);
            check(emptyStatus.State == "Completed" && emptyStatus.TotalCount == 0 && emptyStatus.DeletedCount == 0, "An empty selection must complete without hanging progress");
            using var missing = await client.GetAsync("/api/v1/event-deletions/missing");
            check(missing.StatusCode == HttpStatusCode.NotFound, "Unknown operation IDs must return 404");
            Console.WriteLine($"Deletion progress: cancelled after {status.DeletedCount}/20000 records; newer records retained.");
        }
        finally { await app.StopAsync(); }
    }

    private static async Task<EventDeletionStatus> Finish(HttpClient client, string id)
    {
        for (int i = 0; i < 1000; i++)
        {
            var status = (await client.GetFromJsonAsync<EventDeletionStatus>($"/api/v1/event-deletions/{id}"))!;
            if (status.IsFinished) return status;
            await Task.Delay(5);
        }
        throw new TimeoutException("Deletion operation did not finish.");
    }

    private static void CheckOldestFirst(Action<bool, string> check, string root)
    {
        using var store = new EventStore(new ServicePaths(root));
        var now = DateTime.UtcNow;
        DetectionEventEnvelope Add(string id, DateTime time) => store.Append(new() { EventId = id, RecordKind = "Detection", OccurredAtUtc = time });
        var newer = Add("newer-first-insert", now);
        var older = Add("older-last-insert", now.AddDays(-1));
        var tie = Add("same-old-timestamp", older.OccurredAtUtc);
        var scenario = store.Append(new() { EventId = "linked-scenario", RecordKind = "Scenario", ScenarioId = "scenario", OccurredAtUtc = now.AddDays(1), DetectionIds = new() { ["plate"] = older.Sequence } });
        check(store.PrepareDeletion(new(RecordKind: "Detection")) == 3, "Progress denominator must snapshot the filtered selection");
        var late = Add("late-arrival-old-timestamp", now.AddDays(-2));
        var first = store.DeleteQueuedBatch(1);
        check(first.ProcessedCount == 1 && first.EventIds.ToHashSet().SetEquals([older.EventId, scenario.EventId]), "The oldest source and its dependent trigger must be deleted atomically");
        check(store.DeleteQueuedBatch(1).EventIds.SequenceEqual([tie.EventId]), "Equal timestamps must use sequence as a deterministic tie-breaker");
        check(store.DeleteQueuedBatch(1).EventIds.SequenceEqual([newer.EventId]), "Newer source records must be deleted last");
        check(store.DeleteQueuedBatch(1).ProcessedCount == 0 && store.Get(late.EventId) is not null, "Snapshot must not expand to include late arrivals");
        store.ClearDeletionQueue();
    }
}
