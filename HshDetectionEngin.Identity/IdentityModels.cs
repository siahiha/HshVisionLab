namespace HshDetectionEngin.Identity;

public sealed class IdentityPersonRecord
{
    public string Id { get; init; } = string.Empty;
    public string Name { get; init; } = string.Empty;
    public bool IsUnknown { get; init; }
    public int PersonNumber { get; init; }
    public DateTime CreatedAtUtc { get; init; }
    public DateTime UpdatedAtUtc { get; init; }
}

public sealed class IdentityFaceSampleRecord
{
    public string Id { get; init; } = string.Empty;
    public string PersonId { get; init; } = string.Empty;
    public int PersonNumber { get; init; }
    public string PersonName { get; init; } = string.Empty;
    public int SampleNumber { get; init; }
    public string OriginalFileName { get; init; } = string.Empty;
    public string FileExtension { get; init; } = ".jpg";
    public DateTime CreatedAtUtc { get; init; }
    public float DetectionConfidence { get; init; }
    public byte[] FaceImage { get; init; } = [];
    public float[] Embedding { get; init; } = [];
}

public sealed class IdentityPalmSampleRecord
{
    public string Id { get; init; } = string.Empty;
    public string PersonId { get; init; } = string.Empty;
    public int PersonNumber { get; init; }
    public string PersonName { get; init; } = string.Empty;
    public int SampleNumber { get; init; }
    public string OriginalFileName { get; init; } = string.Empty;
    public DateTime CreatedAtUtc { get; init; }
    public float DetectionConfidence { get; init; }
    public byte[] PalmImage { get; init; } = [];
    public float[] Embedding { get; init; } = [];
}

public sealed class PersonPlateRecord
{
    public string Id { get; init; } = string.Empty;
    public string PersonId { get; init; } = string.Empty;
    public string PlateText { get; init; } = string.Empty;
    public string NormalizedText { get; init; } = string.Empty;
    public bool IsPrimary { get; init; }
    public string Notes { get; init; } = string.Empty;
    public DateTime CreatedAtUtc { get; init; }
    public DateTime UpdatedAtUtc { get; init; }
}

public sealed record IdentityMatch(
    string PersonId,
    string Name,
    float Similarity,
    int PersonNumber,
    bool IsUnknown = false,
    string? MatchedSampleId = null);
