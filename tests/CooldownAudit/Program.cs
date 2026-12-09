using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using HshDetectionEngin;
using HshDetectionService;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Data.Sqlite;

// Exercise production timing with synthetic data, without cameras or outbound actions.
try
{
using var testData = new TestDataDirectory();
var audit = new Audit(testData.Root);
await ServiceChecks.Run(audit);
DesktopChecks.Run(audit);
Console.WriteLine($"RESULT: {audit.Passed} passed; {audit.Failed} failed.");
string reportPath = Path.Combine(AppContext.BaseDirectory, "test-results", "cooldown-audit.json");
Directory.CreateDirectory(Path.GetDirectoryName(reportPath)!);
File.WriteAllText(reportPath, JsonSerializer.Serialize(audit.Results, new JsonSerializerOptions { WriteIndented = true }));
Console.WriteLine("Synthetic test results: test-results/cooldown-audit.json");
return audit.Failed == 0 ? 0 : 1;
}
catch (Exception ex)
{
    Console.Error.WriteLine(ex);
    return 1;
}

sealed class Audit
{
    public string Root { get; }
    public DateTime Epoch { get; } = new(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
    public List<object> Results { get; } = [];
    public int Passed { get; private set; }
    public int Failed { get; private set; }
    public Audit(string root) { Root = root; Directory.CreateDirectory(Root); }
    public void Check(bool condition, string name, string detail = "")
    {
        if (condition) Passed++; else Failed++;
        Results.Add(new { name, passed = condition, detail });
        Console.WriteLine($"{(condition ? "PASS" : "FAIL")}: {name}{(detail.Length == 0 ? "" : " -- " + detail)}");
    }
}

static class ServiceChecks
{
    public static async Task Run(Audit audit)
    {
        foreach (string kind in new[] { "plate", "face" })
        foreach (int cooldown in new[] { 0, 1, 60, 1200, 3600 })
        {
            using var store = new EventStore(new ServicePaths(Path.Combine(audit.Root, $"{kind}-{cooldown}")));
            var first = store.AppendObservation(Observation(audit, kind, 0), cooldown);
            var early = store.AppendObservation(Observation(audit, kind, cooldown == 0 ? .001 : cooldown - .001), cooldown);
            var boundary = store.AppendObservation(Observation(audit, kind, cooldown == 0 ? .002 : cooldown), cooldown);
            audit.Check(first.Created && early.Created == (cooldown == 0) && boundary.Created,
                $"service/{kind}/cooldown-{cooldown}-boundary",
                $"before-boundary created={early.Created}; at-boundary created={boundary.Created}");
        }

        foreach (string triggerKind in new[] { "PlateRecognition", "FaceRecognition", "PlateFaceMatch", "PlatePalmMatch", "PlateFacePalmMatch" })
        {
            await using var fixture = new RuntimeFixture(audit, triggerKind, 0, 60);
            await fixture.Emit(0);
            await fixture.Emit(59.999);
            await fixture.Emit(60);
            var scenarios = fixture.Scenarios();
            var notified = scenarios.Where(item => ClientEventDelivery.MatchesTrigger(item, "test-trigger"))
                .OrderBy(item => item.OccurredAtUtc).ToArray();
            audit.Check(scenarios.Length == 3 && notified.Length == 2 && notified.Last().OccurredAtUtc == audit.Epoch.AddSeconds(60),
                $"service/{triggerKind}/actual-persistence-path",
                $"scenarios={scenarios.Length}; trigger matches={notified.Length}");
            audit.Check(fixture.Store.ReadLatest(100).Count(item => item.RecordKind == "Detection") == fixture.Kinds.Length,
                $"service/{triggerKind}/processing-cooldown-does-not-block-fresh-trigger-evaluation");
        }

        await using (var fixture = new RuntimeFixture(audit, "PlateRecognition", 0, 0))
            await fixture.CheckLiveImageOrder();

        await using (var fixture = new RuntimeFixture(audit, "PlateRecognition", 0, 0))
            await fixture.CheckRejectedPlateIsolation();

        await using (var fixture = new RuntimeFixture(audit, "PlateRecognition", 0, 0))
            await fixture.CheckRejectedPlateConfidence();

        await using (var fixture = new RuntimeFixture(audit, "PlateRecognition", 0, 0))
            await fixture.CheckRejectedPlateRecordingSetting();

        await using (var fixture = new RuntimeFixture(audit, "PlateFaceMatch", 40, 60))
        {
            foreach (int seconds in new[] { 0, 40, 60, 80 }) await fixture.Emit(seconds);
            double[] times = fixture.Scenarios().Where(item => ClientEventDelivery.MatchesTrigger(item, "test-trigger"))
                .Select(item => (item.OccurredAtUtc - audit.Epoch).TotalSeconds).Order().ToArray();
            audit.Check(times.SequenceEqual(new double[] { 0, 80 }), "service/scenario-40-trigger-60-interaction",
                "Observed trigger times: " + string.Join(", ", times) + "; scenario cooldown gates evaluation at 60s.");
        }

        // Profile overlap must not give one trigger multiple cooldown buckets.
        await using (var fixture = new RuntimeFixture(audit, "PlateFaceMatch", 0, 60, duplicateProfile: true))
        {
            await fixture.Emit(0);
            int matches = fixture.Scenarios().Count(item => ClientEventDelivery.MatchesTrigger(item, "test-trigger"));
            audit.Check(matches == 1, "service/one-trigger-overlapping-scenarios",
                $"same plate/person/frame; expected 1 match for one trigger, actual={matches}");
            await fixture.Emit(59.999);
            await fixture.Emit(60);
            audit.Check(fixture.Scenarios().Count(item => ClientEventDelivery.MatchesTrigger(item, "test-trigger")) == 2,
                "service/overlapping-scenarios-rearm-at-exact-boundary");
        }

        var upgradePaths = new ServicePaths(Path.Combine(audit.Root, "trigger-upgrade"));
        string legacyKey;
        string currentKey;
        string scenarioEventId;
        var trigger = new TriggerDefinition { Id = "upgrade-trigger", Kinds = ["PlateFaceMatch"] };
        using (var store = new EventStore(upgradePaths))
        {
            var plate = Observation(audit, "plate", 0);
            plate.Components["plate"]["plateText"] = "۱۲ب۳۴۵";
            plate = store.AppendObservation(plate, 60).Record;
            var face = store.AppendObservation(Observation(audit, "face", 0), 60).Record;
            var scenario = ScenarioEngine.Complete(new ClientSubscriptionProfile { Id = "old-profile", PlateRequired = true, FaceRequired = true }, plate, [plate, face], true)!;
            currentKey = ScenarioEngine.TriggerKey(trigger, scenario);
            var parts = JsonNode.Parse(currentKey["trigger:scenario:".Length..])!.AsArray();
            parts[0] = "old-profile";
            legacyKey = "trigger:scenario:" + parts.ToJsonString();
            scenario.Trigger["matchingTriggerKeys"] = new JsonObject { [trigger.Id] = legacyKey };
            store.Append(scenario);
            scenarioEventId = scenario.EventId;
        }
        // Reproduce the on-disk state written by the previous version.
        using (var connection = new SqliteConnection($"Data Source={upgradePaths.EventDatabasePath}"))
        {
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = "UPDATE TriggerHistory SET TriggerKey = $legacy; DELETE FROM SchemaMigrations WHERE Name = 'TriggerCooldownAcrossScenarios';";
            command.Parameters.AddWithValue("$legacy", legacyKey);
            command.ExecuteNonQuery();
        }
        using (var reopened = new EventStore(upgradePaths))
        {
            var prior = reopened.Get(scenarioEventId)!;
            prior.ScenarioId = "new-profile";
            audit.Check(ScenarioEngine.TriggerKey(trigger, prior) == currentKey &&
                reopened.HasRecentTriggerEvent(trigger.Id, currentKey, audit.Epoch.AddSeconds(-1)),
                "service/legacy-trigger-key-upgrade-preserves-cooldown-across-profiles");
            audit.Check(!reopened.HasRecentTriggerEvent(trigger.Id, currentKey, audit.Epoch),
                "service/upgraded-trigger-rearms-at-exact-boundary");
            audit.Check(!reopened.HasRecentTriggerEvent("other-trigger", currentKey, audit.Epoch.AddSeconds(-1)),
                "service/trigger-cooldown-does-not-suppress-other-triggers");
        }
        using (var reopened = new EventStore(upgradePaths))
            audit.Check(reopened.HasRecentTriggerEvent(trigger.Id, currentKey, audit.Epoch.AddSeconds(-1)),
                "service/trigger-key-migration-is-idempotent");
    }

