using HshDetectionEngin;

namespace HshDetectionService;

internal static class AppSettingsApiExtensions
{
    public static CameraProcessingSettings? DetectionTask(this AppSettings settings, string cameraId, string roiId, string taskId)
        => settings.Cameras.FirstOrDefault(item => item.Id.Equals(cameraId, StringComparison.OrdinalIgnoreCase))?.Rois
            .FirstOrDefault(item => item.Id.Equals(roiId, StringComparison.OrdinalIgnoreCase))?.Processing
            .FirstOrDefault(item => item.Id.Equals(taskId, StringComparison.OrdinalIgnoreCase));
}
