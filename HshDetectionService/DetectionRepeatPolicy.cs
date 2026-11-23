using System.Text.Json;
using System.Text.Json.Nodes;

namespace HshDetectionService;

/// <summary>Repeat identity is scoped to a processing item, never just the label "Face"/"Unknown".</summary>
public static class DetectionRepeatPolicy
{
    public static string? Key(DetectionEventEnvelope observation)
    {
        if (observation.RecordKind != "Detection" || observation.Components.Count != 1) return null;
        var (kind, component) = observation.Components.Single();
        string identity = kind == "plate" ? Text(component, "plateText") :
            component["recognition"]?["personId"]?.ToString() ?? Text(component, "repeatIdentity");
        if (string.IsNullOrWhiteSpace(identity) && component["trackId"] is not null)
            identity = $"track:{Text(observation.Source, "processingSessionId")}:{Text(component, "trackId")}";
        if (string.IsNullOrWhiteSpace(identity)) return null;
        return "processing:" + JsonSerializer.Serialize(new[]
        {
            Text(observation.Source, "cameraId"), Text(observation.Source, "roiId"),
            Text(observation.Source, "taskId"), kind, identity
        }.Select(value => value.Trim().ToUpperInvariant()));
    }

    public static DateTime ObservedAt(DetectionEventEnvelope observation) =>
        DateTime.TryParse(Text(observation.Source, "lastSeenAtUtc"), null,
            System.Globalization.DateTimeStyles.RoundtripKind, out var timestamp) ? timestamp : observation.OccurredAtUtc;

    public static long FrameNumber(DetectionEventEnvelope observation) =>
        long.TryParse((observation.Source["lastSeenFrameSequence"] ?? observation.Source["sourceFrameSequence"])?.ToString(), out long frame) ? frame : 0;

    public static string Frame(DetectionEventEnvelope observation)
    {
        string session = (observation.Source["lastSeenSessionId"] ?? observation.Source["processingSessionId"])?.ToString() ?? "";
        long frame = FrameNumber(observation);
        return session + ":" + (frame > 0 ? frame.ToString(System.Globalization.CultureInfo.InvariantCulture) : ObservedAt(observation).ToString("O"));
    }

    private static string Text(JsonObject source, string key) => source[key]?.ToString() ?? "";
}
