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

static class HistoryDeletionChecks
{
    public static async Task Run(Action<bool, string> check, string root, DateTime now)
    {
        using (var fixture = new Fixture(Path.Combine(root, "scoped"), now))
        {
            var plate = fixture.Observation("plate", 0);
            var face = fixture.Observation("face", 1);
            var first = fixture.Scenario("first", 60, plate, face);
            var second = fixture.Scenario("second", 61, plate);
            var unrelated = fixture.Scenario("unrelated", 62, face);
            var legacy = fixture.Store.Append(new() { OccurredAtUtc = now });
            int before = fixture.Store.ReadLatest(100).Count;
            try { fixture.Store.Delete(null, null, "Scenairo"); throw new Exception("Invalid kind was accepted"); }
            catch (ArgumentException) { }
            try { fixture.Store.Delete(now.AddDays(1), now); throw new Exception("Reversed dates were accepted"); }
            catch (ArgumentException) { }
            try { fixture.Store.DeleteEvent(" "); throw new Exception("Blank ID was accepted"); }
            catch (ArgumentException) { }
            check(fixture.Store.ReadLatest(100).Count == before, "Invalid deletion inputs must never broaden into deleting all history");
            check(fixture.Store.DeleteEvent("missing-record").Count == 0, "Missing ID must not delete any other record");

            var removed = fixture.Store.Delete(now.AddSeconds(60), now.AddSeconds(60), "sCeNaRiO", "platefaceassociation");
            check(removed.SequenceEqual([first.EventId]), "Scenario deletion must honor kind, scenario type and inclusive timestamps together");
            check(fixture.Store.Get(plate.EventId) is not null && fixture.Store.Get(face.EventId) is not null, "Deleting a trigger record must preserve all referenced processing records");
            check(fixture.Store.Get(second.EventId) is not null && fixture.Store.Get(unrelated.EventId) is not null, "Deleting one trigger must preserve other triggers sharing observations");
            check(!fixture.Store.HasCompletion(first) && fixture.Store.HasCompletion(second), "Deleted trigger completion state must be cleaned without affecting other scenarios");

            removed = fixture.Store.Delete(now, now, "Detection", "PlateOnly");
            check(removed.ToHashSet().SetEquals([plate.EventId, second.EventId]), "Deleting processing history must cascade to linked triggers outside the date and scenario filters");
            check(fixture.Store.Get(face.EventId) is not null && fixture.Store.Get(unrelated.EventId) is not null && fixture.Store.Get(legacy.EventId) is not null, "Processing deletion must preserve unrelated processing, triggers and legacy history");
            check(fixture.Store.ReadPendingInvocationJobs(now.AddDays(1)).Single().EventId == unrelated.EventId, "Cascaded trigger deletion must also remove pending invocation jobs");
            check(fixture.ForeignKeysValid(), "Cascading deletion must leave no broken references");
            removed = fixture.Store.Delete(null, null, "Legacy");
            check(removed.SequenceEqual([legacy.EventId]) && fixture.Store.Get(face.EventId) is not null, "Legacy history must be independently deletable");
            removed = fixture.Store.Delete(null, null, "Scenario");
            check(removed.SequenceEqual([unrelated.EventId]) && fixture.Store.Get(face.EventId) is not null, "Deleting all triggers must retain processing history");
            check(fixture.Store.Delete(null, null).SequenceEqual([face.EventId]), "Unfiltered deletion must retain its existing all-history behavior");
            check(fixture.DependentRows() == 0 && fixture.ForeignKeysValid(), "All dependent indexes, sightings and delivery state must be removed after clearing history");
        }

        // Exercise the actual HTTP handlers on a loopback-only server with an
        // isolated database and disposable artifact files; no runtime/cameras.
        using var httpFixture = new Fixture(Path.Combine(root, "http"), now);
        var observation = httpFixture.Observation("plate", 0);
        var companion = httpFixture.Observation("face", 1);
        var trigger = httpFixture.Scenario("api-trigger", 20, observation, companion);
        var shared = httpFixture.Scenario("api-shared", 21, observation);
        var optional = httpFixture.Scenario("api-optional", 22, companion, observation);
        var independent = httpFixture.Observation("palm", 2);
        var survivingTrigger = httpFixture.Scenario("api-survivor", 23, independent);
        string artifact = Path.Combine(httpFixture.Paths.ArtifactDirectory, observation.EventId, "sample.jpg");
        Directory.CreateDirectory(Path.GetDirectoryName(artifact)!);
        await File.WriteAllBytesAsync(artifact, [1, 2, 3]);
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { Args = [], ContentRootPath = httpFixture.Paths.Root });
        builder.Logging.ClearProviders();
        builder.WebHost.ConfigureKestrel(server => server.Listen(IPAddress.Loopback, 0));
        builder.Services.AddSingleton(httpFixture.Store);
        builder.Services.AddSingleton(new ArtifactStore(httpFixture.Paths));
        builder.Services.AddSingleton<EventDeletionService>();
        builder.Services.AddHostedService(services => services.GetRequiredService<EventDeletionService>());
        await using var app = builder.Build();
        ServiceApi.MapEventDeletion(app);
        await app.StartAsync();
        try
        {
            var address = app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.Single();
            using var client = new HttpClient { BaseAddress = new Uri(address) };
            foreach (string query in new[] { "recordKind=typo", "fromUtc=not-a-date", $"fromUtc={Uri.EscapeDataString(now.AddDays(1).ToString("O"))}&toUtc={Uri.EscapeDataString(now.ToString("O"))}" })
            {
                using var response = await client.DeleteAsync($"/api/v1/events?{query}");
                check(response.StatusCode == HttpStatusCode.BadRequest && httpFixture.Store.ReadLatest(100).Count == 7, "Invalid HTTP deletion filters must return 400 without deleting history");
            }
            using (var response = await client.DeleteAsync($"/api/v1/events?recordKind=Scenario&scenario=PlateFaceAssociation&fromUtc={Uri.EscapeDataString(now.AddSeconds(20).ToString("O"))}&toUtc={Uri.EscapeDataString(now.AddSeconds(20).ToString("O"))}"))
            {
                var body = await response.Content.ReadFromJsonAsync<JsonObject>();
                check(response.IsSuccessStatusCode && body?["deletedCount"]?.GetValue<int>() == 1 && httpFixture.Store.Get(trigger.EventId) is null, "HTTP bulk deletion must apply type, scenario and date filters");
                check(File.Exists(artifact) && httpFixture.Store.Get(observation.EventId) is not null, "Trigger deletion must retain images owned by its processing records");
            }
            using (var response = await client.DeleteAsync($"/api/v1/events/{observation.Sequence}"))
            {
                var body = await response.Content.ReadFromJsonAsync<JsonObject>();
                check(response.IsSuccessStatusCode && body?["deletedCount"]?.GetValue<int>() == 3, "Single-record API deletion must count the processing record and all dependent triggers");
                check(httpFixture.Store.Get(shared.EventId) is null && httpFixture.Store.Get(optional.EventId) is null, "Every referenced trigger, including one using a supplementary observation, must cascade");
                check(!File.Exists(artifact), "Deleting processing history must remove its owned artifact files");
                check(httpFixture.Store.Get(companion.EventId) is not null && httpFixture.Store.Get(survivingTrigger.EventId) is not null, "Single-record deletion must preserve unrelated observations and triggers");
                check(httpFixture.ForeignKeysValid(), "HTTP deletion must leave reference integrity intact");
            }
            using (var response = await client.DeleteAsync("/api/v1/events/missing-id"))
                check(response.StatusCode == HttpStatusCode.NotFound, "Single-record deletion must return 404 for a missing event");
            using (var response = await client.DeleteAsync($"/api/v1/events/{survivingTrigger.EventId}"))
                check(response.IsSuccessStatusCode && httpFixture.Store.Get(independent.EventId) is not null, "Single trigger deletion by ID must never delete its source detection");
        }
        finally { await app.StopAsync(); }
    }

    private sealed class Fixture : IDisposable
    {
        public ServicePaths Paths { get; }
        public EventStore Store { get; }
        private readonly DateTime _now;
        public Fixture(string root, DateTime now) { Paths = new(root); Paths.EnsureDirectories(); Store = new(Paths); _now = now; }
        public DetectionEventEnvelope Observation(string kind, int seconds)
        {
            var value = Store.Append(new()
            {
                RecordKind = "Detection", EventType = "TestDetection", Scenario = kind == "plate" ? "PlateOnly" : "FaceRecognition",
                OccurredAtUtc = _now.AddSeconds(seconds), Source = new() { ["cameraId"] = "test-camera" },
                Components = new() { [kind] = new JsonObject { ["kind"] = kind } },
            }, "observation-" + seconds);
            Store.TouchSighting(value, value.OccurredAtUtc, seconds, "test-session");
            return value;
        }
        public DetectionEventEnvelope Scenario(string id, int seconds, params DetectionEventEnvelope[] observations)
        {
            var value = Store.Append(new()
            {
                RecordKind = "Scenario", EventId = id, ScenarioId = id, Scenario = "PlateFaceAssociation", OccurredAtUtc = _now.AddSeconds(seconds),
                DetectionIds = observations.ToDictionary(item => item.Components.Keys.Single(), item => item.Sequence),
                Trigger = new() { ["matchingTriggerKeys"] = new JsonObject { ["test-trigger"] = id } },
            }, "scenario-" + id, [new InvocationDefinition { Id = "test-invocation", Enabled = true }]);
            Store.TouchSighting(value, value.OccurredAtUtc, seconds, "test-session");
            return value;
        }
        public bool ForeignKeysValid()
        {
            using var db = new SqliteConnection($"Data Source={Store.DatabasePath}"); db.Open();
            using var sql = db.CreateCommand(); sql.CommandText = "PRAGMA foreign_key_check;";
            using var reader = sql.ExecuteReader(); return !reader.Read();
        }
        public long DependentRows()
        {
            using var db = new SqliteConnection($"Data Source={Store.DatabasePath}"); db.Open();
            using var sql = db.CreateCommand();
            sql.CommandText = "SELECT (SELECT COUNT(*) FROM ScenarioDetections) + (SELECT COUNT(*) FROM ScenarioCompletions) + (SELECT COUNT(*) FROM RecordSightings) + (SELECT COUNT(*) FROM DetectionHistory) + (SELECT COUNT(*) FROM TriggerHistory) + (SELECT COUNT(*) FROM InvocationJobs) + (SELECT COUNT(*) FROM InvocationLogs);";
            return Convert.ToInt64(sql.ExecuteScalar());
        }
        public void Dispose() => Store.Dispose();
    }
}
