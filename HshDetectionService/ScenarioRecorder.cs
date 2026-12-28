using System.Diagnostics;
using System.Diagnostics.Metrics;
using System.Text.Json.Nodes;

namespace HshDetectionService;

internal sealed class ScenarioRecorder(IScenarioHistory history, Histogram<double> recordDuration)
{
    public IReadOnlyList<DetectionEventEnvelope> ReadRecent(
        ServiceSettingsDocument service,
        string cameraId,
        DateTime timestamp)
    {
        int window = service.HistorySubscription.Profiles.Count == 0 ? 0 :
            service.HistorySubscription.Profiles.Max(profile => Math.Clamp(profile.WindowMs, 0, 10_000));
        return service.HistorySubscription.Profiles.Count == 0 ? [] :
            history.ReadObservations(cameraId, timestamp.AddMilliseconds(-window));
    }

    public DetectionEventEnvelope? TryRecord(
        ClientSubscriptionProfile profile,
        DetectionEventEnvelope anchor,
        IReadOnlyList<DetectionEventEnvelope> recent,
        ServiceSettingsDocument service,
        List<DetectionEventEnvelope> pendingArtifacts)
    {
        DetectionEventEnvelope? scenario = ScenarioEngine.Complete(profile, anchor, recent, service.Association.RequireSameRoi);
        if (scenario is null || history.HasCompletion(scenario)) return null;
        string historyKey = ScenarioEngine.CooldownKey(scenario);
        var previousScenario = profile.CooldownSeconds > 0 ?
            history.FindRecentHistoryRecord(historyKey, scenario.OccurredAtUtc.AddSeconds(-profile.CooldownSeconds)) : null;
        if (previousScenario is not null)
        {
            history.TouchSighting(previousScenario, scenario.OccurredAtUtc, DetectionRepeatPolicy.FrameNumber(anchor), scenario.Source["processingSessionId"]?.ToString());
            return null;
        }

        ApplyTriggers(scenario, service.Triggers);
        long recordStart = Stopwatch.GetTimestamp();
        DetectionEventEnvelope stored = history.Append(scenario, historyKey, service.Invocations, awaitArtifacts: true);
        // Track the committed row before any later operation can fail.
        pendingArtifacts.Add(stored);
        history.TouchSighting(stored, scenario.OccurredAtUtc, DetectionRepeatPolicy.FrameNumber(anchor), scenario.Source["processingSessionId"]?.ToString());
        recordDuration.Record(Stopwatch.GetElapsedTime(recordStart).TotalMilliseconds);
        return stored;
    }

    private void ApplyTriggers(DetectionEventEnvelope scenario, List<TriggerDefinition> triggers)
    {
        scenario.Source["notificationSuppressed"] = false;
        var matchingKeys = new JsonObject();
        var suppressedKeys = new JsonObject();
        foreach (TriggerDefinition trigger in triggers)
        {
            if (!TriggerTestEvaluator.Evaluate(trigger, scenario).Matched) continue;
            string key = ScenarioEngine.TriggerKey(trigger, scenario);
            if (trigger.CooldownSeconds > 0 && history.HasRecentTriggerEvent(trigger.Id, key, scenario.OccurredAtUtc.AddSeconds(-trigger.CooldownSeconds)))
                suppressedKeys[trigger.Id] = key;
            else matchingKeys[trigger.Id] = key;
        }
        scenario.Trigger = new JsonObject
        {
            ["matched"] = matchingKeys.Count > 0,
            ["cooldownApplied"] = suppressedKeys.Count > 0,
            ["matchingTriggerIds"] = new JsonArray(matchingKeys.Select(pair => JsonValue.Create(pair.Key)).ToArray()),
            ["suppressedTriggerIds"] = new JsonArray(suppressedKeys.Select(pair => JsonValue.Create(pair.Key)).ToArray()),
            ["matchingTriggerKeys"] = matchingKeys,
            ["suppressedTriggerKeys"] = suppressedKeys
        };
    }
}
