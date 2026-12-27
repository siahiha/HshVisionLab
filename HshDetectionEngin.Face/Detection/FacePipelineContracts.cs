namespace HshDetectionEngin.Face;

public sealed class FacePipelineOptions
{
    public int InputWidth { get; init; } = 320;
    public int InputHeight { get; init; } = 320;
    public float ConfidenceThreshold { get; set; } = 0.8f;
    public float MatchIouThreshold { get; set; } = 0.25f;
    public int MaxMisses { get; set; } = 10;
    public FacePreprocessingMode Preprocessing { get; set; } = FacePreprocessingMode.None;
    public int MaxFps { get; set; } = 8;
    /// <summary>ONNX Runtime CPU intra-op thread count for YuNet and SFace sessions.</summary>
    public int Threads { get; set; } = 1;
    public float NmsThreshold { get; set; } = 0.3f;
    public int TopK { get; set; } = 5000;
    public float UnknownMatchThreshold { get; set; } = 0.35f;
    public bool TrackOnly { get; set; }
}

public sealed record FaceEnrollment(byte[] FaceImage, float[] Embedding, float DetectionConfidence);
