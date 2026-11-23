using System.Text.Json;

namespace HshDetectionService;

public static class ClientEventDelivery
{
    public static bool IsNotification(DetectionEventEnvelope item) =>
        item.RecordKind == "Scenario" && item.Source["notificationSuppressed"]?.GetValue<bool>() != true;

    public static DetectionEventEnvelope Project(DetectionEventEnvelope item, ClientSubscription subscription,
        IReadOnlyList<TriggerDefinition> triggers)
    {
        var result = JsonSerializer.Deserialize<DetectionEventEnvelope>(JsonSerializer.Serialize(item, ServiceJson.Options), ServiceJson.Options)!;
        var matchedProfiles = subscription.Profiles.Where(profile => DetectionHub.MatchesSingle(item, profile)).ToArray();
        bool knownFace = item.Components.TryGetValue("face", out var faceComponent) && faceComponent["recognitionStatus"]?.ToString() == "Matched";
        bool knownPalm = item.Components.TryGetValue("palm", out var palmComponent) && palmComponent["recognitionStatus"]?.ToString() == "Matched";
        bool face = matchedProfiles.Length == 0 ? subscription.IncludeFace && (subscription.IncludeUnknownFace || knownFace) : matchedProfiles.Any(profile => profile.IncludeFace && (profile.IncludeUnknownFace || knownFace));
        bool plate = matchedProfiles.Length == 0 ? subscription.IncludePlate : matchedProfiles.Any(profile => profile.IncludePlate);
        bool palm = matchedProfiles.Length == 0 ? subscription.IncludePalm && (subscription.IncludeUnknownPalm || knownPalm) : matchedProfiles.Any(profile => profile.IncludePalm && (profile.IncludeUnknownPalm || knownPalm));
        bool artifacts = matchedProfiles.Length == 0 ? subscription.IncludeArtifacts : matchedProfiles.Any(profile => profile.IncludeArtifacts);
        if (subscription.TriggerIds.Count > 0)
        {
            var selected = triggers.Where(trigger => subscription.TriggerIds.Contains(trigger.Id, StringComparer.OrdinalIgnoreCase) &&
                MatchesTrigger(item, trigger.Id)).ToArray();
            face &= selected.Any(trigger => trigger.IncludeFace);
            plate &= selected.Any(trigger => trigger.IncludePlate);
            palm &= selected.Any(trigger => trigger.IncludePalm);
            artifacts &= selected.Any(trigger => trigger.IncludeArtifacts);
        }
        foreach (string kind in result.Components.Keys.ToArray())
        {
            if (kind == "face" && face || kind == "plate" && plate || kind == "palm" && palm) continue;
            result.Components.Remove(kind);
            result.DetectionIds.Remove(kind);
        }
        result.Artifacts.RemoveAll(artifact => !artifacts || artifact.DetectionId is not long id || !result.DetectionIds.ContainsValue(id));
        return result;
    }

    public static bool MatchesTrigger(DetectionEventEnvelope item, string id) =>
        item.Trigger["matchingTriggerIds"] is System.Text.Json.Nodes.JsonArray ids &&
        ids.Any(value => string.Equals(value?.ToString(), id, StringComparison.OrdinalIgnoreCase));
}
