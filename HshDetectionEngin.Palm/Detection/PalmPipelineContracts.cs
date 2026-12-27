namespace HshDetectionEngin.Palm;

public sealed class PalmPipelineOptions
{
    public string DetectorKind { get; init; } = "BlazePalm";
    public int DetectorInputSize { get; init; } = 192;
    public float DetectionConfidence { get; init; } = 0.55f;
    public float NmsIoU { get; init; } = 0.30f;
    public int MaxHands { get; init; } = 2;
    public int RecognitionInputSize { get; init; } = 128;
    public bool RecognitionEnabled { get; init; } = true;
    public float RecognitionThreshold { get; init; } = 0.55f;
    public float UnknownMatchThreshold { get; init; } = 0.35f;
    public float MatchIou { get; init; } = 0.25f;
    public int TrackMaxMisses { get; init; } = 10;
}

public sealed record PalmEnrollment(byte[] PalmImage, float[] Embedding, float DetectionConfidence);
