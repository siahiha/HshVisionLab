namespace HshDetectionEngin.Face;

public sealed class FaceSample
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string PersonId { get; set; } = string.Empty;
    public int PersonNumber { get; set; }
    public string PersonName { get; set; } = string.Empty;
    public int SampleNumber { get; set; }
    public string OriginalFileName { get; set; } = string.Empty;
    public string FileExtension { get; set; } = ".jpg";
    public DateTime CreatedAtUtc { get; set; } = DateTime.UtcNow;
    public float DetectionConfidence { get; set; }
    public byte[] FaceImage { get; set; } = [];
    public float[] Embedding { get; set; } = [];
}

public sealed class FaceIdentity
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Name { get; set; } = string.Empty;
    public bool IsUnknown { get; set; }
    public int PersonNumber { get; set; }
    public DateTime CreatedAtUtc { get; set; } = DateTime.UtcNow;
    public DateTime UpdatedAtUtc { get; set; } = DateTime.UtcNow;
    public List<FaceSample> Samples { get; set; } = [];
    public List<float> Embedding
    {
        get => Samples.FirstOrDefault()?.Embedding.ToList() ?? [];
        set
        {
            if (value is { Count: > 0 } && Samples.Count == 0)
                Samples.Add(new FaceSample
                {
                    PersonId = Id,
                    PersonName = Name,
                    Embedding = value.ToArray()
                });
        }
    }
}

public sealed record FaceMatch(
    string Id,
    string Name,
    float Similarity,
    int PersonNumber = 0,
    bool IsUnknown = false,
    string? MatchedSampleId = null);

public sealed record FaceSimilarityPair(FaceSample Left, FaceSample Right, float Similarity);
