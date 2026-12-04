using System.Text.Json;
using System.Text.Json.Nodes;
using HshDetectionService;

static class LiveArtifactChecks
{
    public static async Task Run(Action<bool, string> check, string root)
    {
        var paths = new ServicePaths(root);
        paths.EnsureDirectories();
        using var store = new EventStore(paths);
        var settings = new ServiceSettingsStore(paths);
        const string historyId = "test-live-history", externalId = "test-live-external";
        var historyClients = new RecordingClients(historyId);
        var externalClients = new RecordingClients(externalId);
        var history = new DetectionHub(store, settings) { Context = new RecordingContext(historyId), Clients = historyClients, Groups = new RecordingGroups() };
        var external = new DetectionHub(store, settings) { Context = new RecordingContext(externalId), Clients = externalClients, Groups = new RecordingGroups() };
        var broadcast = new RecordingHubContext(historyClients);
        var managementMessages = historyClients.For(historyId).Messages;
        var externalLive = historyClients.For(externalId).Messages;
        var replay = externalClients.For(externalId).Messages;
        await history.OnConnectedAsync();
        await external.OnConnectedAsync();
        try
        {
            await history.SubscribeHistory();
            await external.Subscribe();
            managementMessages.Clear();
            replay.Clear();
            var plate = store.Append(new DetectionEventEnvelope
            {
                RecordKind = "Detection", EventType = "PlateDetected", Scenario = "PlateOnly",
                Components = new() { ["plate"] = new JsonObject { ["kind"] = "Plate", ["plateText"] = "TEST" } }
            });
            var scenario = store.Append(new DetectionEventEnvelope
            {
                RecordKind = "Scenario", ScenarioId = "test-plate", Scenario = "PlateOnly",
                DetectionIds = new() { ["plate"] = plate.Sequence }
            }, invocations: [new InvocationDefinition { Id = "outbound" }], awaitArtifacts: true);
            var metadata = store.Get(scenario.EventId)!;
            check(metadata.Components.ContainsKey("plate") && metadata.Artifacts.Count == 0,
                "Committed history must already carry scenario components while images are pending");
            check(store.CurrentSequence() == scenario.Sequence && store.CurrentSequence(readyForNotifications: true) == plate.Sequence,
                "Management history may advance past an incomplete scenario; notification replay must stop before it");
            check(store.ReadPendingInvocationJobs(DateTime.UtcNow.AddMinutes(1)).Count == 0, "An outbound invocation must wait for images");
            await DetectionHub.PublishAsync(broadcast, plate, CancellationToken.None, [], EventAudience.History);
            await DetectionHub.PublishAsync(broadcast, metadata, CancellationToken.None, [], EventAudience.History);
            check(managementMessages.Select(message => message.Method).SequenceEqual(["history", "history"]) && externalLive.Count == 0,
                "Only management clients receive the observation and scenario metadata before image persistence");
            await external.Subscribe();
            check(replay.All(message => message.Method != "detection") && ReplayWatermark(replay) == plate.Sequence,
                "A reconnect while images are pending must not consume or skip the pending notification");
            replay.Clear();

            plate.Artifacts.Add(new EventArtifactDescriptor { ArtifactId = "test-crop", Type = "PlateCrop", DetectionId = plate.Sequence });
            store.UpdateObservationArtifacts(plate);
            var complete = store.Get(scenario.EventId)!;
            foreach (var item in new[] { plate, complete })
            {
                await DetectionHub.PublishAsync(broadcast, item, CancellationToken.None, [], EventAudience.Artifacts);
                var (method, args) = managementMessages.Last();
                var patch = JsonSerializer.SerializeToNode(args.Single(), ServiceJson.Options)!.AsObject();
                check(method == "historyArtifacts" && patch.Count == 3 && patch["sequence"]!.GetValue<long>() == item.Sequence &&
                    patch["eventId"]!.GetValue<string>() == item.EventId && patch["artifacts"]![0]!["artifactId"]!.GetValue<string>() == "test-crop",
                    "The image update must contain only the original row identity and artifact descriptors");
            }
            check(externalLive.Count == 0, "Image patches must stay on the management connection");
            await DetectionHub.PublishAsync(broadcast, complete, CancellationToken.None, [], EventAudience.Notifications, releaseForReplay: store);
            store.MarkArtifactsComplete(scenario.Sequence);
            check(store.CurrentSequence(readyForNotifications: true) == scenario.Sequence &&
                store.ReadPendingInvocationJobs(DateTime.UtcNow.AddMinutes(1)).Single().EventId == scenario.EventId,
                "Completing images must release the original replay cursor and exactly one invocation job");
            var notification = (DetectionEventEnvelope)externalLive.Single().Args.Single()!;
            check(managementMessages.Count == 4 && externalLive.Single().Method == "detection" && notification.EventId == scenario.EventId &&
                notification.Artifacts.Single().ArtifactId == "test-crop", "External delivery must contain the ready image without inserting another history card");
            await external.Subscribe(plate.Sequence);
            check(((DetectionEventEnvelope)replay.Single(message => message.Method == "detection").Args.Single()!).Artifacts.Count == 1 &&
                ReplayWatermark(replay) == scenario.Sequence, "A reconnect from the held cursor must replay the completed scenario with its image");
        }
        finally
        {
            await external.OnDisconnectedAsync(null);
            await history.OnDisconnectedAsync(null);
        }
    }

    private static long ReplayWatermark(List<(string Method, object?[] Args)> messages)
    {
        var completion = messages.Single(message => message.Method == "replayCompleted").Args.Single();
        return JsonSerializer.SerializeToNode(completion, ServiceJson.Options)!["lastSequence"]!.GetValue<long>();
    }
}
