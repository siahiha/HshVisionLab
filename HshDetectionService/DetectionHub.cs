using System.Collections.Concurrent;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.SignalR;

namespace HshDetectionService;

public enum EventAudience { All, History, Artifacts, Notifications, RejectedPlate }

public sealed class DetectionHub : Hub
{
    public const string LiveGroup = "detection-live";
    private static readonly SemaphoreSlim ReplayGate = new(1, 1);
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, ClientSubscription> Subscriptions = new(StringComparer.Ordinal);
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, System.Collections.Concurrent.ConcurrentDictionary<string, DateTime>> LastDelivered = new(StringComparer.Ordinal);
    private readonly IEventReplayReader _events;
    private readonly IServiceSettingsReader _settings;
    private static readonly ConcurrentDictionary<string, bool> HistoryConnections = new(StringComparer.Ordinal);

    public DetectionHub(EventStore events, ServiceSettingsStore settings)
        : this((IEventReplayReader)events, settings)
    {
    }

    internal DetectionHub(IEventReplayReader events, IServiceSettingsReader settings)
    {
        _events = events;
        _settings = settings;
    }

    public override Task OnConnectedAsync()
    {
        Subscriptions[Context.ConnectionId] = new ClientSubscription();
        LastDelivered[Context.ConnectionId] = new System.Collections.Concurrent.ConcurrentDictionary<string, DateTime>(StringComparer.OrdinalIgnoreCase);
        return base.OnConnectedAsync();
    }

    public override Task OnDisconnectedAsync(Exception? exception)
    {
        Subscriptions.TryRemove(Context.ConnectionId, out _);
        HistoryConnections.TryRemove(Context.ConnectionId, out _);
        LastDelivered.TryRemove(Context.ConnectionId, out _);
        return base.OnDisconnectedAsync(exception);
    }

    public Task Subscribe(long lastSequence = 0, ClientSubscription? subscription = null) =>
        SubscribeCore(lastSequence, subscription, false);

    // Management history is explicitly separate from client notifications.
    public Task SubscribeHistory(long lastSequence = 0) => SubscribeCore(lastSequence, null, true);

    private async Task SubscribeCore(long lastSequence, ClientSubscription? subscription, bool history)
    {
        HistoryConnections[Context.ConnectionId] = history;
        Subscriptions[Context.ConnectionId] = (subscription ?? new ClientSubscription()).Normalize();
        await ReplayGate.WaitAsync(Context.ConnectionAborted);
        try
        {
            long? oldest = _events.OldestSequence();
            if (oldest is long first && lastSequence < first - 1)
            {
                await Clients.Caller.SendAsync("cursorExpired", new { requestedAfter = lastSequence, availableFrom = first, requiresResync = true }, Context.ConnectionAborted);
                await Groups.RemoveFromGroupAsync(Context.ConnectionId, LiveGroup);
                return;
            }

            long watermark = _events.CurrentSequence(readyForNotifications: !history);
            IReadOnlyList<TriggerDefinition> triggers = _settings.Service.Triggers;
            await Clients.Caller.SendAsync("replayStarted", new { requestedAfter = lastSequence, watermark }, Context.ConnectionAborted);
            long cursor = lastSequence;
            while (cursor < watermark)
            {
                IReadOnlyList<DetectionEventEnvelope> batch = _events.ReadAfter(cursor, 500, watermark, scenariosOnly: !history);
                if (batch.Count == 0) break;
                foreach (DetectionEventEnvelope item in batch)
                {
                    if (history)
                        await Clients.Caller.SendAsync("history", item, Context.ConnectionAborted);
                    else if (Matches(item, Subscriptions[Context.ConnectionId]) &&
                        PassesCooldown(Context.ConnectionId, item, Subscriptions[Context.ConnectionId]))
                        await Clients.Caller.SendAsync("detection", ClientEventDelivery.Project(item, Subscriptions[Context.ConnectionId], triggers), Context.ConnectionAborted);
                    cursor = item.Sequence;
                }
            }
            await Clients.Caller.SendAsync("replayCompleted", new { lastSequence = watermark, watermark }, Context.ConnectionAborted);
        }
        finally { ReplayGate.Release(); }
    }

