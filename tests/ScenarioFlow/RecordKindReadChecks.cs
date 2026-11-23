using System.Text.Json.Nodes;
using HshDetectionService;
using Microsoft.Data.Sqlite;

static class RecordKindReadChecks
{
    public static void Run(Action<bool, string> check, string root, DateTime now)
    {
        var paths = new ServicePaths(root); paths.EnsureDirectories();
        using var store = new EventStore(paths);
        DetectionEventEnvelope Observation() => new()
        {
            RecordKind = "Detection", EventId = Guid.NewGuid().ToString("N"), OccurredAtUtc = now,
            Components = new() { ["face"] = new JsonObject { ["kind"] = "Face", ["label"] = "Test face" } }
        };
        DetectionEventEnvelope Scenario(DetectionEventEnvelope face) => new()
        {
            RecordKind = "Scenario", EventId = Guid.NewGuid().ToString("N"), ScenarioId = "test-scenario",
            OccurredAtUtc = now, DetectionIds = new() { ["face"] = face.Sequence }
        };
        var legacy = store.Append(new() { EventId = "legacy-kind-test", OccurredAtUtc = now });
        var firstFace = store.Append(Observation());
        var firstScenario = store.Append(Scenario(firstFace));
        var secondFace = store.Append(Observation());
        var secondScenario = store.Append(Scenario(secondFace));
        DetectionEventEnvelope latestFace = secondFace;
        for (int i = 0; i < 250; i++) latestFace = store.Append(Observation());

        check(store.ReadLatest(2, "Scenario").Select(item => item.EventId).SequenceEqual([secondScenario.EventId, firstScenario.EventId]),
            "Rare scenarios must not be crowded out by newer independent detections");
        check(store.ReadLatest(1, "sCeNaRiO").Single().EventId == secondScenario.EventId,
            "Record-kind API filters must remain case-insensitive");
        check(store.ReadLatestBefore(secondScenario.Sequence, 1, "Scenario").Single().EventId == firstScenario.EventId,
            "Scenario pagination must filter before applying the descending page limit");
        check(store.ReadAfter(firstScenario.Sequence, 1, recordKind: "Scenario").Single().EventId == secondScenario.EventId,
            "Scenario replay must filter before applying the ascending page limit");
        check(store.ReadAfter(firstScenario.Sequence, 2, secondScenario.Sequence, recordKind: "Scenario").Single().EventId == secondScenario.EventId,
            "Filtered replay must respect its inclusive maximum watermark");
        check(store.ReadAfter(secondScenario.Sequence, 2, secondScenario.Sequence, recordKind: "Scenario").Count == 0,
            "Filtered replay must keep its exclusive lower watermark");
        check(store.ReadAfter(0, 10, scenariosOnly: true).Select(item => item.EventId).SequenceEqual([firstScenario.EventId, secondScenario.EventId]),
            "Existing scenarios-only client replay calls must retain their behavior");
        check(store.ReadLatest(1, "Detection").Single().EventId == latestFace.EventId && store.ReadLatestBefore(firstScenario.Sequence, 1, "Detection").Single().EventId == firstFace.EventId,
            "Processing pages must contain only independent detections in the requested sequence range");
        check(store.ReadLatest(2, "legacy").Single().EventId == legacy.EventId,
            "Legacy filters must preserve old history without mixing it into either new display mode");
        check(store.ReadLatest(1).Single().EventId == latestFace.EventId && store.ReadAfter(0, 1).Single().EventId == legacy.EventId,
            "Unfiltered management history must retain its latest and replay ordering");
        check(store.ReadLatest(1, "Scenario").Single().Components.ContainsKey("face"),
            "Filtered scenarios must still hydrate their original observation references");

        // An unrelated malformed raw payload must never be materialized while
        // fetching scenarios: the kind predicate belongs in SQL before LIMIT.
        using (var connection = new SqliteConnection($"Data Source={store.DatabasePath}"))
        {
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = "UPDATE DetectionEvents SET PayloadJson = 'invalid-json' WHERE EventId = $id";
            command.Parameters.AddWithValue("$id", latestFace.EventId);
            command.ExecuteNonQuery();
        }
        check(store.ReadLatest(2, "Scenario").Count == 2 && store.ReadAfter(0, 10, recordKind: "Scenario").Count == 2,
            "Scenario polling and replay must not deserialize unrelated processing history");
    }
}
