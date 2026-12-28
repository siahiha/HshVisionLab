using System.Text.Json;

namespace HshDetectionService;

public static partial class ServiceApi
{
    public static void MapEventHistory(WebApplication app)
    {
        app.MapGet("/api/v1/events", (
            long? afterSequence,
            int? limit,
            string? cameraId,
            string? scenario,
            string? recordKind,
            string? scenarioId,
            string? triggerId,
            string? taskId,
            DateTime? fromUtc,
            DateTime? toUtc,
            string? clientMode,
            bool? faceRequired,
            bool? plateRequired,
            bool? palmRequired,
            bool? includeFace,
            bool? includePlate,
            bool? includePalm,
            bool? includeUnknownFace,
            bool? includeUnknownPalm,
            int? windowMs,
            int? clientCooldownSeconds,
            string? clientCameraIds,
            string? clientRoiIds,
            string? clientProfiles,
            EventStore events,
            ServiceSettingsStore settings) =>
        {
            var historyFilter = new EventHistoryFilter(scenarioId, triggerId, taskId);
            int requestedLimit = Math.Clamp(limit ?? 200, 1, 2000);
            ClientSubscription? subscription = ReadClientProfiles(clientProfiles);
            if (subscription is null && !string.IsNullOrWhiteSpace(clientMode))
            {
                subscription = new ClientSubscription
                {
                    Mode = clientMode,
                    FaceRequired = faceRequired ?? false,
                    PlateRequired = plateRequired ?? false,
                    PalmRequired = palmRequired ?? false,
                    IncludeFace = includeFace ?? true,
                    IncludePlate = includePlate ?? true,
                    IncludePalm = includePalm ?? true,
                    IncludeUnknownFace = includeUnknownFace ?? true,
                    IncludeUnknownPalm = includeUnknownPalm ?? true,
                    WindowMs = windowMs ?? 1500,
                    CooldownSeconds = clientCooldownSeconds ?? 0,
                    CameraIds = SplitList(clientCameraIds),
                    RoiIds = SplitList(clientRoiIds)
                };
            }

            bool subscriptionHasFilter = HasSubscriptionFilter(subscription);
            bool hasFilter = !string.IsNullOrWhiteSpace(cameraId) ||
                !string.IsNullOrWhiteSpace(scenario) ||
                fromUtc is not null ||
                toUtc is not null ||
                subscriptionHasFilter;
            long? notificationWatermark = subscription is null ? null : events.CurrentSequence(readyForNotifications: true);
            long? beforeReady = notificationWatermark is long watermark && watermark < long.MaxValue ? watermark + 1 : null;
            if (!hasFilter)
                return Results.Ok((afterSequence is null
                    ? events.ReadLatestBefore(beforeReady, requestedLimit, recordKind, historyFilter)
                    : events.ReadAfter(afterSequence.Value, requestedLimit, notificationWatermark, recordKind: recordKind, filter: historyFilter)).ToArray());

            DateTime from = fromUtc?.ToUniversalTime() ?? DateTime.MinValue;
            DateTime to = toUtc?.ToUniversalTime() ?? DateTime.MaxValue;
            var matches = new HistoryMatches(cameraId, scenario, from, to, subscription, settings, requestedLimit);
            const int pageSize = 2000;
            if (afterSequence is null)
            {
                long? beforeSequence = beforeReady;
                while (matches.NeedsMore)
                {
                    IReadOnlyList<DetectionEventEnvelope> page = events.ReadLatestBefore(beforeSequence, pageSize, recordKind, historyFilter);
                    if (page.Count == 0) break;
                    beforeSequence = page[^1].Sequence;
                    matches.AppendPage(page);
                    if (page.Count < pageSize) break;
                }
                return Results.Ok(matches.ToArray());
            }

            long cursor = afterSequence.Value;
            while (matches.NeedsMore)
            {
                IReadOnlyList<DetectionEventEnvelope> page = events.ReadAfter(cursor, pageSize, notificationWatermark, recordKind: recordKind, filter: historyFilter);
                if (page.Count == 0) break;
                cursor = page[^1].Sequence;
                matches.AppendPage(page);
                if (page.Count < pageSize) break;
            }
            return Results.Ok(matches.ToArray());
        });
    }

