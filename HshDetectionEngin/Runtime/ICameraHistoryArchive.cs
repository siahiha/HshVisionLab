namespace HshDetectionEngin;

internal interface ICameraHistoryArchive
{
    // The runtime retains ownership of the supplied crops.
    bool TryAppendPlate(string cameraId, CameraRuntime.HistoryItem item);
    bool TryAppendAnalysis(string cameraId, CameraRuntime.AnalysisHistoryItem item);

    // Loaded crops belong to the caller.
    IReadOnlyList<CameraRuntime.HistoryItem> LoadPlate(string cameraId);
    IReadOnlyList<CameraRuntime.AnalysisHistoryItem> LoadAnalysis(string cameraId, AnalysisKind? kind = null);
    void Remove(string cameraId, DateTime? fromUtc, DateTime? toUtc);
}
