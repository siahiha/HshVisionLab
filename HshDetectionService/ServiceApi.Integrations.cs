namespace HshDetectionService;

public static partial class ServiceApi
{
    private static void MapInvocations(WebApplication app)
    {
        // Generic outbound invocation management. The UI calls these endpoints
        // instead of editing the whole service-settings document, which keeps
        // concurrent camera/trigger edits isolated from integration edits.
        app.MapGet("/api/v1/invocations", (ServiceSettingsStore store) => Results.Ok(new
        {
            revision = store.Service.Revision,
            items = store.Service.Invocations
        }));
        app.MapPost("/api/v1/invocations", (InvocationDefinition definition, ServiceSettingsStore store) =>
        {
            definition.Id = string.IsNullOrWhiteSpace(definition.Id) ? Guid.NewGuid().ToString("N") : definition.Id;
            ServiceSettingsDocument settings = store.Service;
            if (settings.Invocations.Any(item => item.Id.Equals(definition.Id, StringComparison.OrdinalIgnoreCase)))
                return Results.Conflict(new { code = "duplicate_invocation_id" });
            settings.Invocations.Add(definition);
            store.SaveService(settings, store.Service.Revision);
            return Results.Ok(definition);
        });
        app.MapPatch("/api/v1/invocations/{invocationId}", (string invocationId, InvocationDefinition update, ServiceSettingsStore store) =>
        {
            ServiceSettingsDocument settings = store.Service;
            InvocationDefinition? current = settings.Invocations.FirstOrDefault(item => item.Id.Equals(invocationId, StringComparison.OrdinalIgnoreCase));
            if (current is null) return Results.NotFound();
            update.Id = invocationId;
            settings.Invocations.Remove(current);
            settings.Invocations.Add(update);
            store.SaveService(settings, store.Service.Revision);
            return Results.Ok(update);
        });
        app.MapDelete("/api/v1/invocations/{invocationId}", (string invocationId, ServiceSettingsStore store) =>
        {
            ServiceSettingsDocument settings = store.Service;
            if (settings.Invocations.RemoveAll(item => item.Id.Equals(invocationId, StringComparison.OrdinalIgnoreCase)) == 0)
                return Results.NotFound();
            store.SaveService(settings, store.Service.Revision);
            return Results.NoContent();
        });
        app.MapGet("/api/v1/invocations/logs", (int? limit, string? invocationId, string? status, EventStore events) => Results.Ok(events.ReadInvocationLogs(limit ?? 200, invocationId, status)));
        app.MapPost("/api/v1/invocations/{invocationId}/test", async (string invocationId, EventStore events, InvocationDeliveryService delivery, CancellationToken cancellationToken) =>
        {
            DetectionEventEnvelope? latest = events.ReadLatestScenario();
            if (latest is null)
                return Results.NotFound(new { code = "no_detection_events", message = "No detection event is available for testing." });
            InvocationTestResult? result = await delivery.TestLatestAsync(invocationId, latest, cancellationToken);
            return result is null ? Results.NotFound() : Results.Ok(new { latestEventId = latest.EventId, latestSequence = latest.Sequence, result });
        });
        app.MapPost("/api/v1/invocations/jobs/{jobId}/retry", (long jobId, EventStore events) =>
        {
            InvocationJobRecord? job = events.GetInvocationJob(jobId);
            if (job is null) return Results.NotFound();
            events.MarkInvocationJob(jobId, "Pending", job.AttemptCount, DateTime.UtcNow, null);
            return Results.Ok(new { accepted = true });
        });
    }

    private static void MapTriggers(WebApplication app)
    {
        app.MapGet("/api/v1/triggers", (ServiceSettingsStore store) => Results.Ok(new { revision = store.Service.Revision, items = store.Service.Triggers }));
        app.MapGet("/api/v1/triggers/{triggerId}", (string triggerId, ServiceSettingsStore store) =>
        {
            TriggerDefinition? trigger = store.Service.Triggers.FirstOrDefault(item => item.Id.Equals(triggerId, StringComparison.OrdinalIgnoreCase));
            return trigger is null ? Results.NotFound() : Results.Ok(trigger);
        });
        app.MapPost("/api/v1/triggers", (TriggerDefinition trigger, ServiceSettingsStore store) =>
        {
            ServiceSettingsDocument settings = store.Service;
            settings.Triggers.Add(trigger);
            store.SaveService(settings, settings.Revision);
            return Results.Created($"/api/v1/triggers/{trigger.Id}", trigger);
        });
        app.MapPatch("/api/v1/triggers/{triggerId}", (string triggerId, TriggerDefinition update, ServiceSettingsStore store) =>
        {
            ServiceSettingsDocument settings = store.Service;
            TriggerDefinition? current = settings.Triggers.FirstOrDefault(item => item.Id.Equals(triggerId, StringComparison.OrdinalIgnoreCase));
            if (current is null) return Results.NotFound();
            update.Id = triggerId;
            settings.Triggers.Remove(current);
            settings.Triggers.Add(update);
            store.SaveService(settings, settings.Revision);
            return Results.Ok(update);
        });
        app.MapDelete("/api/v1/triggers/{triggerId}", (string triggerId, ServiceSettingsStore store) =>
        {
            ServiceSettingsDocument settings = store.Service;
            if (settings.Triggers.RemoveAll(item => item.Id.Equals(triggerId, StringComparison.OrdinalIgnoreCase)) == 0)
                return Results.NotFound();
            store.SaveService(settings, settings.Revision);
            return Results.NoContent();
        });
        app.MapPost("/api/v1/triggers/{triggerId}/test", (string triggerId, TriggerDefinition candidate, EventStore events, ServiceSettingsStore store) =>
        {
            TriggerDefinition? persisted = store.Service.Triggers.FirstOrDefault(item => item.Id.Equals(triggerId, StringComparison.OrdinalIgnoreCase));
            if (persisted is null) return Results.NotFound(new { code = "trigger_not_found" });

            // The UI sends the current draft so the operator can test unsaved edits.
            // The endpoint is deliberately dry-run: it does not write history,
            // publish an event, or execute any trigger/invocation action.
            candidate.Id = triggerId;
            DetectionEventEnvelope? latest = events.ReadLatestScenario();
            if (latest is null)
                return Results.NotFound(new { code = "no_detection_events", message = "No detection event is available for testing." });

            TriggerTestEvaluationResult result = TriggerTestEvaluator.Evaluate(candidate, latest);
            return Results.Ok(new
            {
                triggerId,
                triggerName = candidate.Name,
                dryRun = true,
                result
            });
        });
    }
}
