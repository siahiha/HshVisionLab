using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using HshDetectionService;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

static class HistoryFilterChecks
{
    public static async Task Run(Action<bool, string> check, string root, DateTime now)
    {
        var paths = new ServicePaths(root); paths.EnsureDirectories();
        using var store = new EventStore(paths);
        DetectionEventEnvelope Observation(string kind, string task) => store.Append(new()
        {
            RecordKind = "Detection", Scenario = kind == "plate" ? "PlateOnly" : "FaceRecognition", OccurredAtUtc = now,
            Source = new() { ["taskId"] = task, ["cameraId"] = "camera-a" },
            Components = new() { [kind] = new JsonObject { ["kind"] = kind } }
        });
        DetectionEventEnvelope Scenario(string id, DetectionEventEnvelope plate, DetectionEventEnvelope face, bool suppressed = false) => store.Append(new()
        {
            RecordKind = "Scenario", ScenarioId = id, ScenarioName = "Same display name", Scenario = "PlateFaceAssociation", OccurredAtUtc = now,
            DetectionIds = new() { ["plate"] = plate.Sequence, ["face"] = face.Sequence },
            Trigger = new() { [suppressed ? "suppressedTriggerIds" : "matchingTriggerIds"] = new JsonArray(id == "entry-a" ? "trigger-a" : "trigger-b") }
        });
        var plate1 = Observation("plate", "task-plate-a");
        var face1 = Observation("face", "task-face");
        var first = Scenario("entry-a", plate1, face1);
        var other = Scenario("entry-b", plate1, face1);
        var plate2 = Observation("plate", "task-plate-b");
        var face2 = Observation("face", "task-face");
        var repeated = Scenario("entry-a", plate2, face2, suppressed: true);
        var arrayTask = store.Append(new()
        {
            RecordKind = "Detection", Scenario = "PlateOnly", OccurredAtUtc = now,
            Source = new() { ["taskIds"] = new JsonArray("task-array") }
        });
        // More than an API scan page of unrelated newer observations.
        for (int i = 0; i < 2005; i++) Observation("face", "task-noise");

        var scenarioFilter = new EventHistoryFilter(ScenarioId: "ENTRY-A");
        var triggerFilter = new EventHistoryFilter(TriggerId: "TRIGGER-A");
        var taskFilter = new EventHistoryFilter(TaskId: "TASK-PLATE-A");
        check(store.ReadLatest(1, filter: scenarioFilter).Single().EventId == repeated.EventId, "Scenario identity must be filtered before the latest-page limit");
        check(store.ReadLatestBefore(repeated.Sequence, 1, filter: scenarioFilter).Single().EventId == first.EventId, "Named scenario pagination must preserve exclusive sequence bounds");
        check(store.ReadAfter(first.Sequence, 1, maximumSequence: repeated.Sequence, filter: scenarioFilter).Single().EventId == repeated.EventId, "Filtered replay must preserve its sequence watermark");
        check(store.ReadAfter(repeated.Sequence, 1, filter: scenarioFilter).Count == 0, "Named replay must not leak unrelated records after its cursor");
        check(store.ReadLatest(10, filter: triggerFilter).Select(item => item.EventId).ToHashSet().SetEquals([first.EventId, repeated.EventId]), "Trigger history must include stored matches with notifications suppressed by cooldown");
        check(store.ReadLatest(10, filter: new(ScenarioId: "entry-b", TriggerId: "trigger-a")).Count == 0, "Scenario and trigger filters must intersect, not broaden each other");
        check(store.ReadLatest(10, filter: taskFilter).Single().EventId == plate1.EventId, "Task filtering must return the exact processing task, without related scenarios");
        check(store.ReadLatest(10, filter: new(TaskId: "task-array")).Single().EventId == arrayTask.EventId, "Processing task arrays must remain searchable");
        check(store.ReadLatest(10, "Detection", scenarioFilter).Count == 0, "Conflicting record-kind and identity filters must return no records");
        check(store.ReadLatest(10, filter: new(ScenarioId: "missing' OR 1=1 --")).Count == 0, "Unknown and SQL-like identities must remain literal filters");
        check(store.ReadLatest(1, filter: scenarioFilter).Single().Components.Count == 2, "Filtered combined scenarios must hydrate both original components");

        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { Args = [], ContentRootPath = root });
        builder.Logging.ClearProviders();
        builder.WebHost.ConfigureKestrel(server => server.Listen(IPAddress.Loopback, 0));
        builder.Services.AddSingleton(store);
        builder.Services.AddSingleton(new ServiceSettingsStore(paths));
        builder.Services.AddSingleton(new ArtifactStore(paths));
        builder.Services.AddSingleton<EventDeletionService>();
        builder.Services.AddHostedService(services => services.GetRequiredService<EventDeletionService>());
        await using var app = builder.Build();
        ServiceApi.MapEventHistory(app); ServiceApi.MapEventDeletion(app);
        await app.StartAsync();
        try
        {
            using var client = new HttpClient { BaseAddress = new Uri(app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.Single()) };
            async Task<DetectionEventEnvelope[]> Read(string query) => (await client.GetFromJsonAsync<DetectionEventEnvelope[]>("/api/v1/events?" + query))!;
            var rows = await Read("recordKind=Detection&scenario=PlateOnly&limit=10");
            check(rows.Select(item => item.EventId).ToHashSet().SetEquals([plate1.EventId, plate2.EventId, arrayTask.EventId]), "All plate detections must be found beyond the newest API scan page");
            rows = await Read("recordKind=Scenario&scenarioId=entry-a&limit=1");
            check(rows.Single().EventId == repeated.EventId, "HTTP scenario identity filtering must not depend on current configured definitions");
            rows = await Read("recordKind=Scenario&scenario=PlateFaceAssociation&scenarioId=entry-b&limit=10");
            check(rows.Single().EventId == other.EventId, "Two named scenarios with identical types and names must remain distinguishable by ID");
            rows = await Read($"triggerId=trigger-a&afterSequence={first.Sequence}&limit=1");
            check(rows.Single().EventId == repeated.EventId, "HTTP replay must apply trigger filtering before its limit");
            rows = await Read("taskId=task-plate-a&scenario=PlateOnly&limit=1");
            check(rows.Single().EventId == plate1.EventId, "HTTP task and processing-type filters must combine");
            rows = await Read("scenarioId=missing&limit=1");
            check(rows.Length == 0, "Unknown scenario IDs must never fall back to unfiltered history");

            rows = await Read("recordKind=Detection&afterSequence=0&scenario=PlateOnly&limit=2");
            check(rows.Select(item => item.EventId).SequenceEqual([plate1.EventId, plate2.EventId]),
                "Filtered replay should stop at the limit in ascending sequence order");
            string profiles = Uri.EscapeDataString("""[{"mode":"Plate","includeFace":false}]""");
            rows = await Read($"recordKind=Scenario&clientProfiles={profiles}&clientMode=Palm&limit=2");
            check(rows.Select(item => item.EventId).SequenceEqual([repeated.EventId, other.EventId]) &&
                  rows.All(item => item.Components.ContainsKey("plate") && !item.Components.ContainsKey("face")),
                "Profiles should override legacy mode and project the latest scenarios in descending order");
            rows = await Read($"recordKind=Scenario&clientProfiles=%5Bbroken&clientMode=Plate&afterSequence={first.Sequence}&limit=1");
            check(rows.Single().EventId == other.EventId && rows[0].Components.ContainsKey("face"),
                "An invalid profile list should fall back to the legacy subscription during replay");
            rows = await Read("recordKind=Scenario&clientProfiles=%5B%5D&clientMode=Palm");
            check(rows.Length == 0, "Empty profiles should retain the legacy mode filter");

            using (var response = await client.DeleteAsync("/api/v1/events?recordKind=Scenario&scenarioId=entry-b&triggerId=trigger-a"))
            {
                var result = await response.Content.ReadFromJsonAsync<JsonObject>();
                check(response.IsSuccessStatusCode && result?["deletedCount"]?.GetValue<int>() == 0 && store.Get(other.EventId) is not null, "Bulk deletion must respect the same intersected filters as the grid");
            }
            using (var response = await client.DeleteAsync("/api/v1/events?recordKind=Scenario&scenarioId=entry-a&triggerId=trigger-a"))
            {
                var result = await response.Content.ReadFromJsonAsync<JsonObject>();
                check(response.IsSuccessStatusCode && result?["deletedCount"]?.GetValue<int>() == 2, "Named trigger/scenario deletion must remove only its own records, including suppressed matches");
                check(store.Get(other.EventId) is not null && store.Get(plate1.EventId) is not null && store.Get(face1.EventId) is not null, "Named scenario deletion must preserve other scenarios and source observations");
            }
            using (var response = await client.DeleteAsync("/api/v1/events?recordKind=Detection&scenario=PlateOnly&taskId=task-plate-a"))
            {
                var result = await response.Content.ReadFromJsonAsync<JsonObject>();
                check(response.IsSuccessStatusCode && result?["deletedCount"]?.GetValue<int>() == 2 && store.Get(other.EventId) is null, "Deleting a selected processing task must cascade to its remaining dependent scenario");
                check(store.Get(plate2.EventId) is not null && store.Get(face1.EventId) is not null, "Task-scoped deletion must preserve other processing tasks");
            }
        }
        finally { await app.StopAsync(); }
    }
}