    public static async Task PublishAsync(
        IHubContext<DetectionHub> hub,
        DetectionEventEnvelope item,
        CancellationToken cancellationToken,
        IReadOnlyList<TriggerDefinition>? triggers = null,
        EventAudience audience = EventAudience.All,
        EventStore? releaseForReplay = null)
    {
        await ReplayGate.WaitAsync(cancellationToken);
        try
        {
            foreach ((string connectionId, ClientSubscription subscription) in Subscriptions.ToArray())
            {
                if (HistoryConnections.TryGetValue(connectionId, out bool history) && history)
                {
                    if (audience == EventAudience.RejectedPlate)
                        await hub.Clients.Client(connectionId).SendAsync("rejectedPlate", item, cancellationToken);
                    else if (audience == EventAudience.Artifacts)
                        await hub.Clients.Client(connectionId).SendAsync("historyArtifacts", new { eventId = item.EventId, sequence = item.Sequence, artifacts = item.Artifacts }, cancellationToken);
                    else if (audience != EventAudience.Notifications)
                        await hub.Clients.Client(connectionId).SendAsync("history", item, cancellationToken);
                    continue;
                }
                if (audience is EventAudience.History or EventAudience.Artifacts or EventAudience.RejectedPlate)
                    continue;
                if (!Matches(item, subscription) || !PassesCooldown(connectionId, item, subscription))
                    continue;
                await hub.Clients.Client(connectionId).SendAsync("detection", ClientEventDelivery.Project(item, subscription, triggers ?? []), cancellationToken);
            }
        }
        finally
        {
            // Advance the external cursor while replay is excluded. A new
            // subscriber then receives this scenario via live delivery or replay.
            releaseForReplay?.MarkArtifactsComplete(item.Sequence);
            ReplayGate.Release();
        }
    }

    internal static bool Matches(DetectionEventEnvelope item, ClientSubscription subscription)
    {
        subscription.Normalize();
        if (!ClientEventDelivery.IsNotification(item)) return false;
        if (subscription.TriggerIds.Count > 0 && !subscription.TriggerIds.Any(id => ClientEventDelivery.MatchesTrigger(item, id)))
            return false;
        if (subscription.Profiles.Count > 0)
            return subscription.Profiles.Any(profile => MatchesSingle(item, profile));
        return MatchesSingle(item, subscription);
    }

    internal static bool MatchesSingle(DetectionEventEnvelope item, ClientSubscriptionFilter profile)
    {
        profile.NormalizeFields();
        string? cameraId = item.Source["cameraId"]?.GetValue<string>();
        string? roiId = item.Source["roiId"]?.GetValue<string>();
        if (profile.CameraIds.Count > 0 &&
            !profile.CameraIds.Contains(cameraId ?? string.Empty, StringComparer.OrdinalIgnoreCase))
            return false;
        if (profile.RoiIds.Count > 0 &&
            !profile.RoiIds.Contains(roiId ?? string.Empty, StringComparer.OrdinalIgnoreCase) &&
            !(item.Source["roiIds"] is JsonArray roiIds && roiIds.Any(id => profile.RoiIds.Contains(id?.ToString() ?? "", StringComparer.OrdinalIgnoreCase))))
            return false;
        int associationAgeMs = item.Source["associationAgeMs"]?.GetValue<int>() ?? 0;
        if (profile.WindowMs > 0 && associationAgeMs > profile.WindowMs) return false;

        bool hasPlate = item.Components.ContainsKey("plate");
        bool hasFace = item.Components.TryGetValue("face", out JsonObject? face);
        bool hasPalm = item.Components.TryGetValue("palm", out JsonObject? palm);
        bool knownFace = hasFace && string.Equals(
            face?["recognitionStatus"]?.GetValue<string>(), "Matched", StringComparison.OrdinalIgnoreCase);
        bool knownPalm = hasPalm && string.Equals(
            palm?["recognitionStatus"]?.GetValue<string>(), "Matched", StringComparison.OrdinalIgnoreCase);
        if (profile.FaceRequired && (!hasFace || !profile.IncludeUnknownFace && !knownFace))
            return false;
        if (profile.PlateRequired && !hasPlate) return false;
        if (profile.PalmRequired && (!hasPalm || !profile.IncludeUnknownPalm && !knownPalm))
            return false;

        if (profile.Mode.Equals("Plate", StringComparison.OrdinalIgnoreCase))
        {
            if (!hasPlate) return false;
            return true;
        }

        if (profile.Mode.Equals("KnownFace", StringComparison.OrdinalIgnoreCase))
        {
            if (!knownFace) return false;
            return true;
        }
        if (profile.Mode.Equals("Palm", StringComparison.OrdinalIgnoreCase))
        {
            if (!hasPalm) return false;
            if (!profile.IncludeUnknownPalm && !knownPalm) return false;
            return true;
        }
        if (profile.Mode.Equals("KnownPalm", StringComparison.OrdinalIgnoreCase))
        {
            if (!knownPalm) return false;
            return true;
        }



        return hasPlate || hasFace || hasPalm;
    }