    private static DetectionEventEnvelope Observation(Audit audit, string kind, double seconds) => new()
    {
        RecordKind = "Detection", EventId = Guid.NewGuid().ToString("N"), OccurredAtUtc = audit.Epoch.AddSeconds(seconds),
        Source = new JsonObject { ["cameraId"] = "synthetic-camera", ["roiId"] = "roi", ["taskId"] = kind,
            ["processingSessionId"] = "session", ["sourceFrameSequence"] = (long)(seconds * 1000) + 1 },
        Components = new() { [kind] = new JsonObject { ["kind"] = kind, ["plateText"] = kind == "plate" ? "TEST-PLATE" : null,
            ["recognition"] = new JsonObject { ["personId"] = kind == "face" ? "test-person" : null } } }
    };
}

sealed class RuntimeFixture : IAsyncDisposable
{
    private const BindingFlags Private = BindingFlags.NonPublic | BindingFlags.Instance;
    private readonly Audit _audit;
    private readonly DetectionRuntimeHost _host;
    private readonly ServiceSettingsStore _settings;
    private readonly RecordingClients _clients = new("audit");
    private readonly DetectionHub _history;
    private readonly WebRtcGateway _gateway = new();
    private long _frame;
    public EventStore Store { get; }
    public string[] Kinds { get; }
    public RuntimeFixture(Audit audit, string triggerKind, int scenarioCooldown, int triggerCooldown, bool duplicateProfile = false)
    {
        _audit = audit;
        Kinds = new[] { "plate", "face", "palm" }.Where(kind => triggerKind.Contains(kind, StringComparison.OrdinalIgnoreCase)).ToArray();
        var paths = new ServicePaths(Path.Combine(audit.Root, "runtime-" + Guid.NewGuid().ToString("N")));
        Store = new EventStore(paths);
        _settings = new ServiceSettingsStore(paths);
        ClientSubscriptionProfile Profile(string id) => new()
        {
            Id = id, Mode = "All", PlateRequired = Kinds.Contains("plate"), FaceRequired = Kinds.Contains("face"),
            PalmRequired = Kinds.Contains("palm"), WindowMs = 0, CooldownSeconds = scenarioCooldown
        };
        var config = _settings.Service;
        config.HistorySubscription.Profiles = duplicateProfile ? [Profile("one"), Profile("two")] : [Profile("one")];
        config.Triggers = [new TriggerDefinition { Id = "test-trigger", Kinds = [triggerKind], CooldownSeconds = triggerCooldown }];
        config.Invocations = [];
        _settings.SaveService(config);
        _history = new DetectionHub(Store, _settings) { Context = new RecordingContext("audit"), Clients = _clients, Groups = new RecordingGroups() };
        _host = new DetectionRuntimeHost(paths, _settings, Store, new ArtifactStore(paths),
            new RecordingHubContext(_clients), _gateway, NullLogger<DetectionRuntimeHost>.Instance);
    }

