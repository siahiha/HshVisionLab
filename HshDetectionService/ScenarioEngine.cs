using System.Text.Json.Nodes;

namespace HshDetectionService;

/// <summary>Correlates persisted observations only. No images or camera resources are retained.</summary>
public static class ScenarioEngine
{
    public static DetectionEventEnvelope? Complete(
        ClientSubscriptionProfile profile, DetectionEventEnvelope anchor,
        IReadOnlyList<DetectionEventEnvelope> observations, bool requireSameRoi)
    {
        profile.Normalize();
        string camera = Text(anchor.Source, "cameraId");
        if (profile.CameraIds.Count > 0 && !profile.CameraIds.Contains(camera, StringComparer.OrdinalIgnoreCase))
            return null;
        string roi = Text(anchor.Source, "roiId");
        int window = Math.Clamp(profile.WindowMs, 0, 10_000);
        var candidates = observations.Where(item => item.RecordKind == "Detection" &&
            Text(item.Source, "cameraId") == camera &&
            (profile.RoiIds.Count == 0 || profile.RoiIds.Contains(Text(item.Source, "roiId"), StringComparer.OrdinalIgnoreCase)) &&
            (!requireSameRoi || Text(item.Source, "roiId") == roi) &&
            DetectionRepeatPolicy.ObservedAt(item) <= DetectionRepeatPolicy.ObservedAt(anchor) &&
            (window == 0 ? DetectionRepeatPolicy.Frame(item) == DetectionRepeatPolicy.Frame(anchor) :
                (DetectionRepeatPolicy.ObservedAt(anchor) - DetectionRepeatPolicy.ObservedAt(item)).TotalMilliseconds <= window)).ToArray();
        if (!candidates.Any(item => item.Sequence == anchor.Sequence)) return null;

        var required = RequiredObservationKinds(profile);
        string[] kindOrder = ["plate", "face", "palm"];
        var selected = SelectObservations(profile, anchor, candidates, required, kindOrder);
        if (selected is null) return null;
        if (window > 0 && (selected.Values.Max(DetectionRepeatPolicy.ObservedAt) - selected.Values.Min(DetectionRepeatPolicy.ObservedAt)).TotalMilliseconds > window)
            return null;

        var result = CreateScenario(profile, anchor, selected);
        SetObservationMetadata(result, anchor, selected);
        SetScenarioMetadata(result, profile, selected, required, kindOrder);
        ClassifyScenario(result, selected);
        return result;
    }

    private static HashSet<string> RequiredObservationKinds(ClientSubscriptionProfile profile)
    {
        var required = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (profile.PlateRequired || profile.Mode == "Plate") required.Add("plate");
        if (profile.FaceRequired || profile.Mode == "KnownFace") required.Add("face");
        if (profile.PalmRequired || profile.Mode is "Palm" or "KnownPalm") required.Add("palm");
        return required;
    }

    private static Dictionary<string, DetectionEventEnvelope>? SelectObservations(
        ClientSubscriptionProfile profile,
        DetectionEventEnvelope anchor,
        DetectionEventEnvelope[] candidates,
        HashSet<string> required,
        string[] kindOrder)
    {
        var selected = new Dictionary<string, DetectionEventEnvelope>();
        foreach (string kind in kindOrder)
        {
            bool include = kind == "plate" ? profile.IncludePlate : kind == "face" ? profile.IncludeFace : profile.IncludePalm;
            if (!include && !required.Contains(kind)) continue;
            DetectionEventEnvelope[] eligible = LatestEligibleByIdentity(profile, candidates, kind);
            // Multiple possible people/plates are ambiguous. Never silently attach
            // another person's evidence to a required component.
            if (required.Count <= 1 && anchor.Components.ContainsKey(kind) && eligible.Any(item => item.Sequence == anchor.Sequence))
                selected[kind] = anchor;
            else if (eligible.Length == 1) selected[kind] = eligible[0];
            else if (required.Contains(kind)) return null;
        }
        if (required.Any(kind => !selected.ContainsKey(kind)) || selected.Count == 0) return null;
        // Optional observations alone must not re-announce an old completed pair.
        if (required.Count > 0 && !required.Any(kind => selected[kind].Sequence == anchor.Sequence))
            return null;
        if (required.Count == 0 && !selected.Values.Any(item => item.Sequence == anchor.Sequence))
            return null;
        return selected;
    }

    private static DetectionEventEnvelope[] LatestEligibleByIdentity(
        ClientSubscriptionProfile profile, DetectionEventEnvelope[] candidates, string kind)
    {
        return candidates.Where(item => item.Components.TryGetValue(kind, out JsonObject? component) &&
            (kind == "plate" || ((kind == "face" ? profile.IncludeUnknownFace : profile.IncludeUnknownPalm) &&
                !(kind == "face" && profile.Mode == "KnownFace") && !(kind == "palm" && profile.Mode == "KnownPalm")) ||
                component["recognitionStatus"]?.GetValue<string>() == "Matched"))
            .GroupBy(item => Identity(item.Components[kind]), StringComparer.OrdinalIgnoreCase)
            .Select(group => group.OrderByDescending(DetectionRepeatPolicy.ObservedAt).ThenByDescending(item => item.Sequence).First()).ToArray();
    }

