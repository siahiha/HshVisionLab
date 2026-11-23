using System.Text.Json.Nodes;
using HshDetectionService;

static class RepeatFlowChecks
{
    public static void Run(Action<bool, string> check, string root, DateTime now)
    {
        var paths = new ServicePaths(root); paths.EnsureDirectories();
        DetectionEventEnvelope Observation(string kind, int seconds, string? person = "person-a", string camera = "camera-a", string roi = "roi-a", string task = "task-a", string session = "session-a", int track = 1)
            => new()
            {
                RecordKind = "Detection", EventId = Guid.NewGuid().ToString("N"), OccurredAtUtc = now.AddSeconds(seconds),
                Source = new JsonObject { ["cameraId"] = camera, ["roiId"] = roi, ["taskId"] = task, ["processingSessionId"] = session, ["sourceFrameSequence"] = (long)(seconds + 100) },
                Components = new() { [kind] = new JsonObject { ["kind"] = char.ToUpperInvariant(kind[0]) + kind[1..], ["roiId"] = roi, ["processingTaskId"] = task, ["trackingSessionId"] = session, ["trackId"] = track,
                    ["componentId"] = Guid.NewGuid().ToString("N"), ["label"] = kind, ["plateText"] = kind == "plate" ? "TEST-PLATE" : null,
                    ["confidence"] = .9, ["recognitionStatus"] = person is null ? "Unknown" : "Matched", ["recognition"] = new JsonObject { ["personId"] = person } } }
            };
        long firstFaceId;
        string firstFaceEventId;
        using (var store = new EventStore(paths))
        {
            var first = store.AppendObservation(Observation("face", 0), 60);
            firstFaceId = first.Record.Sequence; firstFaceEventId = first.Record.EventId;
            check(first.Created, "First processed face must create an independent record");
            var repeat = store.AppendObservation(Observation("face", 5, track: 8), 60);
            check(!repeat.Created && repeat.Record.Sequence == firstFaceId, "Same recognized person with a new track must reuse processing record");
            check(store.ReadLatest(100).Count == 1, "Repeated face must not flood history");
            check(repeat.Record.OccurredAtUtc == now && DetectionRepeatPolicy.ObservedAt(repeat.Record) == now.AddSeconds(5), "Original evidence time stays immutable while latest sighting advances");
            check(repeat.Record.Source["sightingCount"]!.GetValue<long>() == 2, "Repeated observations must increment the original record's counter");
            check(store.Get(firstFaceEventId)!.Source["lastSeenFrameSequence"]!.GetValue<long>() == 105, "Fresh frame information must be durable");
            var plate = store.AppendObservation(Observation("plate", 5), 60).Record;
            var profile = new ClientSubscriptionProfile { Id = "entry", PlateRequired = true, FaceRequired = true, WindowMs = 1000, CooldownSeconds = 30 };
            var recent = store.ReadObservations("camera-a", now.AddSeconds(4));
            check(recent.Any(item => item.Sequence == firstFaceId), "Recent correlation query must include a re-seen old record");
            var scenario = ScenarioEngine.Complete(profile, plate, recent, true)!;
            check(scenario is not null && scenario.DetectionIds["face"] == firstFaceId, "Deduped face must still complete a newly observed plate/face scenario");
            check(scenario!.OccurredAtUtc == now.AddSeconds(5), "Scenario occurrence must reflect fresh sightings rather than original evidence time");
            check(scenario.Source["sourceFrameSequence"]!.GetValue<long>() == 105, "Scenario must report the completing observation frame");
            string scenarioKey = ScenarioEngine.CooldownKey(scenario);
            var optionalPalm = store.AppendObservation(Observation("palm", 5), 60).Record;
            var withPalm = ScenarioEngine.Complete(profile, plate, [repeat.Record, plate, optionalPalm], true)!;
            check(ScenarioEngine.CooldownKey(withPalm) == scenarioKey, "Optional palm must not bypass mandatory-pair scenario cooldown");
            var faceTrigger = new TriggerDefinition { Id = "face-client", Kinds = ["FaceRecognition"], CooldownSeconds = 40 };
            var pairTrigger = new TriggerDefinition { Id = "pair-client", Kinds = ["PlateFaceMatch"], CooldownSeconds = 40 };
            string faceKey = ScenarioEngine.TriggerKey(faceTrigger, scenario);
            string pairKey = ScenarioEngine.TriggerKey(pairTrigger, scenario);
            var changedPlate = Observation("plate", 5);
            changedPlate.Components["plate"]["plateText"] = "OTHER-PLATE";
            changedPlate = store.AppendObservation(changedPlate, 60).Record;
            var changedPair = ScenarioEngine.Complete(profile, changedPlate, [repeat.Record, changedPlate], true)!;
            check(ScenarioEngine.TriggerKey(faceTrigger, changedPair) == faceKey, "Face-only trigger cooldown must not depend on a supplementary/new plate");
            check(ScenarioEngine.TriggerKey(pairTrigger, changedPair) != pairKey, "Pair trigger must distinguish a different mandatory plate");
            scenario.Trigger = new JsonObject { ["matchingTriggerKeys"] = new JsonObject { [faceTrigger.Id] = faceKey } };
            store.Append(scenario, scenarioKey);
            check(store.FindRecentHistoryRecord(scenarioKey, now.AddSeconds(34).AddSeconds(-30)) is not null, "Scenario repeat must be suppressed within its interval");
            store.TouchSighting(scenario, now.AddSeconds(34), 134);
            check(store.FindRecentHistoryRecord(scenarioKey, now.AddSeconds(35).AddSeconds(-30)) is null, "Suppressed repeats must not slide/extend the scenario cooldown forever");
            check(store.HasRecentTriggerEvent(faceTrigger.Id, faceKey, now.AddSeconds(44).AddSeconds(-40)), "Trigger has its own repeat interval");
            check(!store.HasRecentTriggerEvent(faceTrigger.Id, faceKey, now.AddSeconds(45).AddSeconds(-40)), "Trigger must be eligible at the exact cooldown boundary");

            var seenAgain = store.AppendObservation(Observation("face", 36), 60).Record;
            var plateAgain = store.AppendObservation(Observation("plate", 36), 60).Record;
            check(seenAgain.Sequence == firstFaceId && plateAgain.Sequence == plate.Sequence, "Processing cooldown must remain independent of shorter scenario interval");
            var nextScenario = ScenarioEngine.Complete(profile, plateAgain, [seenAgain, plateAgain], true)!;
            check(!store.HasCompletion(nextScenario), "New sighting of reused references must allow scenario evaluation after its cooldown expires");
            check(ScenarioEngine.CooldownKey(nextScenario) == scenarioKey, "Scenario semantic identity must stay stable across fresh sightings");

            check(store.AppendObservation(Observation("face", 37, person: "person-b"), 60).Created, "Different person must never be suppressed");
            check(store.AppendObservation(Observation("face", 37, roi: "roi-b"), 60).Created, "Processing repeat scope must distinguish ROI");
            check(store.AppendObservation(Observation("face", 37, task: "task-b"), 60).Created, "Processing repeat scope must distinguish processing item");
            check(store.AppendObservation(Observation("face", 37, camera: "camera-b"), 60).Created, "Processing repeat scope must distinguish camera");
            check(store.AppendObservation(Observation("face", 60), 60).Created, "Processing must re-arm at the exact cooldown boundary");
            check(store.AppendObservation(Observation("face", 61), 0).Created, "Zero processing cooldown explicitly disables repeat suppression");

            var unknown = Observation("face", 10, person: null, task: "unknown-task");
            unknown.Components["face"]["repeatIdentity"] = "stable-unknown-a";
            var unknownFirst = store.AppendObservation(unknown, 60);
            var unknownAgain = Observation("face", 11, person: null, task: "unknown-task", track: 7);
            unknownAgain.Components["face"]["repeatIdentity"] = "stable-unknown-a";
            check(!store.AppendObservation(unknownAgain, 60).Created, "Stable unknown identity must survive changing track IDs");
            var otherUnknown = Observation("face", 12, person: null, task: "unknown-task");
            otherUnknown.Components["face"]["repeatIdentity"] = "stable-unknown-b";
            check(store.AppendObservation(otherUnknown, 60).Created, "Different unknown identities must remain distinct");
            var trackingA = Observation("face", 10, person: null, task: "tracking-task");
            var trackingB = Observation("face", 11, person: null, task: "tracking-task", session: "new-session");
            check(DetectionRepeatPolicy.Key(trackingA) != DetectionRepeatPolicy.Key(trackingB), "Reused track ID after restart must not collapse different people");
            var faceOnly = new ClientSubscriptionProfile { Id = "face-only", FaceRequired = true };
            trackingA = store.AppendObservation(trackingA, 60).Record;
            trackingB = store.AppendObservation(trackingB, 60).Record;
            var trackScenarioA = ScenarioEngine.Complete(faceOnly, trackingA, [trackingA], true)!;
            var trackScenarioB = ScenarioEngine.Complete(faceOnly, trackingB, [trackingB], true)!;
            check(ScenarioEngine.CooldownKey(trackScenarioA) != ScenarioEngine.CooldownKey(trackScenarioB), "Scenario repeat identity must also scope unknown tracks to processing session");
            var noIdentity = Observation("face", 10, person: null);
            noIdentity.Components["face"].Remove("trackId");
            check(DetectionRepeatPolicy.Key(noIdentity) is null, "Generic Face/Unknown labels must never merge unrelated untracked people");
        }
        using (var reopened = new EventStore(paths))
        {
            var result = reopened.AppendObservation(Observation("face", 62, session: "after-service-restart"), 60);
            check(!result.Created, "Repeat suppression must survive service restart");
            check(result.Record.Source["lastSeenSessionId"]!.ToString() == "after-service-restart", "Fresh session identity must be stored with sightings of reused records");
            check(reopened.Get(firstFaceEventId) is not null, "Suppressing repeats must retain original diagnosis history");
        }
    }
}
