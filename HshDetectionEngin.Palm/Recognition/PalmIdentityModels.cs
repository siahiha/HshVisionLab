namespace HshDetectionEngin.Palm;

public sealed class PalmSample
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string PersonId { get; set; } = string.Empty;
    public int PersonNumber { get; set; }
    public string PersonName { get; set; } = string.Empty;
    public int SampleNumber { get; set; }
    public string OriginalFileName { get; set; } = string.Empty;
    public DateTime CreatedAtUtc { get; set; } = DateTime.UtcNow;
    public float DetectionConfidence { get; set; }
    public byte[] PalmImage { get; set; } = [];
    public float[] Embedding { get; set; } = [];
}

public sealed class PalmIdentity
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Name { get; set; } = string.Empty;
    public bool IsUnknown { get; set; }
    public int PersonNumber { get; set; }
    public DateTime CreatedAtUtc { get; set; } = DateTime.UtcNow;
    public DateTime UpdatedAtUtc { get; set; } = DateTime.UtcNow;
    public List<PalmSample> Samples { get; set; } = [];
}

public sealed record PalmMatch(string Id, string Name, float Similarity, int PersonNumber,
    string? MatchedSampleId, bool IsUnknown = false);

public sealed record PalmSimilarityPair(PalmSample Left, PalmSample Right, float Similarity);