    private static DetectionEventEnvelope CreateScenario(
        ClientSubscriptionProfile profile, DetectionEventEnvelope anchor, Dictionary<string, DetectionEventEnvelope> selected)
    {
        var result = new DetectionEventEnvelope
        {
            RecordKind = "Scenario",
            PayloadVersion = 2,
            ScenarioId = profile.Id,
            ScenarioName = profile.Name,
            EventId = Guid.NewGuid().ToString("N"),
            ReceivedAtUtc = DateTime.UtcNow,
            OccurredAtUtc = selected.Values.Max(DetectionRepeatPolicy.ObservedAt),
            Source = (JsonObject)anchor.Source.DeepClone(),
            DetectionIds = selected.ToDictionary(pair => pair.Key, pair => pair.Value.Sequence),
        };
        foreach ((string kind, DetectionEventEnvelope observation) in selected)
        {
            result.Components[kind] = (JsonObject)observation.Components[kind].DeepClone();
            if (profile.IncludeArtifacts) result.Artifacts.AddRange(observation.Artifacts);
        }
        return result;
    }

    private static void SetObservationMetadata(
        DetectionEventEnvelope result, DetectionEventEnvelope anchor, Dictionary<string, DetectionEventEnvelope> selected)
    {
        result.Source["sourceFrameSequence"] = DetectionRepeatPolicy.FrameNumber(anchor);
        result.Source["processingSessionId"] = (anchor.Source["lastSeenSessionId"] ?? anchor.Source["processingSessionId"])?.ToString();
        result.Source["sourceFrameSequences"] = new JsonArray(selected.Values.Select(DetectionRepeatPolicy.FrameNumber).Distinct().Select(frame => JsonValue.Create(frame)).ToArray());
        result.Source.Remove("lastSeenAtUtc");
        result.Source.Remove("lastSeenFrameSequence");
        result.Source.Remove("lastSeenSessionId");
        result.Source.Remove("sightingCount");
        result.Source["associationAgeMs"] = (int)(selected.Values.Max(DetectionRepeatPolicy.ObservedAt) - selected.Values.Min(DetectionRepeatPolicy.ObservedAt)).TotalMilliseconds;
        result.Source["observationFrames"] = new JsonObject(selected.Select(pair => new KeyValuePair<string, JsonNode?>(pair.Key, JsonValue.Create(DetectionRepeatPolicy.Frame(pair.Value)))));
        result.Source["observationTimes"] = new JsonObject(selected.Select(pair => new KeyValuePair<string, JsonNode?>(pair.Key, JsonValue.Create(DetectionRepeatPolicy.ObservedAt(pair.Value)))));
    }

    private static void SetScenarioMetadata(
        DetectionEventEnvelope result,
        ClientSubscriptionProfile profile,
        Dictionary<string, DetectionEventEnvelope> selected,
        HashSet<string> required,
        string[] kindOrder)
    {
        result.Source["requiredKinds"] = new JsonArray(required.OrderBy(kind => kind).Select(kind => JsonValue.Create(kind)).ToArray());
        // Keep the configured presentation axis with the completed record: the
        // callback that supplied the final required observation is not its axis.
        result.Source["primaryKind"] = profile.Mode switch
        {
            "Plate" => "plate",
            "KnownFace" => "face",
            "Palm" or "KnownPalm" => "palm",
            _ => kindOrder.FirstOrDefault(kind => selected.ContainsKey(kind) && required.Contains(kind))
                ?? kindOrder.First(selected.ContainsKey)
        };
        // Required companions gate completion, but an explicit axis owns the
        // repeat identity. A changed/retracked face must not re-announce the
        // same plate during a plate-axis cooldown. All-mode retains pair keys.
        string[] cooldownKinds = profile.Mode == "All"
            ? kindOrder.Where(kind => required.Count > 0 ? required.Contains(kind) : selected.ContainsKey(kind)).ToArray()
            : [result.Source["primaryKind"]!.ToString()];
        result.Source["cooldownKinds"] = new JsonArray(cooldownKinds.Select(kind => JsonValue.Create(kind)).ToArray());
        result.Source["roiIds"] = new JsonArray(selected.Values.Select(item => Text(item.Source, "roiId")).Distinct().Select(value => JsonValue.Create(value)).ToArray());
        result.Source["taskIds"] = new JsonArray(selected.Values.Select(item => Text(item.Source, "taskId")).Distinct().Select(value => JsonValue.Create(value)).ToArray());
        result.Source["includeArtifacts"] = profile.IncludeArtifacts;
        result.Source["associationType"] = "Scenario";
    }