    public async Task CheckLiveImageOrder()
    {
        var metadata = new Dictionary<long, string>();
        var updates = new List<long>();
        bool metadataReady = true, artifactsReady = true;
        var proxy = _clients.For("audit");
        await _history.OnConnectedAsync();
        try
        {
            await _history.SubscribeHistory();
            proxy.OnSend = (method, args) =>
            {
                if (method == "history" && args.Single() is DetectionEventEnvelope item)
                {
                    var stored = Store.Get(item.EventId);
                    string imageDirectory = _host.Paths.ArtifactDirectory;
                    metadataReady &= stored is not null && stored.Sequence == item.Sequence && stored.Artifacts.Count == 0 &&
                        item.Artifacts.Count == 0 && (!Directory.Exists(imageDirectory) ||
                        !Directory.EnumerateFiles(imageDirectory, "*.jpg", SearchOption.AllDirectories).Any());
                    metadataReady &= metadata.TryAdd(item.Sequence, item.RecordKind);
                }
                else if (method == "historyArtifacts")
                {
                    var patch = JsonSerializer.SerializeToElement(args.Single(), ServiceJson.Options);
                    long sequence = patch.GetProperty("sequence").GetInt64();
                    var stored = Store.Get(patch.GetProperty("eventId").GetString()!);
                    var ids = patch.GetProperty("artifacts").EnumerateArray().Select(image => image.GetProperty("artifactId").GetString()).ToArray();
                    artifactsReady &= metadata.ContainsKey(sequence) && stored is not null && stored.Sequence == sequence &&
                        stored.Artifacts.Any(image => image.Type == "FullFrameRaw") &&
                        stored.Artifacts.Any(image => image.Type == "PlateCrop") &&
                        stored.Artifacts.Select(image => image.ArtifactId).Order().SequenceEqual(ids.Order()) &&
                        stored.Artifacts.All(image => new FileInfo(_host.Artifacts.Resolve(image)) is { Exists: true, Length: > 0 });
                    updates.Add(sequence);
                }
            };
            await Emit(0);
            _audit.Check(metadataReady && metadata.Values.Order().SequenceEqual(new[] { "Detection", "Scenario" }),
                "service/committed-observation-and-scenario-reach-history-before-jpeg-write");
            _audit.Check(artifactsReady && updates.Count == 2 && updates.Order().SequenceEqual(metadata.Keys.Order()),
                "service/observation-and-scenario-image-updates-resolve-committed-files");
        }
        finally
        {
            proxy.OnSend = null;
            await _history.OnDisconnectedAsync(null);
        }
    }
    public async Task CheckRejectedPlateIsolation()
    {
        await _history.OnConnectedAsync();
        try
        {
            await _history.SubscribeHistory();
            var messages = _clients.For(_history.Context.ConnectionId).Messages;
            messages.Clear();
            await Emit(0, "12", "IncompleteText");
            await Emit(1, "123", "IncompleteText");
            var first = Store.ReadRejectedPlates().Single();
            _audit.Check(first.Components["plate"]["plateText"]?.ToString() == "12" &&
                first.Components["plate"]["rejectionReason"]?.ToString() == "IncompleteText" &&
                first.Source["sightingCount"]?.GetValue<long>() == 2 && Store.CurrentSequence() == 0 &&
                messages.Select(message => message.Method).SequenceEqual(["rejectedPlate", "rejectedPlate"]),
                "rejected/same-track-uses-one-independent-row-and-live-feed");
            string root = _host.Paths.RejectedPlateArtifactDirectory + Path.DirectorySeparatorChar;
            _audit.Check(first.Artifacts.Count == 2 && first.Artifacts.All(image =>
                image.SourceFrameSequence == 1 && image.DownloadUrl.StartsWith("/api/v1/rejected-plates/") &&
                _host.Artifacts.Resolve(image).StartsWith(root, StringComparison.OrdinalIgnoreCase) && File.Exists(_host.Artifacts.Resolve(image))) &&
                Directory.EnumerateFiles(root, "*.jpg", SearchOption.AllDirectories).Count() == 2,
                "rejected/one-image-set-from-first-observation-in-own-directory");
            await Emit(2);
            _audit.Check(Store.ReadLatest(10).Count == 2 && Scenarios().Length == 1 &&
                Store.ReadRejectedPlates().Count == 1, "rejected/valid-plate-immediately-creates-normal-observation-and-scenario");
            await Emit(1200, "", "LowRecognitionConfidence");
            _audit.Check(Store.ReadRejectedPlates().Count == 2 && Store.ReadRejectedPlates(1)[0].Components["plate"]["plateText"]?.ToString() == "",
                "rejected/fixed-window-expires-and-empty-ocr-stays-empty");
        }
        finally { await _history.OnDisconnectedAsync(null); }
    }

