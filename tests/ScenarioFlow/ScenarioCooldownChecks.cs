using System.Text.Json.Nodes;
using HshDetectionService;

static class ScenarioCooldownChecks
{
    public static void Run(Action<bool, string> check, string root, DateTime now)
    {
        var paths = new ServicePaths(root);
        var profile = new ClientSubscriptionProfile
        {
            Id = "plate-axis", Mode = "Plate", FaceRequired = true,
            CooldownSeconds = 1200, WindowMs = 1500
        };
        DetectionEventEnvelope Observation(string kind, int seconds, string? person = null, int track = 1, string plate = "TEST-PLATE") => new()
        {
            RecordKind = "Detection", EventId = Guid.NewGuid().ToString("N"),
            OccurredAtUtc = now.AddSeconds(seconds),
            Source = new JsonObject { ["cameraId"] = "camera-a", ["roiId"] = "roi-a", ["sourceFrameSequence"] = seconds + 1 },
            Components = new()
            {
                [kind] = new JsonObject
                {
                    ["kind"] = kind, ["roiId"] = "roi-a", ["trackId"] = track,
                    ["trackingSessionId"] = "session-a", ["processingTaskId"] = kind,
                    ["plateText"] = kind == "plate" ? plate : null,
                    ["recognitionStatus"] = person is null ? "Unknown" : "Matched",
                    ["recognition"] = new JsonObject { ["personId"] = person }
                }
            }
        };
        DetectionEventEnvelope Complete(EventStore store, int seconds, string? person = null, int track = 1, string plateText = "TEST-PLATE")
        {
            var plate = store.Append(Observation("plate", seconds, plate: plateText));
            var face = store.Append(Observation("face", seconds, person, track));
            return ScenarioEngine.Complete(profile, face, [plate, face], true)!;
        }
        string key;
        using (var store = new EventStore(paths))
        {
            var first = Complete(store, 0, "person-a");
            key = ScenarioEngine.CooldownKey(first);
            store.Append(first, key);
            check(ScenarioEngine.CooldownKey(store.Get(first.EventId)!) == key,
                "Persisted axis cooldown metadata must survive reference hydration");
            var again = Complete(store, 1, "person-b", 22);
            check(ScenarioEngine.CooldownKey(again) == key, "Plate-axis cooldown must ignore changed mandatory face identity and track");
            check(store.FindRecentHistoryRecord(ScenarioEngine.CooldownKey(again), again.OccurredAtUtc.AddSeconds(-1200))?.EventId == first.EventId,
                "1200-second plate-axis cooldown must find the existing scenario despite a changed face");
            var unknown = Complete(store, 2, track: 23);
            var retracked = Complete(store, 3, track: 24);
            check(ScenarioEngine.CooldownKey(unknown) == key && ScenarioEngine.CooldownKey(retracked) == key,
                "Unknown face tracks must not bypass a plate-axis cooldown");
            var otherPlate = Complete(store, 4, "person-a", plateText: "OTHER-PLATE");
            check(ScenarioEngine.CooldownKey(otherPlate) != key, "Different plates must remain eligible during another plate's cooldown");
            check(store.FindRecentHistoryRecord(ScenarioEngine.CooldownKey(otherPlate), otherPlate.OccurredAtUtc.AddSeconds(-1200)) is null,
                "A different plate must not be suppressed by the first plate");
            var lonePlate = store.Append(Observation("plate", 5));
            check(ScenarioEngine.Complete(profile, lonePlate, [lonePlate], true) is null,
                "Face remains mandatory for completing a plate-axis scenario");
            foreach (string mode in new[] { "KnownFace", "Palm", "KnownPalm" })
            {
                string kind = mode == "KnownFace" ? "face" : "palm";
                var axis = new ClientSubscriptionProfile { Id = mode, Mode = mode, PlateRequired = true };
                var person = store.Append(Observation(kind, 5, "person-a"));
                var companionA = store.Append(Observation("plate", 5));
                var companionB = store.Append(Observation("plate", 5, plate: "OTHER-PLATE"));
                var scenarioA = ScenarioEngine.Complete(axis, person, [person, companionA], true)!;
                var scenarioB = ScenarioEngine.Complete(axis, person, [person, companionB], true)!;
                check(ScenarioEngine.CooldownKey(scenarioA) == ScenarioEngine.CooldownKey(scenarioB),
                    "Face/palm axis cooldown must also ignore changed mandatory companion identities");
            }
            var all = new ClientSubscriptionProfile { Id = "pair", Mode = "All", PlateRequired = true, FaceRequired = true };
            var pairA = ScenarioEngine.Complete(all, lonePlate, [lonePlate, store.Append(Observation("face", 5, "person-a"))], true)!;
            var pairB = ScenarioEngine.Complete(all, lonePlate, [lonePlate, store.Append(Observation("face", 5, "person-b"))], true)!;
            check(ScenarioEngine.CooldownKey(pairA) != ScenarioEngine.CooldownKey(pairB),
                "Scenarios without an explicit axis retain mandatory-combination cooldown semantics");
        }
        using (var reopened = new EventStore(paths))
        {
            var within = Complete(reopened, 1199, track: 999);
            check(ScenarioEngine.CooldownKey(within) == key && reopened.FindRecentHistoryRecord(key, within.OccurredAtUtc.AddSeconds(-1200)) is not null,
                "Plate-axis cooldown must survive restart and suppress repeats at 1199 seconds");
            var boundary = Complete(reopened, 1200, "person-c");
            check(reopened.FindRecentHistoryRecord(ScenarioEngine.CooldownKey(boundary), boundary.OccurredAtUtc.AddSeconds(-1200)) is null,
                "Plate-axis cooldown must re-arm at exactly 1200 seconds");
        }
    }
}