    private static void ClassifyScenario(DetectionEventEnvelope result, Dictionary<string, DetectionEventEnvelope> selected)
    {
        result.Scenario = selected.ContainsKey("plate") && selected.ContainsKey("face") && selected.ContainsKey("palm") ? "PlateFacePalmAssociation" :
            selected.ContainsKey("plate") && selected.ContainsKey("face") ? "PlateFaceAssociation" :
            selected.ContainsKey("plate") && selected.ContainsKey("palm") ? "PlatePalmAssociation" :
            selected.ContainsKey("face") && selected.ContainsKey("palm") ? "FacePalmAssociation" :
            selected.ContainsKey("plate") ? "PlateOnly" : selected.ContainsKey("face") ? "FaceRecognition" : "PalmRecognition";
        result.EventType = result.Scenario switch
        {
            "PlateFacePalmAssociation" => "PlateFacePalmMatched",
            "PlateFaceAssociation" => "PlateFaceMatched",
            "PlatePalmAssociation" => "PlatePalmMatched",
            "FacePalmAssociation" => "FacePalmMatched",
            "PlateOnly" => "PlateDetected",
            "FaceRecognition" => Known(result, "face") ? "FaceRecognized" : "FaceUnknown",
            _ => Known(result, "palm") ? "PalmRecognized" : "PalmUnknown"
        };
    }

    public static string CompletionKey(DetectionEventEnvelope item) =>
        $"scenario:{item.ScenarioId}:" + string.Join(",", item.DetectionIds.OrderBy(pair => pair.Key).Select(pair => $"{pair.Key}={pair.Value}")) +
        ":" + item.Source["observationFrames"]?.ToJsonString();

    public static string CooldownKey(DetectionEventEnvelope item) => SemanticKey(item,
        item.Source["cooldownKinds"] is JsonArray kinds && kinds.Count > 0
            ? kinds.Select(kind => kind!.ToString()) : RequiredKinds(item));

    public static string TriggerKey(TriggerDefinition trigger, DetectionEventEnvelope item)
    {
        var kinds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (string kind in trigger.Kinds)
        {
            if (kind.Contains("Plate", StringComparison.OrdinalIgnoreCase)) kinds.Add("plate");
            if (kind.Contains("Face", StringComparison.OrdinalIgnoreCase)) kinds.Add("face");
            if (kind.Contains("Palm", StringComparison.OrdinalIgnoreCase)) kinds.Add("palm");
        }
        // Explicit filters participate even if the selected kind is more general.
        if (!string.IsNullOrWhiteSpace(trigger.PlateTextEquals)) kinds.Add("plate");
        // One trigger owns one repeat interval even when multiple profiles
        // complete from the same observations. Scenario history stays separate.
        return "trigger:" + SemanticKey(item, kinds.Count > 0 ? kinds : RequiredKinds(item), scopeScenario: false);
    }

    internal static string NormalizeTriggerKey(string key)
    {
        const string prefix = "trigger:scenario:";
        if (!key.StartsWith(prefix, StringComparison.Ordinal)) return key;
        try
        {
            if (JsonNode.Parse(key[prefix.Length..]) is not JsonArray parts || parts.Count != 3)
                return key;
            parts[0] = "";
            return prefix + parts.ToJsonString();
        }
        catch (System.Text.Json.JsonException) { return key; }
    }

    private static IEnumerable<string> RequiredKinds(DetectionEventEnvelope item) =>
        item.Source["requiredKinds"] is JsonArray kinds && kinds.Count > 0
            ? kinds.Select(kind => kind!.ToString()) : item.Components.Keys;

    private static string SemanticKey(DetectionEventEnvelope item, IEnumerable<string> kinds, bool scopeScenario = true)
    {
        var selected = kinds.ToHashSet(StringComparer.OrdinalIgnoreCase);
        return "scenario:" + System.Text.Json.JsonSerializer.Serialize(new object[]
        {
            scopeScenario ? item.ScenarioId ?? "" : "", Text(item.Source, "cameraId").ToUpperInvariant(),
            item.Components.Where(pair => selected.Contains(pair.Key)).OrderBy(pair => pair.Key)
                .Select(pair => new[] { pair.Key, Text(pair.Value, "roiId"), Identity(pair.Value) }
                    .Select(value => value.Trim().ToUpperInvariant()).ToArray()).ToArray()
        });
    }

    private static bool Known(DetectionEventEnvelope item, string kind) => Text(item.Components[kind], "recognitionStatus") == "Matched";

    private static string Text(JsonObject source, string name) => source[name]?.ToString() ?? "";

    private static string Identity(JsonObject component) => Text(component, "kind").Equals("Plate", StringComparison.OrdinalIgnoreCase) ? Text(component, "plateText") :
        component["recognition"]?["personId"]?.ToString() ?? component["repeatIdentity"]?.ToString() ??
        (component["trackId"] is not null ? $"track:{Text(component, "trackingSessionId")}:{Text(component, "processingTaskId")}:{Text(component, "trackId")}" :
            component["componentId"]?.ToString() ?? Text(component, "label"));
}