    public async Task CheckRejectedPlateConfidence()
    {
        string directory = _host.Paths.RejectedPlateArtifactDirectory;
        int ImageCount() => Directory.Exists(directory) ? Directory.EnumerateFiles(directory, "*.jpg", SearchOption.AllDirectories).Count() : 0;
        void SetMinimum(float confidence)
        {
            var service = _settings.Service;
            service.Runtime.RejectedPlateMinimumBoxConfidence = confidence;
            _settings.SaveService(service, service.Revision);
        }

        await _history.OnConnectedAsync();
        try
        {
            await _history.SubscribeHistory();
            var messages = _clients.For(_history.Context.ConnectionId).Messages;
            messages.Clear();
            await Emit(0, "12", "IncompleteText", .799f);
            await Emit(1, "", "LowRecognitionConfidence", .88f, .90f);
            await Emit(2, "12", "IncompleteText", float.NaN);
            await Emit(3, "12", "IncompleteText", float.PositiveInfinity);
            await Emit(4, "12", "IncompleteText", taskThreshold: null);
            await Emit(5, "12", "IncompleteText", taskThreshold: float.NaN);
            await Emit(6, "12", "IncompleteText", taskThreshold: -0.1f);
            await Emit(7, "12", "IncompleteText", attempted: false);
            await Emit(8, "12345678", "InvalidTextFormat");
            await Emit(9, "", "RecognitionFailed");
            await Emit(10, "", "LowDetectionConfidence");
            await Emit(11, "12", "IncompleteText", 1.01f);
            _audit.Check(Store.ReadRejectedPlates().Count == 0 && ImageCount() == 0 && messages.Count == 0 && Store.CurrentSequence() == 0,
                "rejected-confidence/weak-box-invalid-threshold-stale-read-and-non-ocr-reasons-create-no-record-images-or-message");

            await Emit(20, "12", "IncompleteText", .80f);
            await Emit(21, "123", "IncompleteText", .799f);
            var first = Store.ReadRejectedPlates().Single();
            _audit.Check(first.Source["sightingCount"]?.GetValue<long>() == 1 && ImageCount() == 2 && messages.Count(m => m.Method == "rejectedPlate") == 2,
                "rejected-confidence/inclusive-default-admits-partial-read-and-weak-repeat-has-no-effect");

            messages.Clear();
            SetMinimum(.65f);
            await Emit(1220, "", "LowRecognitionConfidence", .70f, .70f);
            _audit.Check(Store.ReadRejectedPlates().Count == 2 && ImageCount() == 4 && messages.Count(m => m.Method == "rejectedPlate") == 2,
                "rejected-confidence/lowered-floor-applies-to-next-empty-read-at-exact-task-threshold");
            messages.Clear();
            SetMinimum(.90f);
            await Emit(2420, "12", "IncompleteText", .89f);
            _audit.Check(Store.ReadRejectedPlates().Count == 2 && ImageCount() == 4 && messages.Count == 0 &&
                new ServiceSettingsStore(_host.Paths).Service.Runtime.RejectedPlateMinimumBoxConfidence == .90f,
                "rejected-confidence/raised-floor-blocks-next-rejected-read");
            await Emit(2421, boxConfidence: .60f);
            _audit.Check(Store.ReadLatest(10).Count == 2 && Scenarios().Length == 1 && messages.Any(m => m.Method == "history") &&
                messages.All(m => m.Method != "rejectedPlate"), "rejected-confidence/valid-read-below-archive-floor-still-creates-normal-detection");
        }
        finally { await _history.OnDisconnectedAsync(null); }
    }