    private static ClientSubscription? ReadClientProfiles(string? clientProfiles)
    {
        ClientSubscription? subscription = null;
        if (!string.IsNullOrWhiteSpace(clientProfiles))
        {
            try
            {
                List<ClientSubscriptionProfile>? profiles = JsonSerializer.Deserialize<List<ClientSubscriptionProfile>>(clientProfiles, ServiceJson.Options);
                if (profiles is { Count: > 0 })
                    subscription = new ClientSubscription { Profiles = profiles }.Normalize();
            }
            catch (JsonException) { /* fall back to the legacy single subscription shape */ }
        }
        return subscription;
    }

    private static bool HasSubscriptionFilter(ClientSubscription? subscription) =>
        subscription is not null &&
        (subscription.Profiles.Count > 0 ||
         !subscription.Mode.Equals("All", StringComparison.OrdinalIgnoreCase) ||
         subscription.FaceRequired ||
         subscription.PlateRequired ||
         subscription.PalmRequired ||
         !subscription.IncludeFace ||
         !subscription.IncludePlate ||
         !subscription.IncludePalm ||
         !subscription.IncludeUnknownFace ||
         !subscription.IncludeUnknownPalm ||
         subscription.WindowMs != 1500 ||
         subscription.CooldownSeconds != 0 ||
         subscription.CameraIds.Count > 0 ||
         subscription.RoiIds.Count > 0);

    private readonly struct HistoryMatches(
        string? cameraId,
        string? scenario,
        DateTime from,
        DateTime to,
        ClientSubscription? subscription,
        ServiceSettingsStore settings,
        int requestedLimit)
    {
        private readonly List<DetectionEventEnvelope> _matched = new(requestedLimit);
        private readonly Dictionary<string, DateTime> _clientHistory = new(StringComparer.OrdinalIgnoreCase);

        public bool NeedsMore => _matched.Count < requestedLimit;

        public void AppendPage(IReadOnlyList<DetectionEventEnvelope> page)
        {
            foreach (DetectionEventEnvelope item in page)
            {
                if (!string.IsNullOrWhiteSpace(cameraId) && !string.Equals(item.Source["cameraId"]?.GetValue<string>(), cameraId, StringComparison.OrdinalIgnoreCase))
                    continue;
                if (!string.IsNullOrWhiteSpace(scenario) && !string.Equals(item.Scenario, scenario, StringComparison.OrdinalIgnoreCase))
                    continue;
                if (item.OccurredAtUtc < from || item.OccurredAtUtc > to) continue;
                if (subscription is not null && (!DetectionHub.Matches(item, subscription) || !DetectionHub.PassesHistoryCooldown(_clientHistory, item, subscription)))
                    continue;
                _matched.Add(subscription is null ? item : ClientEventDelivery.Project(item, subscription, settings.Service.Triggers));
                if (_matched.Count >= requestedLimit) break;
            }
        }

        public DetectionEventEnvelope[] ToArray() => _matched.ToArray();
    }

