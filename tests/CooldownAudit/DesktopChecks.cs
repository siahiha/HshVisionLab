using System.Reflection;
using Emgu.CV;
using Emgu.CV.CvEnum;
using HshDetectionEngin;
using HshVisionLab;

static class DesktopChecks
{
    private const BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;
    public static void Run(Audit audit)
    {
        using var frame = new Mat(16, 16, DepthType.Cv8U, 3);
        foreach (int cooldown in new[] { 0, 60 })
        {
            using var camera = Camera();
            var plate = Detection(AnalysisKind.Plate, cooldown);
            Publish(camera, "PublishPlateHistory", frame, plate, audit.Epoch);
            Publish(camera, "PublishPlateHistory", frame, plate, audit.Epoch.AddSeconds(cooldown == 0 ? 1 : 6));
            int expected = cooldown == 0 ? 2 : 1;
            audit.Check(camera.History.Count == expected, $"desktop/plate/configured-{cooldown}",
                $"expected records={expected}; actual={camera.History.Count}");
        }
        using (var camera = Camera())
        {
            var face = Detection(AnalysisKind.Face, 0);
            Publish(camera, "PublishAnalysisHistory", frame, face, audit.Epoch);
            Publish(camera, "PublishAnalysisHistory", frame, face, audit.Epoch.AddSeconds(1));
            audit.Check(camera.AnalysisHistory.Count == 2, "desktop/face/zero-disables-repeat-suppression",
                $"expected records=2; actual={camera.AnalysisHistory.Count}");
        }
        using (var camera = Camera())
        {
            var faceA = Detection(AnalysisKind.Face, 60, "task-a", "person-a");
            Publish(camera, "PublishAnalysisHistory", frame, faceA, audit.Epoch);
            var faceB = Detection(AnalysisKind.Face, 1, "task-b", "person-b");
            Publish(camera, "PublishAnalysisHistory", frame, faceB, audit.Epoch.AddSeconds(10));
            Publish(camera, "PublishAnalysisHistory", frame, faceA with { TrackId = 2 }, audit.Epoch.AddSeconds(10));
            audit.Check(camera.AnalysisHistory.Count == 2, "desktop/face/different-task-cooldowns-independent",
                $"A=60s, B=1s, A seen again after 10s; expected 2 total records; actual={camera.AnalysisHistory.Count}");
        }

        foreach (AnalysisKind kind in new[] { AnalysisKind.Plate, AnalysisKind.Face, AnalysisKind.Palm })
        foreach (int cooldown in new[] { 1, 60, 1200, 3600 })
        {
            using var camera = Camera();
            var detection = Detection(kind, cooldown);
            string method = kind == AnalysisKind.Plate ? "PublishPlateHistory" : "PublishAnalysisHistory";
            Publish(camera, method, frame, detection, audit.Epoch);
            Publish(camera, method, frame, detection with { TrackId = 2 }, audit.Epoch.AddSeconds(cooldown).AddMilliseconds(-1));
            Publish(camera, method, frame, detection, audit.Epoch.AddSeconds(cooldown));
            int count = kind == AnalysisKind.Plate ? camera.History.Count : camera.AnalysisHistory.Count;
            audit.Check(count == 2, $"desktop/{kind}/exact-{cooldown}-boundary-and-track-change", $"records={count}");
        }
        using (var camera = Camera())
        {
            var first = Detection(AnalysisKind.Face, 60);
            var roiA = new Dictionary<string, object?>(first.Metadata!) { ["RoiId"] = "roi-a" };
            var roiB = new Dictionary<string, object?>(first.Metadata!) { ["RoiId"] = "roi-b" };
            Publish(camera, "PublishAnalysisHistory", frame, first with { Metadata = roiA }, audit.Epoch);
            Publish(camera, "PublishAnalysisHistory", frame, first with { Metadata = roiB }, audit.Epoch.AddSeconds(1));
            var otherPerson = new Dictionary<string, object?>(roiA) { ["IdentityId"] = "other-person" };
            Publish(camera, "PublishAnalysisHistory", frame, first with { Metadata = otherPerson }, audit.Epoch.AddSeconds(1));
            audit.Check(camera.AnalysisHistory.Count == 3, "desktop/face/roi-and-person-scope");
        }

        using (var camera = Camera())
        {
            var unknown = Detection(AnalysisKind.Face, 60, identity: "");
            Publish(camera, "PublishAnalysisHistory", frame, unknown, audit.Epoch);
            Publish(camera, "PublishAnalysisHistory", frame, unknown, audit.Epoch.AddSeconds(1));
            typeof(CameraRuntime).GetProperty(nameof(CameraRuntime.TrackingSessionId))!.SetValue(camera, "new-tracking-session");
            Publish(camera, "PublishAnalysisHistory", frame, unknown, audit.Epoch.AddSeconds(2));
            audit.Check(camera.AnalysisHistory.Count == 2, "desktop/unknown-track-is-scoped-to-tracking-session");
        }
        Type gateType = typeof(CameraRuntime).Assembly.GetType("HshDetectionEngin.ProcessingHistoryCooldown")!;
        object gate = Activator.CreateInstance(gateType)!;
        MethodInfo record = gateType.GetMethod("TryRecord")!;
        for (int i = 0; i < 17_000; i++) record.Invoke(gate, ["synthetic-" + i, audit.Epoch, 60]);
        var times = (Dictionary<string, DateTime>)gateType.GetField("_times", Private)!.GetValue(gate)!;
        audit.Check(times.Count <= 16_384 && !(bool)record.Invoke(gate, ["synthetic-16999", audit.Epoch.AddSeconds(1), 60])!,
            "desktop/processing-cooldown-memory-is-bounded-and-retains-newest-identities");
        using (var camera = Camera())
        {
            int published = 0;
            camera.PlateDetected += (_, _) => published++;
            var first = Detection(AnalysisKind.Plate, 60);
            Publish(camera, "PublishPlateHistory", frame, first, audit.Epoch);
            for (int i = 0; i < 16; i++)
            {
                var metadata = new Dictionary<string, object?>(first.Metadata!) { ["PlateText"] = "OTHER-" + i };
                Publish(camera, "PublishPlateHistory", frame, first with { Metadata = metadata }, audit.Epoch.AddSeconds(1));
            }
            Publish(camera, "PublishPlateHistory", frame, first, audit.Epoch.AddSeconds(2));
            audit.Check(camera.History.Count == 15 && published == 17, "desktop/plate/cooldown-survives-visible-history-eviction");
        }

        var history = new DesktopFixture(audit);
        history.Record(0);
        audit.Check(history.Events.HasRecent(history.Candidate(59), 60), "desktop/scenario/inside-boundary");
        audit.Check(!history.Events.HasRecent(history.Candidate(60), 60), "desktop/scenario/exact-boundary",
            "at exactly 60s the old event must stop suppressing the new event");

        var boundaryTest = new DesktopFixture(audit);
        using (var engine = boundaryTest.Engine())
        {
            var first = boundaryTest.Record(0); engine.Process(first);
            var inside = boundaryTest.Record(59); engine.Process(inside);
            audit.Check(!engine.HasEligibleTriggerMatch(boundaryTest.Candidate(59)), "desktop/suppressed-trigger-does-not-override-history-cooldown");
            var late = boundaryTest.Record(-1); engine.Process(late);
            audit.Check(!late.TriggerMatched, "desktop/combined-trigger/out-of-order-observation-is-suppressed");
            var boundary = boundaryTest.Record(60); engine.Process(boundary);
            audit.Check(first.TriggerMatched && !inside.TriggerMatched && boundary.TriggerMatched,
                "desktop/combined-trigger/unchanged-label-boundary");
        }
        var renameTest = new DesktopFixture(audit);
        using (var engine = renameTest.Engine())
        {
            var first = renameTest.Record(0); engine.Process(first);
            var renamed = renameTest.Record(1, "TEST-PLATE + Renamed Person #99", name: "Renamed Person"); engine.Process(renamed);
            audit.Check(!renamed.TriggerMatched, "desktop/combined-trigger/stable-identity-after-label-change",
                $"same plate and person ID after 1s; triggered={renamed.TriggerMatched}");
            var differentPerson = renameTest.Record(2, identity: "other-person"); engine.Process(differentPerson);
            var differentPlate = renameTest.Record(2, plate: "OTHER-PLATE"); engine.Process(differentPlate);
            var differentRoi = renameTest.Record(2, roi: "other-roi"); engine.Process(differentRoi);
            audit.Check(differentPerson.TriggerMatched && differentPlate.TriggerMatched && differentRoi.TriggerMatched,
                "desktop/combined-trigger/different-identities-and-rois-remain-eligible");
        }
        var restartTest = new DesktopFixture(audit);
        var persisted = restartTest.Record(0);
        using (var firstEngine = restartTest.Engine()) firstEngine.Process(persisted);
        restartTest.Reload();
        using (var restarted = restartTest.Engine())
        {
            var afterRestart = restartTest.Record(1); restarted.Process(afterRestart);
            audit.Check(!afterRestart.TriggerMatched, "desktop/combined-trigger/restart-preserves-cooldown",
                $"same pair after reloading persisted records at 1s; triggered={afterRestart.TriggerMatched}");
            var boundary = restartTest.Record(60); restarted.Process(boundary);
            audit.Check(boundary.TriggerMatched, "desktop/combined-trigger/restart-does-not-slide-expiry");
        }
        var parallelTest = new DesktopFixture(audit);
        using (var engine = parallelTest.Engine())
        {
            var first = parallelTest.Record(0);
            var second = parallelTest.Record(0);
            Parallel.Invoke(() => engine.Process(first), () => engine.Process(second));
            audit.Check(new[] { first, second }.Count(item => item.TriggerMatched) == 1, "desktop/combined-trigger/concurrent-callbacks-match-once");
        }
        var legacyTest = new DesktopFixture(audit);
        var legacy = legacyTest.Record(0);
        legacy.RepeatIdentity = null;
        legacy.PayloadJson = System.Text.Json.JsonSerializer.Serialize(new { identity = "{\"metadata\":{\"IdentityId\":\"person-id\"}}" });
        legacy.TriggerIds = ["test-pair"];
        legacy.TriggerMatched = true;
        legacyTest.Events.Update(legacy);
        legacyTest.Reload();
        using (var engine = legacyTest.Engine())
        {
            var renamed = legacyTest.Record(1, name: "Renamed Person"); engine.Process(renamed);
            audit.Check(!renamed.TriggerMatched, "desktop/combined-trigger/legacy-payload-identity-survives-upgrade");
        }
    }