    public async Task CheckRejectedPlateRecordingSetting()
    {
        var paths = _host.Paths;
        var legacy = new ServicePaths(Path.Combine(_audit.Root, "legacy-rejected-recording-setting"));
        legacy.EnsureDirectories();
        File.WriteAllText(legacy.ServiceSettingsPath, """{"runtime":{"previewFps":7}}""");
        var loaded = new ServiceSettingsStore(legacy).Service.Runtime;
        _audit.Check(loaded.RecordRejectedPlates && loaded.RejectedPlateMinimumBoxConfidence == .80f && loaded.PreviewFps == 7 &&
            _settings.Service.Runtime.RecordRejectedPlates && _settings.Service.Runtime.RejectedPlateMinimumBoxConfidence == .80f,
            "rejected-recording/default-enabled-for-new-and-existing-settings");

        void SetRecording(bool enabled)
        {
            var service = _settings.Service;
            service.Runtime.RecordRejectedPlates = enabled;
            _settings.SaveService(service, service.Revision);
        }
        HashSet<string> ImageFiles() => Directory.EnumerateFiles(paths.RejectedPlateArtifactDirectory, "*", SearchOption.AllDirectories)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        await _history.OnConnectedAsync();
        try
        {
            await _history.SubscribeHistory();
            var messages = _clients.For(_history.Context.ConnectionId).Messages;
            await Emit(0, "12", "IncompleteText");
            var first = Store.ReadRejectedPlates().Single();
            var savedFiles = ImageFiles();
            SetRecording(false);
            _audit.Check(!new ServiceSettingsStore(paths).Service.Runtime.RecordRejectedPlates,
                "rejected-recording/disabled-setting-survives-reload");
            messages.Clear();
            await Emit(1, "123", "IncompleteText");  // Would update the original sighting.
            await Emit(1200, "", "LowRecognitionConfidence"); // Would create a new record after the fixed window.
            var remaining = Store.ReadRejectedPlates();
            _audit.Check(remaining.Count == 1 && remaining[0].EventId == first.EventId &&
                remaining[0].Source["sightingCount"]?.GetValue<long>() == 1 && remaining[0].Components["plate"]["plateText"]?.ToString() == "12",
                "rejected-recording/disabled-preserves-existing-record-and-repeat-count");
            _audit.Check(savedFiles.Count == 2 && ImageFiles().SetEquals(savedFiles) && messages.Count == 0,
                "rejected-recording/disabled-preserves-photos-and-produces-no-files-or-live-messages");

            await Emit(1201);
            _audit.Check(Store.ReadLatest(10).Count == 2 && Scenarios().Length == 1 && messages.Any(message => message.Method == "history") &&
                messages.All(message => message.Method != "rejectedPlate"), "rejected-recording/valid-plate-persists-and-publishes-while-disabled");

            SetRecording(true);
            messages.Clear();
            await Emit(1202, "34", "IncompleteText");
            var latest = Store.ReadRejectedPlates();
            _audit.Check(latest.Count == 2 && latest[1].EventId == first.EventId && latest[0].Components["plate"]["plateText"]?.ToString() == "34" &&
                ImageFiles().Count == 4 && messages.Select(message => message.Method).SequenceEqual(["rejectedPlate", "rejectedPlate"]),
                "rejected-recording/reenabling-resumes-storage-photos-and-live-delivery");
            _audit.Check(new ServiceSettingsStore(paths).Service.Runtime.RecordRejectedPlates, "rejected-recording/reenabled-setting-survives-reload");
        }
        finally { await _history.OnDisconnectedAsync(null); }
    }

