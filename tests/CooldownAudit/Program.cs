using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using HshDetectionEngin;
using HshDetectionService;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Data.Sqlite;

// Exercise production timing with synthetic data, without cameras or outbound actions.
var audit = new Audit();
await ServiceChecks.Run(audit);
DesktopChecks.Run(audit);
Console.WriteLine($"RESULT: {audit.Passed} passed; {audit.Failed} failed.");
File.WriteAllText(Path.Combine(audit.Root, "results.json"), JsonSerializer.Serialize(audit.Results, new JsonSerializerOptions { WriteIndented = true }));
Console.WriteLine($"Synthetic test results: {Path.Combine(audit.Root, "results.json")}");
return audit.Failed == 0 ? 0 : 1;

sealed class Audit
{
    public string Root { get; } = Path.Combine(AppContext.BaseDirectory, "test-data", Guid.NewGuid().ToString("N"));
    public DateTime Epoch { get; } = new(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
    public List<object> Results { get; } = [];
    public int Passed { get; private set; }
    public int Failed { get; private set; }
    public Audit() => Directory.CreateDirectory(Root);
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
        var settings = new ServiceSettingsStore(paths);
        ClientSubscriptionProfile Profile(string id) => new()
        {
            Id = id, Mode = "All", PlateRequired = Kinds.Contains("plate"), FaceRequired = Kinds.Contains("face"),
            PalmRequired = Kinds.Contains("palm"), WindowMs = 0, CooldownSeconds = scenarioCooldown
        };
        var config = settings.Service;
        config.HistorySubscription.Profiles = duplicateProfile ? [Profile("one"), Profile("two")] : [Profile("one")];
        config.Triggers = [new TriggerDefinition { Id = "test-trigger", Kinds = [triggerKind], CooldownSeconds = triggerCooldown }];
        config.Invocations = [];
        settings.SaveService(config);
        _host = new DetectionRuntimeHost(paths, settings, Store, new ArtifactStore(paths),
            new RecordingHubContext(new RecordingClients("audit")), _gateway, NullLogger<DetectionRuntimeHost>.Instance);
    }
    public async Task Emit(double seconds)
    {
        using var bitmap = new Bitmap(16, 16);
        Type pendingType = typeof(DetectionRuntimeHost).GetNestedType("PendingComponent", BindingFlags.NonPublic)!;
        Type workType = typeof(DetectionRuntimeHost).GetNestedType("DetectionWork", BindingFlags.NonPublic)!;
        Array components = Array.CreateInstance(pendingType, Kinds.Length);
        long frame = ++_frame;
        for (int i = 0; i < Kinds.Length; i++)
        {
            AnalysisKind kind = Enum.Parse<AnalysisKind>(Kinds[i], true);
            var detection = new AnalysisDetection(kind, kind == AnalysisKind.Plate ? "TEST-PLATE" : "Test Person", .99f,
                new Rectangle(0, 0, 8, 8), 1, new Dictionary<string, object?>
                {
                    ["Accepted"] = true, ["PlateText"] = "TEST-PLATE", ["Recognized"] = true,
                    ["IdentityId"] = "test-person", ["ProcessingItemId"] = Kinds[i], ["RoiId"] = "roi",
                    ["HistoryEventCooldownSeconds"] = 1200
                });
            components.SetValue(Activator.CreateInstance(pendingType, detection, detection.Bounds, bitmap, frame, _audit.Epoch.AddSeconds(seconds)), i);
        }
        object work = Activator.CreateInstance(workType, "synthetic-camera", components, "Independent", "session")!;
        // Exercise the real persistence/correlation/trigger orchestration with synthetic
        // images; StartAsync and camera capture are deliberately never invoked.
        await (Task)typeof(DetectionRuntimeHost).GetMethod("PersistEventAsync", Private)!.Invoke(_host, [work, CancellationToken.None])!;
    }
    public DetectionEventEnvelope[] Scenarios() => Store.ReadLatest(100).Where(item => item.RecordKind == "Scenario").ToArray();
    public async ValueTask DisposeAsync()
    {
        await _host.DisposeAsync();
        _gateway.Dispose();
        Store.Dispose();
    }
}