    public static void MapEventDeletion(WebApplication app)
    {
        app.MapPost("/api/v1/event-deletions", (EventDeletionRequest request, EventDeletionService deletions) =>
        {
            try
            {
                var status = deletions.Start(request);
                return Results.Accepted($"/api/v1/event-deletions/{status.Id}", status);
            }
            catch (ArgumentException error) { return Results.BadRequest(new { error = error.Message }); }
            catch (InvalidOperationException error) { return Results.Conflict(new { error = error.Message }); }
        });
        app.MapGet("/api/v1/event-deletions/{id}", (string id, EventDeletionService deletions) =>
            deletions.Get(id) is { } status ? Results.Ok(status) : Results.NotFound());
        app.MapPost("/api/v1/event-deletions/{id}/cancel", (string id, EventDeletionService deletions) =>
            deletions.Cancel(id) is { } status ? Results.Ok(status) : Results.NotFound());

        app.MapDelete("/api/v1/events", async (
            string? fromUtc,
            string? toUtc,
            string? recordKind,
            string? scenario,
            string? scenarioId,
            string? triggerId,
            string? taskId,
            EventDeletionService deletions,
            CancellationToken cancellationToken) =>
        {
            if (!TryParseUtc(fromUtc, out DateTime? from) || !TryParseUtc(toUtc, out DateTime? to))
                return Results.BadRequest(new { error = "fromUtc and toUtc must be valid ISO-8601 timestamps." });
            if (from is not null && to is not null && from > to)
                return Results.BadRequest(new { error = "fromUtc must be earlier than or equal to toUtc." });
            if (!string.IsNullOrWhiteSpace(recordKind) && !new[] { "Detection", "Scenario", "Legacy" }.Contains(recordKind, StringComparer.OrdinalIgnoreCase))
                return Results.BadRequest(new { error = "recordKind must be Detection, Scenario or Legacy." });

            try
            {
                var started = deletions.Start(new(from, to, recordKind, scenario, scenarioId, triggerId, taskId));
                var result = await deletions.Wait(started.Id, cancellationToken);
                return result.State == "Failed" ? Results.Problem(result.Error) : Results.Ok(new { deletedCount = result.DeletedCount });
            }
            catch (InvalidOperationException error) { return Results.Conflict(new { error = error.Message }); }
        });
        app.MapDelete("/api/v1/events/{eventId}", (string eventId, EventStore events, ArtifactStore artifacts) =>
        {
            // Resolve numeric history links in the same way as GET, then delete
            // by the canonical ID. Only dependencies of this record cascade.
            DetectionEventEnvelope? item = events.Get(eventId);
            if (item is null) return Results.NotFound();
            var deleted = events.DeleteEventWithArtifacts(item.EventId);
            foreach (var record in deleted) artifacts.DeleteArtifacts(record);
            return Results.Ok(new { deletedCount = deleted.Count });
        });
    }

    private static void MapEventDetails(WebApplication app)
    {
        app.MapGet("/api/v1/events/{eventId}", (string eventId, DetectionRuntimeHost host) =>
        {
            DetectionEventEnvelope? item = host.Events.Get(eventId);
            return item is null ? Results.NotFound() : Results.Ok(item);
        });

        app.MapGet("/api/v1/events/{eventId}/artifacts", (string eventId, DetectionRuntimeHost host) =>
        {
            DetectionEventEnvelope? item = host.Events.Get(eventId);
            return item is null ? Results.NotFound() : Results.Ok(item.Artifacts);
        });

        app.MapGet("/api/v1/events/{eventId}/artifacts/{artifactId}", (string eventId, string artifactId, DetectionRuntimeHost host) =>
        {
            DetectionEventEnvelope? item = host.Events.Get(eventId);
            EventArtifactDescriptor? artifact = item?.Artifacts.FirstOrDefault(value => value.ArtifactId.Equals(artifactId, StringComparison.OrdinalIgnoreCase));
            if (artifact is null) return Results.NotFound();
            string path = host.Artifacts.Resolve(artifact);
            return File.Exists(path) ? Results.File(path, artifact.ContentType) : Results.NotFound();
        });
    }

    private static List<string> SplitList(string? value) => string.IsNullOrWhiteSpace(value)
        ? []
        : value.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();

    private static bool TryParseUtc(string? value, out DateTime? result)
    {
        result = null;
        if (string.IsNullOrWhiteSpace(value)) return true;
        if (!DateTimeOffset.TryParse(value, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.AssumeUniversal | System.Globalization.DateTimeStyles.AdjustToUniversal, out DateTimeOffset parsed))
            return false;
        result = parsed.UtcDateTime;
        return true;
    }
}
