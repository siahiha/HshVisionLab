using System.Text.Json.Nodes;
using HshDetectionService;
using Microsoft.Data.Sqlite;

try
{
int checks = 0;
void Check(bool condition, string message)
{
    if (!condition) throw new Exception(message);
    checks++;
}
using var testData = new TestDataDirectory();
string root = testData.Root;
var paths = new ServicePaths(root);
paths.EnsureDirectories();
DateTime now = DateTime.UtcNow;
if (args.FirstOrDefault() == "--parking-timing")
{
    try { ParkingTimingChecks.Benchmark(args[1]); }
    catch (Exception ex) { Console.Error.WriteLine($"Parking timing unavailable ({ex.GetType().Name})."); Environment.ExitCode = 1; }
    return;
}
if (args.Contains("--camera-sources"))
{
    await CameraSourceSetupChecks.Run(Check);
    await CameraOnvifChecks.Run(Check);
    Console.WriteLine($"PASS: {checks} camera source checks.");
    return;
}
if (args.FirstOrDefault() == "--parking-models")
{
    if (args.Length > 2) throw new ArgumentException("Usage: --parking-models [image-file]");
    ParkingModelChecks.Run(Check, args.Length == 2 ? args[1] : null);
    if (args.Length == 2) await ParkingModelChecks.CheckSamplerAsync(Check, args[1]);
    Console.WriteLine($"PASS: {checks} parking model checks.");
    return;
}
if (args.Contains("--parking-status"))
{
    await ParkingSpotStatusChecks.Run(Check, Path.Combine(root, "parking-status"));
    Console.WriteLine($"PASS: {checks} parking status API checks.");
    return;
}
if (args.Contains("--parking"))
{
    await ParkingSpotStatusChecks.Run(Check, Path.Combine(root, "parking-status"));
    await ParkingBackgroundChecks.Run(Check, Path.Combine(root, "parking-background"));
    await ParkingTimingChecks.Run(Check);
    ParkingDiscoveryChecks.Run(Check);
    await ParkingDiscoveryChecks.RunSamplerAsync(Check);
    await ParkingDiscoveryStreamChecks.Run(Check);
    ParkingOccupancyChecks.Run(Check);
    ParkingHistoryStoreChecks.Run(Check, Path.Combine(root, "parking-history"));
    await ParkingStoreChecks.Run(Check, Path.Combine(root, "parking-store"));
    Console.WriteLine($"PASS: {checks} parking checks.");
    return;
}
if (args.Contains("--parking-background"))
{
    await ParkingBackgroundChecks.Run(Check, Path.Combine(root, "parking-background"));
    Console.WriteLine($"PASS: {checks} background parking checks.");
    return;
}
if (args.Contains("--parking-cadence"))
{
    await ParkingTimingChecks.Run(Check);
    Console.WriteLine($"PASS: {checks} parking cadence checks.");
    return;
}
if (args.Contains("--parking-assignment"))
{
    ParkingSupportPointChecks.Run(Check);
    ParkingAssignmentChecks.Run(Check);
    Console.WriteLine($"PASS: {checks} parking assignment checks.");
    return;
}
if (args.Contains("--parking-discovery"))
{
    ParkingDiscoveryChecks.Run(Check);
    await ParkingDiscoveryChecks.RunSamplerAsync(Check);
    await ParkingDiscoveryStreamChecks.Run(Check);
    Console.WriteLine($"PASS: {checks} parking discovery checks.");
    return;
}
if (args.Contains("--supplementary-ocr"))
{
    PlatePipelineDependencyChecks.Run(Check);
    PartialPlateDecoderChecks.Run(Check);
    SupplementaryInlineChecks.Run(Check);
    SupplementaryQueueChecks.Run(Check);
    Console.WriteLine($"PASS: {checks} supplementary OCR checks.");
    return;
}
if (args.Contains("--rejected-plate-storage"))
{
    await RejectedPlateStorageChecks.Run(Check, Path.Combine(root, "rejected-plate-storage"));
    Console.WriteLine($"PASS: {checks} rejected plate storage checks.");
    return;
}
if (args.Contains("--live-artifacts"))
{
    await LiveArtifactChecks.Run(Check, Path.Combine(root, "live-artifacts"));
    Console.WriteLine($"PASS: {checks} live history and image delivery checks.");
    return;
}
if (args.Contains("--preview-overlays"))
{
    PreviewOverlayChecks.Run(Check, Path.Combine(root, "preview-overlays"));
    Console.WriteLine($"PASS: {checks} preview overlay checks.");
    return;
}
if (args.Contains("--database-maintenance"))
{
    try
    {
        await DatabaseMaintenanceChecks.Run(Check, Path.Combine(root, "maintenance"));
        Console.WriteLine($"PASS: {checks} database maintenance checks.");
    }
    catch (Exception ex) { Console.Error.WriteLine(ex); Environment.ExitCode = 1; }
    return;
}
if (args.Contains("--history-deletion-web-contract"))
{
    await HistoryDeletionWebContractChecks.Run(Check, Path.Combine(root, "web-contract"));
    Console.WriteLine($"PASS: {checks} web/API deletion contract checks.");
    return;
}
if (args.Contains("--history-deletion-load"))
{
    await HistoryDeletionLoadChecks.Run(Check, Path.Combine(root, "deletion-load"));
    await HistoryDeletionProgressChecks.Run(Check, Path.Combine(root, "deletion-progress"));
    Console.WriteLine($"PASS: {checks} history deletion load checks.");
    return;
}
DetectionEventEnvelope Observation(string kind, int offset = 0, string camera = "test-camera", string roi = "roi-a", string? person = null)
{
    return new DetectionEventEnvelope
    {
        RecordKind = "Detection", EventId = Guid.NewGuid().ToString("N"), EventType = kind + "Detected", Scenario = kind,
        OccurredAtUtc = now.AddMilliseconds(offset), ReceivedAtUtc = now,
        Source = new JsonObject { ["cameraId"] = camera, ["roiId"] = roi, ["taskId"] = kind, ["sourceFrameSequence"] = offset == 0 ? 10 : 11 },
        Components = new() { [kind] = new JsonObject { ["kind"] = char.ToUpperInvariant(kind[0]) + kind[1..],
            ["label"] = person ?? kind, ["confidence"] = .9, ["plateText"] = kind == "plate" ? "TEST-11" : null,
            ["recognitionStatus"] = person is null ? "Unknown" : "Matched",
            ["recognition"] = new JsonObject { ["personId"] = person } } }
    };
}
var profile = new ClientSubscriptionProfile { Id = "entry", Name = "Plate and face", PlateRequired = true, FaceRequired = true, WindowMs = 1500 };
using (var store = new EventStore(paths))
{
    var face = store.Append(Observation("face", person: "person-10"), invocations: [new()]);
    Check(store.Get(face.EventId)?.RecordKind == "Detection", "Unmatched face must persist");
    Check(store.ReadPendingInvocationJobs(now.AddDays(1)).Count == 0, "Raw observations must not enqueue notifications");
    Check(ScenarioEngine.Complete(profile, face, [face], true) is null, "Face alone must not complete pair");
    Check(!ClientEventDelivery.IsNotification(face), "Face alone must not notify clients");
    var plate = store.Append(Observation("plate"));
    Check(ScenarioEngine.Complete(profile, plate, [plate], true) is null, "Plate alone must not complete pair");
    var palm = store.Append(Observation("palm", person: "person-10"));
    var scenario = ScenarioEngine.Complete(profile, plate, [face, plate, palm], true)!;
    Check(scenario is not null && scenario.DetectionIds.Count == 3, "Optional palm must be referenced with mandatory pair");
    Check(scenario!.DetectionIds["face"] == face.Sequence && scenario.DetectionIds["plate"] == plate.Sequence, "Scenario must refer to original IDs");
    face.Artifacts.Add(new() { ArtifactId = "face-image", DetectionId = face.Sequence, Type = "DetectionCrop" });
    plate.Artifacts.Add(new() { ArtifactId = "plate-image", DetectionId = plate.Sequence, Type = "PlateCrop" });
    store.UpdateObservationArtifacts(face); store.UpdateObservationArtifacts(plate);
    var trigger = new TriggerDefinition { Id = "client-a", ScenarioIds = [profile.Id], IncludeFace = false, IncludePalm = false };
    Check(TriggerTestEvaluator.Evaluate(trigger, scenario).Matched, "Completed scenario must match client trigger");
    Check(!TriggerTestEvaluator.Evaluate(trigger, plate).Matched, "Trigger must reject raw observations");
    scenario.Trigger = new JsonObject { ["matched"] = true, ["matchingTriggerIds"] = new JsonArray("client-a") };
    scenario.OccurredAtUtc = now.AddMilliseconds(1);
    store.Append(scenario, ScenarioEngine.CooldownKey(scenario), [new InvocationDefinition { Id = "outbound" }]);
    Check(store.ReadPendingInvocationJobs(now.AddDays(1)).Count == 1, "Only completed scenarios enqueue outbound jobs");
    Check(store.HasCompletion(scenario), "Completion references must deduplicate replay");
    var hydrated = store.Get(scenario.EventId)!;
    Check(hydrated.Components.Count == 3 && hydrated.Artifacts.Count == 2, "Read must resolve original component/image references");
    Check(store.ReadAfter(0, 10).Last().DetectionIds.Count == 3, "Replay must hydrate references");
    Check(store.ReadLatest(10).First().Components.Count == 3, "Latest history must hydrate references");
    await InvocationDispatchChecks.Run(Check, Path.Combine(root, "dispatch"), hydrated);
    Check(store.Get(face.Sequence.ToString())?.EventId == face.EventId, "Numeric reference lookup must resolve raw record");
    var output = ClientEventDelivery.Project(hydrated, new ClientSubscription { TriggerIds = [trigger.Id] }, [trigger]);
    Check(output.Components.Count == 1 && output.Components.ContainsKey("plate"), "Client A must receive only selected plate data");
    Check(output.DetectionIds.Count == 1 && output.Artifacts.Single().ArtifactId == "plate-image", "Projection must remove face/palm references and images");
    Check(hydrated.Components.Count == 3, "Client projection must never mutate stored/shared record");
    var noImages = ClientEventDelivery.Project(hydrated, new ClientSubscription { IncludeArtifacts = false }, []);
    Check(noImages.Artifacts.Count == 0 && noImages.Components.Count == 3, "Image selection must work independently");
    var wrongScenario = new TriggerDefinition { ScenarioIds = ["another-scenario"] };
    Check(!TriggerTestEvaluator.Evaluate(wrongScenario, hydrated).Matched, "Trigger must honor selected scenario definitions");
    long beforeInvalid = store.CurrentSequence();
    try
    {
        store.Append(new DetectionEventEnvelope { RecordKind = "Scenario", EventId = "invalid-ref", DetectionIds = new() { ["face"] = -1 } });
        throw new Exception("Invalid reference was accepted");
    }
    catch (InvalidDataException) { }
    Check(store.CurrentSequence() == beforeInvalid && store.Get("invalid-ref") is null, "Invalid references must roll back the entire scenario transaction");
    scenario.Source["notificationSuppressed"] = true;
    Check(!ClientEventDelivery.IsNotification(scenario) && store.Get(plate.EventId) is not null, "Cooldown must not erase raw history");
    using (var connection = new SqliteConnection($"Data Source={store.DatabasePath}"))
    {
        connection.Open();
        using var sql = connection.CreateCommand();
        sql.CommandText = "SELECT PayloadJson FROM DetectionEvents WHERE RecordKind = 'Scenario'";
        var payload = JsonNode.Parse((string)sql.ExecuteScalar()!)!;
        Check(payload["components"]!.AsObject().Count == 0 && payload["artifacts"]!.AsArray().Count == 0, "Scenario persistence must not duplicate observations/images");
        sql.CommandText = "SELECT COUNT(*) FROM ScenarioDetections";
        Check(Convert.ToInt32(sql.ExecuteScalar()) == 3, "Relational references must be persisted");
    }
    profile.PalmRequired = true;
    Check(ScenarioEngine.Complete(profile, plate, [face, plate], true) is null, "All three mandatory types must be required");
    Check(ScenarioEngine.Complete(profile, palm, [face, plate, palm], true)?.DetectionIds.Count == 3, "Three-way mandatory scenario must complete");
    profile.PalmRequired = false;
    var wrongCamera = store.Append(Observation("face", camera: "other-camera", person: "person-10"));
    Check(ScenarioEngine.Complete(profile, plate, [plate, wrongCamera], true) is null, "No cross-camera correlation");
    var wrongRoi = store.Append(Observation("face", roi: "other-roi", person: "person-10"));
    Check(ScenarioEngine.Complete(profile, plate, [plate, wrongRoi], true) is null, "Same-ROI constraint must be respected");
    Check(ScenarioEngine.Complete(profile, plate, [plate, wrongRoi], false) is not null, "Explicit cross-ROI mode must work");
    var oldFace = store.Append(Observation("face", -1600, person: "person-10"));
    Check(ScenarioEngine.Complete(profile, plate, [plate, oldFace], true) is null, "Expired mandatory observations must not complete");
    var ambiguous = store.Append(Observation("face", person: "different-person"));
    Check(ScenarioEngine.Complete(profile, plate, [face, ambiguous, plate], true) is null, "Ambiguous people must not be arbitrarily associated");
    profile.WindowMs = 0;
    Check(ScenarioEngine.Complete(profile, plate, [face, plate], true) is not null, "Zero window must allow same-image pair");
    var laterFace = store.Append(Observation("face", 1, person: "person-10"));
    Check(ScenarioEngine.Complete(profile, laterFace, [laterFace, plate], true) is null, "Zero window must forbid different-frame pair");
    laterFace.Source["sourceFrameSequence"] = 10;
    Check(ScenarioEngine.Complete(profile, laterFace, [laterFace, plate], true) is not null, "Same image must match despite different callback timestamps");
    var palmUnknown = new TriggerDefinition { Kinds = ["PalmUnknown"] };
    Check(!TriggerTestEvaluator.Evaluate(palmUnknown, hydrated).Matched, "PalmUnknown must reject recognized palm");
    var settings = new ServiceSettingsStore(paths);
    var config = settings.Service; config.Triggers = [trigger]; settings.SaveService(config);
    var clients = new RecordingClients("external");
    var external = new DetectionHub(store, settings) { Context = new RecordingContext("external"), Clients = clients, Groups = new RecordingGroups() };
    var historyClients = new RecordingClients("management");
    var management = new DetectionHub(store, settings) { Context = new RecordingContext("management"), Clients = historyClients, Groups = new RecordingGroups() };
    try
    {
        await external.OnConnectedAsync(); await management.OnConnectedAsync();
        await external.Subscribe(0, new ClientSubscription { TriggerIds = [trigger.Id] });
        var replay = clients.For("external").Messages.Where(message => message.Method == "detection").ToArray();
        Check(replay.Length == 1, "Client replay must include only completed scenarios, not raw detections");
        var replayCompleted = clients.For("external").Messages.Single(message => message.Method == "replayCompleted").Args[0]!;
        Check(Convert.ToInt64(replayCompleted.GetType().GetProperty("lastSequence")!.GetValue(replayCompleted)) == store.CurrentSequence(), "Filtered replay cursor must advance over raw records too");
        Check(((DetectionEventEnvelope)replay[0].Args[0]!).Components.Keys.SequenceEqual(["plate"]), "Replay must apply client output selection");
        await management.SubscribeHistory(store.CurrentSequence());
        clients.For("external").Messages.Clear();
        historyClients.For("management").Messages.Clear();
        var context = new RecordingHubContext(clients);
        await DetectionHub.PublishAsync(context, plate, CancellationToken.None, [trigger]);
        Check(clients.For("external").Messages.Count == 0, "Live raw observations must never notify external clients");
        Check(clients.For("management").Messages.Single().Method == "history", "Management must still receive independent observations");
        await DetectionHub.PublishAsync(context, hydrated, CancellationToken.None, [trigger]);
        Check(clients.For("external").Messages.Single().Method == "detection", "Live completed scenario must notify subscribed client");
        Check(((DetectionEventEnvelope)clients.For("external").Messages.Single().Args[0]!).DetectionIds.Count == 1, "Live notification must use selected reference set");
        await DetectionHub.PublishAsync(context, scenario, CancellationToken.None, [trigger]);
        Check(clients.For("external").Messages.Count == 1, "Cooldown-suppressed scenario must not notify");
        await external.Subscribe(store.CurrentSequence(), new ClientSubscription { TriggerIds = ["different-client"] });
        clients.For("external").Messages.Clear();
        await DetectionHub.PublishAsync(context, hydrated, CancellationToken.None, [trigger]);
        Check(clients.For("external").Messages.Count == 0, "Unrelated trigger subscriptions must not receive scenario");
    }
    finally { await external.OnDisconnectedAsync(null); await management.OnDisconnectedAsync(null); }
    var deleted = store.Delete(now, now);
    Check(deleted.Contains(scenario.EventId) && store.Get(scenario.EventId) is null, "Deleting observations must delete dependent scenario records");
    Check(store.Get(oldFace.EventId) is not null && store.Get(laterFace.EventId) is not null, "Range deletion must preserve unrelated observations");
}
// Additive migration keeps the old history readable and excludes it from notifications.
var legacyPaths = new ServicePaths(Path.Combine(root, "legacy")); legacyPaths.EnsureDirectories();
using (var connection = new SqliteConnection($"Data Source={legacyPaths.EventDatabasePath}"))
{
    connection.Open(); using var sql = connection.CreateCommand();
    sql.CommandText = "CREATE TABLE DetectionEvents(Sequence INTEGER PRIMARY KEY AUTOINCREMENT, EventId TEXT UNIQUE NOT NULL, EventType TEXT NOT NULL, Scenario TEXT NOT NULL, OccurredAtUtc TEXT NOT NULL, PayloadJson TEXT NOT NULL); INSERT INTO DetectionEvents(EventId, EventType, Scenario, OccurredAtUtc, PayloadJson) VALUES ('old', 'PlateDetected', 'PlateOnly', '2026-01-01T00:00:00Z', '{\"eventId\":\"old\"}');";
    sql.ExecuteNonQuery();
}
using (var migrated = new EventStore(legacyPaths))
{
    Check(migrated.Get("old")?.RecordKind == "Legacy", "Legacy history must survive schema migration");
    Check(!ClientEventDelivery.IsNotification(migrated.Get("old")!), "Legacy records must not generate completion notifications");
    Check(migrated.Append(Observation("plate")).Sequence == 2, "Migration must preserve ID sequence");
}
CameraProcessingDefaultsChecks.Run(Check);
CameraHistoryDependencyChecks.Run(Check);
DetectionComponentChecks.Run(Check);
SupplementaryInlineChecks.Run(Check);
SupplementaryQueueChecks.Run(Check);
RepeatFlowChecks.Run(Check, Path.Combine(root, "repeat-checks"), now);
await LiveArtifactChecks.Run(Check, Path.Combine(root, "live-artifacts"));
await RejectedPlateStorageChecks.Run(Check, Path.Combine(root, "rejected-plate-storage"));
IdentityReadChecks.Run(Check, Path.Combine(root, "identity-reads"));
RecordKindReadChecks.Run(Check, Path.Combine(root, "record-kind-checks"), now);
ScenarioPresentationChecks.Run(Check, Path.Combine(root, "presentation-checks"), now);
ScenarioCooldownChecks.Run(Check, Path.Combine(root, "scenario-cooldown-checks"), now);
await HistoryDeletionChecks.Run(Check, Path.Combine(root, "history-deletion-checks"), now);
await HistoryFilterChecks.Run(Check, Path.Combine(root, "history-filter-checks"), now);
await HistoryDeletionLoadChecks.Run(Check, Path.Combine(root, "deletion-load"));
await HistoryDeletionProgressChecks.Run(Check, Path.Combine(root, "deletion-progress"));
Console.WriteLine($"PASS: {checks} persistence, repeat-control and client-delivery checks.");
}
catch (Exception ex)
{
    Console.Error.WriteLine(ex);
    Environment.ExitCode = 1;
}