    public async Task Emit(double seconds, string plateText = "TEST-PLATE", string? rejectionReason = null,
        float boxConfidence = .99f, float? taskThreshold = .35f, bool attempted = true)
    {
        using var bitmap = new Bitmap(16, 16);
        Type pendingType = typeof(DetectionRuntimeHost).GetNestedType("PendingComponent", BindingFlags.NonPublic)!;
        Type workType = typeof(DetectionRuntimeHost).GetNestedType("DetectionWork", BindingFlags.NonPublic)!;
        Array components = Array.CreateInstance(pendingType, Kinds.Length);
        long frame = ++_frame;
        for (int i = 0; i < Kinds.Length; i++)
        {
            AnalysisKind kind = Enum.Parse<AnalysisKind>(Kinds[i], true);
            var metadata = new Dictionary<string, object?>
            {
                ["Accepted"] = rejectionReason is null, ["PlateText"] = plateText, ["RejectionReason"] = rejectionReason, ["Recognized"] = true,
                ["PlateReadAttempted"] = attempted, ["CharacterCount"] = plateText.Length, ["CharacterThreshold"] = .50f,
                ["RecognitionConfidence"] = rejectionReason == "LowRecognitionConfidence" ? .25f : .91f,
                ["IdentityId"] = "test-person", ["ProcessingItemId"] = Kinds[i], ["RoiId"] = "roi",
                ["HistoryEventCooldownSeconds"] = 1200
            };
            if (taskThreshold.HasValue) metadata["Threshold"] = metadata["OverlayThreshold"] = taskThreshold.Value;
            var detection = new AnalysisDetection(kind, kind == AnalysisKind.Plate ? "TEST-PLATE" : "Test Person", boxConfidence,
                new Rectangle(0, 0, 8, 8), 1, metadata);
            components.SetValue(Activator.CreateInstance(pendingType, detection, detection.Bounds, bitmap, frame, _audit.Epoch.AddSeconds(seconds)), i);
        }
        object work = Activator.CreateInstance(workType, "synthetic-camera", components, "Independent", "session")!;
        // Feed the production queue and wait for both metadata and images to drain.
        // No camera or network source is started by the fixture.
        var hostType = typeof(DetectionRuntimeHost);
        object queue = hostType.GetMethod("CreateEventQueue", BindingFlags.Static | BindingFlags.NonPublic)!.Invoke(null, [1])!;
        hostType.GetField("_eventQueue", Private)!.SetValue(_host, queue);
        object writer = queue.GetType().GetProperty("Writer")!.GetValue(queue)!;
        writer.GetType().GetMethod("TryWrite")!.Invoke(writer, [work]);
        writer.GetType().GetMethod("TryComplete")!.Invoke(writer, [null]);
        await (Task)hostType.GetMethod("ProcessEventQueueAsync", Private)!.Invoke(_host, [CancellationToken.None])!;
    }
    public DetectionEventEnvelope[] Scenarios() => Store.ReadLatest(100).Where(item => item.RecordKind == "Scenario").ToArray();
    public async ValueTask DisposeAsync()
    {
        await _host.DisposeAsync();
        _gateway.Dispose();
        Store.Dispose();
    }
}