    private static CameraRuntime Camera() => new(new CameraSettings { Id = "synthetic-" + Guid.NewGuid().ToString("N"), Enabled = false });
    private static AnalysisDetection Detection(AnalysisKind kind, int cooldown, string task = "task", string identity = "person") =>
        new(kind, kind == AnalysisKind.Plate ? "TEST-PLATE" : "Test Person", .99f, new Rectangle(0, 0, 8, 8), 1,
            new Dictionary<string, object?> { ["Accepted"] = true, ["PlateText"] = "TEST-PLATE", ["IdentityId"] = identity,
                ["ProcessingItemId"] = task, ["HistoryEventCooldownSeconds"] = cooldown, ["FaceEventCooldownSeconds"] = cooldown });
    private static void Publish(CameraRuntime camera, string method, Mat frame, AnalysisDetection detection, DateTime timestamp) =>
        typeof(CameraRuntime).GetMethod(method, Private)!.Invoke(camera, [frame, new[] { detection }, timestamp, null]);
}

sealed class DesktopFixture
{
    private readonly Audit _audit;
    private readonly string _root;
    public DesktopEventStore Events { get; private set; }
    private readonly DesktopAutomationStore _automation;
    public DesktopFixture(Audit audit)
    {
        _audit = audit;
        _root = Path.Combine(audit.Root, "desktop-" + Guid.NewGuid().ToString("N"));
        Events = new DesktopEventStore(_root);
        _automation = new DesktopAutomationStore(_root);
        _automation.Settings.Triggers = [new DesktopTriggerDefinition { Id = "test-pair", Scenario = "PlateFace", CooldownSeconds = 60, Actions = [] }];
        _automation.Settings.Invocations = [];
    }
    public void Reload() => Events = new DesktopEventStore(_root);
    public DesktopAutomationEngine Engine() => new(Events, _automation);
    public DesktopEventRecord Candidate(int seconds) => new()
    {
        CameraId = "synthetic-camera", RoiId = "roi", Scenario = "PlateFace", EventType = "PlateFaceAssociated",
        PlateText = "TEST-PLATE", Identity = "Person", RepeatIdentity = "person-id", Label = "TEST-PLATE + Person",
        OccurredAtUtc = _audit.Epoch.AddSeconds(seconds)
    };
    public DesktopEventRecord Record(int seconds, string label = "TEST-PLATE + Person", string identity = "person-id",
        string name = "Person", string plate = "TEST-PLATE", string roi = "roi") =>
        Events.Append("synthetic-camera", "Synthetic", "", "PlateFaceAssociated", "PlateFace", label, plate, name,
            .99f, _audit.Epoch.AddSeconds(seconds), null, null, new { }, roiId: roi, includeArtifacts: false, repeatIdentity: identity);
}
