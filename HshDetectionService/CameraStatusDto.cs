namespace HshDetectionService;

public sealed record CameraStatusDto(
    string Id,
    string Name,
    bool Enabled,
    bool Running,
    double Fps,
    double InferenceMs,
    long DroppedFrames,
    int Width,
    int Height,
    string SourceState,
    int ConfiguredRoiCount,
    int ConfiguredTaskCount,
    int ActivePipelineCount,
    string ProcessingState,
    bool CanLivePreview)
{
    public bool CanWhep => CanLivePreview && MediaMtxRuntime.IsPlatformSupported;
}
