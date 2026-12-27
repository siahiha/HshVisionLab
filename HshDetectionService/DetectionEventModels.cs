using System.Text.Json.Nodes;

namespace HshDetectionService;

public sealed class DetectionEventEnvelope
{
    // Legacy records remain readable, but are never treated as new completions.
    public string RecordKind { get; set; } = "Legacy";
    public string? ScenarioId { get; set; }
    public string? ScenarioName { get; set; }
    public Dictionary<string, long> DetectionIds { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public string EventId { get; set; } = Guid.NewGuid().ToString("N");
    public long Sequence { get; set; }
    public int PayloadVersion { get; set; } = 1;
    public string EventType { get; set; } = string.Empty;
    public string Scenario { get; set; } = string.Empty;
    public DateTime OccurredAtUtc { get; set; } = DateTime.UtcNow;
    public DateTime ReceivedAtUtc { get; set; } = DateTime.UtcNow;
    public JsonObject Source { get; set; } = [];
    public JsonObject Trigger { get; set; } = [];
    public Dictionary<string, JsonObject> Components { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public List<EventArtifactDescriptor> Artifacts { get; set; } = [];
}

public sealed class EventArtifactDescriptor
{
    public long? DetectionId { get; set; }
    public string ArtifactId { get; set; } = Guid.NewGuid().ToString("N");
    public string Type { get; set; } = string.Empty;
    public string ContentType { get; set; } = "image/jpeg";
    public int Width { get; set; }
    public int Height { get; set; }
    public long SourceFrameSequence { get; set; }
    public string Sha256 { get; set; } = string.Empty;
    public long SizeBytes { get; set; }
    public DateTime RetentionUntilUtc { get; set; }
    public string RelativePath { get; set; } = string.Empty;
    public string DownloadUrl { get; set; } = string.Empty;
}
