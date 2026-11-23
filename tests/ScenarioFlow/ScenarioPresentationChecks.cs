using System.Text.Json.Nodes;
using HshDetectionService;

static class ScenarioPresentationChecks
{
    public static void Run(Action<bool, string> check, string root, DateTime now)
    {
        var paths = new ServicePaths(root); paths.EnsureDirectories();
        using var store = new EventStore(paths);
        DetectionEventEnvelope Observation(string kind, int offset) => store.Append(new()
        {
            RecordKind = "Detection", EventId = Guid.NewGuid().ToString("N"),
            OccurredAtUtc = now.AddMilliseconds(offset), ReceivedAtUtc = now,
            Source = new JsonObject { ["cameraId"] = "presentation-camera", ["roiId"] = "entry", ["sourceFrameSequence"] = 1 },
            Components = new() { [kind] = new JsonObject
            {
                ["kind"] = kind, ["plateText"] = kind == "plate" ? "TEST-11" : null,
                ["recognitionStatus"] = "Matched", ["recognition"] = new JsonObject { ["personId"] = "test-person" }
            } }
        });

        var plate = Observation("plate", 0);
        var face = Observation("face", 20);
        var palm = Observation("palm", 40);
        var plateProfile = new ClientSubscriptionProfile { Mode = "Plate", FaceRequired = true, IncludePalm = false };
        var plateScenario = ScenarioEngine.Complete(plateProfile, face, [plate, face], true)!;
        check(plateScenario?.Source["primaryKind"]?.ToString() == "plate" && plateScenario.DetectionIds.ContainsKey("face"),
            "A face callback completing a plate-axis scenario must preserve plate as the primary kind");
        store.Append(plateScenario!);
        plateProfile.Mode = "KnownFace";
        check(store.Get(plateScenario!.EventId)?.Source["primaryKind"]?.ToString() == "plate",
            "Stored primary kind must remain a snapshot when the profile axis changes");

        var faceScenario = ScenarioEngine.Complete(new() { Mode = "KnownFace", IncludePalm = false }, face, [plate, face], true);
        check(faceScenario?.Source["primaryKind"]?.ToString() == "face" && faceScenario.DetectionIds.ContainsKey("plate"),
            "Known-face axis must remain primary when an optional plate is attached");

        foreach (string mode in new[] { "Palm", "KnownPalm" })
        {
            var palmScenario = ScenarioEngine.Complete(new() { Mode = mode, IncludePlate = false, IncludeFace = false }, palm, [palm], true);
            check(palmScenario?.Source["primaryKind"]?.ToString() == "palm",
                $"{mode} axis must preserve palm as the primary kind");
        }

        var allFace = ScenarioEngine.Complete(new() { Mode = "All", FaceRequired = true }, face, [plate, face], true);
        check(allFace?.Source["primaryKind"]?.ToString() == "face" && allFace.DetectionIds.ContainsKey("plate"),
            "All mode must prioritize its required face over an earlier optional plate");
        var allPair = ScenarioEngine.Complete(new() { Mode = "All", PlateRequired = true, FaceRequired = true }, face, [face, plate], true);
        check(allPair?.Source["primaryKind"]?.ToString() == "plate",
            "All mode with several required kinds must use stable plate-face-palm order");
        var allOptional = ScenarioEngine.Complete(new() { Mode = "All" }, face, [face, plate], true);
        check(allOptional?.Source["primaryKind"]?.ToString() == "plate",
            "All mode without required kinds must use the first selected kind in stable order");
        var allFaceOnly = ScenarioEngine.Complete(new() { Mode = "All" }, face, [face], true);
        check(allFaceOnly?.Source["primaryKind"]?.ToString() == "face",
            "All mode fallback must choose a selected kind when plate is absent");
    }
}