    private static bool PassesCooldown(string connectionId, DetectionEventEnvelope item, ClientSubscription subscription)
    {
        subscription.Normalize();
        if (subscription.Profiles.Count == 0 && subscription.CooldownSeconds <= 0) return true;
        ConcurrentDictionary<string, DateTime> delivered = LastDelivered.GetOrAdd(
            connectionId,
            _ => new ConcurrentDictionary<string, DateTime>(StringComparer.OrdinalIgnoreCase));
        bool allowed = PassesCooldown(delivered, item, subscription);
        DateTime now = DateTime.UtcNow;
        foreach (string oldKey in delivered.Where(pair => (now - pair.Value).TotalHours > 24).Select(pair => pair.Key).ToArray())
            delivered.TryRemove(oldKey, out _);
        return allowed;
    }

    internal static bool PassesHistoryCooldown(
        IDictionary<string, DateTime> delivered,
        DetectionEventEnvelope item,
        ClientSubscription subscription) => PassesCooldown(delivered, item, subscription);

    private static bool PassesCooldown(
        IDictionary<string, DateTime> delivered,
        DetectionEventEnvelope item,
        ClientSubscription subscription)
    {
        subscription.Normalize();
        if (subscription.Profiles.Count > 0)
        {
            foreach (ClientSubscriptionProfile profile in subscription.Profiles)
            {
                if (!MatchesSingle(item, profile)) continue;
                if (profile.CooldownSeconds <= 0 || PassesCooldown(delivered, item, profile.Id, profile.CooldownSeconds))
                    return true;
            }
            return false;
        }
        if (subscription.CooldownSeconds <= 0) return true;
        return PassesCooldown(delivered, item, "legacy", subscription.CooldownSeconds);
    }

    private static bool PassesCooldown(
        IDictionary<string, DateTime> delivered,
        DetectionEventEnvelope item,
        string profileId,
        int cooldownSeconds)
    {
        string key = $"{profileId}:{BuildCooldownKey(item)}";
        DateTime now = DateTime.UtcNow;
        if (delivered.TryGetValue(key, out DateTime previous) &&
            (now - previous).TotalSeconds < cooldownSeconds) return false;
        delivered[key] = now;
        return true;
    }

    private static string BuildCooldownKey(DetectionEventEnvelope item)
    {
        string plate = item.Components.TryGetValue("plate", out JsonObject? plateComponent)
            ? plateComponent?["plateText"]?.GetValue<string>() ?? string.Empty
            : string.Empty;
        string face = item.Components.TryGetValue("face", out JsonObject? faceComponent)
            ? faceComponent?["recognition"]?["personId"]?.GetValue<string>() ?? faceComponent?["label"]?.GetValue<string>() ?? string.Empty
            : string.Empty;
        string camera = item.Source["cameraId"]?.GetValue<string>() ?? string.Empty;
        string palm = item.Components.TryGetValue("palm", out JsonObject? palmComponent)
            ? palmComponent?["recognition"]?["personId"]?.ToString() ?? palmComponent?["label"]?.ToString() ?? "" : "";
        return $"{item.ScenarioId}:{camera}:{plate}:{face}:{palm}:{item.EventType}";
    }
}
