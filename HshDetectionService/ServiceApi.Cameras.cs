using HshDetectionEngin;

namespace HshDetectionService;

public static partial class ServiceApi
{
    private static void MapCameras(WebApplication app)
    {
        app.MapGet("/api/v1/cameras", (DetectionRuntimeHost host) => Results.Ok(host.GetCameraStatuses()));
        app.MapPost("/api/v1/cameras", (CameraSettings settings, ServiceSettingsStore store, DetectionRuntimeHost host) =>
        {
            settings.Id = string.IsNullOrWhiteSpace(settings.Id) ? Guid.NewGuid().ToString("N") : settings.Id;
            AppSettings all = store.Detection;
            all.Cameras.RemoveAll(camera => camera.Id.Equals(settings.Id, StringComparison.OrdinalIgnoreCase));
            all.Cameras.Add(settings);
            store.SaveDetection(all, store.Service.Revision);
            host.ApplyDetectionSettings(all, store.Service.Runtime.AutoStartCameras);
            return Results.Created($"/api/v1/cameras/{settings.Id}", settings);
        });

        app.MapGet("/api/v1/cameras/{cameraId}", (string cameraId, ServiceSettingsStore store) =>
        {
            CameraSettings? camera = store.Detection.Cameras.FirstOrDefault(item => item.Id.Equals(cameraId, StringComparison.OrdinalIgnoreCase));
            return camera is null ? Results.NotFound() : Results.Ok(camera);
        });

        app.MapPut("/api/v1/cameras/{cameraId}", (string cameraId, CameraSettings settings, ServiceSettingsStore store, DetectionRuntimeHost host) =>
        {
            if (!cameraId.Equals(settings.Id, StringComparison.OrdinalIgnoreCase))
                settings.Id = cameraId;
            AppSettings all = store.Detection;
            if (!all.Cameras.Any(camera => camera.Id.Equals(cameraId, StringComparison.OrdinalIgnoreCase)))
                return Results.NotFound();
            all.Cameras.RemoveAll(camera => camera.Id.Equals(cameraId, StringComparison.OrdinalIgnoreCase));
            all.Cameras.Add(settings);
            store.SaveDetection(all, store.Service.Revision);
            host.ApplyDetectionSettings(all, store.Service.Runtime.AutoStartCameras);
            return Results.Ok(settings);
        });

        app.MapDelete("/api/v1/cameras/{cameraId}", (string cameraId, ServiceSettingsStore store, DetectionRuntimeHost host) =>
        {
            AppSettings all = store.Detection;
            if (all.Cameras.RemoveAll(camera => camera.Id.Equals(cameraId, StringComparison.OrdinalIgnoreCase)) == 0)
                return Results.NotFound();
            store.SaveDetection(all, store.Service.Revision);
            host.ApplyDetectionSettings(all, store.Service.Runtime.AutoStartCameras);
            return Results.NoContent();
        });

        app.MapPost("/api/v1/cameras/{cameraId}/start", (string cameraId, DetectionRuntimeHost host) => host.StartCamera(cameraId) ? Results.Ok() : Results.NotFound());
        app.MapPost("/api/v1/cameras/{cameraId}/stop", (string cameraId, DetectionRuntimeHost host) => host.StopCamera(cameraId) ? Results.Ok() : Results.NotFound());
        app.MapPost("/api/v1/cameras/{cameraId}/restart", (string cameraId, DetectionRuntimeHost host) =>
        {
            if (!host.StopCamera(cameraId) || !host.StartCamera(cameraId)) return Results.NotFound();
            return Results.Ok();
        });
    }

    private static void MapCameraRegions(WebApplication app)
    {
        app.MapGet("/api/v1/cameras/{cameraId}/rois", (string cameraId, ServiceSettingsStore store) =>
        {
            CameraSettings? camera = store.Detection.Cameras.FirstOrDefault(item => item.Id.Equals(cameraId, StringComparison.OrdinalIgnoreCase));
            return camera is null ? Results.NotFound() : Results.Ok(camera.Rois);
        });

        app.MapGet("/api/v1/cameras/{cameraId}/tasks", (string cameraId, ServiceSettingsStore store) =>
        {
            CameraSettings? camera = store.Detection.Cameras.FirstOrDefault(item => item.Id.Equals(cameraId, StringComparison.OrdinalIgnoreCase));
            return camera is null ? Results.NotFound() : Results.Ok(camera.Rois.SelectMany(roi => roi.Processing.Select(item => new { roi.Name, RoiId = roi.Id, Task = item })));
        });

        app.MapPost("/api/v1/cameras/{cameraId}/rois", (string cameraId, NamedRoi roi, ServiceSettingsStore store, DetectionRuntimeHost host) =>
        {
            CameraSettings? camera = store.Detection.Cameras.FirstOrDefault(item => item.Id.Equals(cameraId, StringComparison.OrdinalIgnoreCase));
            if (camera is null) return Results.NotFound();
            roi.Id = string.IsNullOrWhiteSpace(roi.Id) ? Guid.NewGuid().ToString("N") : roi.Id;
            camera.Rois.Add(roi);
            AppSettings all = store.Detection;
            all.Cameras.RemoveAll(item => item.Id.Equals(cameraId, StringComparison.OrdinalIgnoreCase));
            all.Cameras.Add(camera);
            store.SaveDetection(all, store.Service.Revision);
            host.ApplyDetectionSettings(all, store.Service.Runtime.AutoStartCameras);
            return Results.Created($"/api/v1/cameras/{cameraId}/rois/{roi.Id}", roi);
        });

        app.MapGet("/api/v1/cameras/{cameraId}/rois/{roiId}", (string cameraId, string roiId, ServiceSettingsStore store) =>
        {
            NamedRoi? roi = store.Detection.Cameras.FirstOrDefault(item => item.Id.Equals(cameraId, StringComparison.OrdinalIgnoreCase))?.Rois
                .FirstOrDefault(item => item.Id.Equals(roiId, StringComparison.OrdinalIgnoreCase));
            return roi is null ? Results.NotFound() : Results.Ok(roi);
        });

        app.MapPut("/api/v1/cameras/{cameraId}/rois/{roiId}", (string cameraId, string roiId, NamedRoi roi, ServiceSettingsStore store, DetectionRuntimeHost host) =>
        {
            AppSettings all = store.Detection;
            CameraSettings? camera = all.Cameras.FirstOrDefault(item => item.Id.Equals(cameraId, StringComparison.OrdinalIgnoreCase));
            NamedRoi? existing = camera?.Rois.FirstOrDefault(item => item.Id.Equals(roiId, StringComparison.OrdinalIgnoreCase));
            if (camera is null || existing is null) return Results.NotFound();
            roi.Id = roiId;
            camera.Rois.Remove(existing);
            camera.Rois.Add(roi);
            store.SaveDetection(all, store.Service.Revision);
            host.ApplyDetectionSettings(all, store.Service.Runtime.AutoStartCameras);
            return Results.Ok(roi);
        });

        app.MapDelete("/api/v1/cameras/{cameraId}/rois/{roiId}", (string cameraId, string roiId, ServiceSettingsStore store, DetectionRuntimeHost host) =>
        {
            AppSettings all = store.Detection;
            CameraSettings? camera = all.Cameras.FirstOrDefault(item => item.Id.Equals(cameraId, StringComparison.OrdinalIgnoreCase));
            if (camera is null || camera.Rois.RemoveAll(item => item.Id.Equals(roiId, StringComparison.OrdinalIgnoreCase)) == 0)
                return Results.NotFound();
            store.SaveDetection(all, store.Service.Revision);
            host.ApplyDetectionSettings(all, store.Service.Runtime.AutoStartCameras);
            return Results.NoContent();
        });
    }

    private static void MapRegionTasks(WebApplication app)
    {
        app.MapPost("/api/v1/cameras/{cameraId}/rois/{roiId}/tasks", (string cameraId, string roiId, CameraProcessingSettings task, ServiceSettingsStore store, DetectionRuntimeHost host) =>
        {
            AppSettings all = store.Detection;
            NamedRoi? roi = all.Cameras.FirstOrDefault(item => item.Id.Equals(cameraId, StringComparison.OrdinalIgnoreCase))?.Rois
                .FirstOrDefault(item => item.Id.Equals(roiId, StringComparison.OrdinalIgnoreCase));
            if (roi is null) return Results.NotFound();
            task.Id = string.IsNullOrWhiteSpace(task.Id) ? Guid.NewGuid().ToString("N") : task.Id;
            roi.Processing.Add(task);
            store.SaveDetection(all, store.Service.Revision);
            host.ApplyDetectionSettings(all, store.Service.Runtime.AutoStartCameras);
            return Results.Created($"/api/v1/cameras/{cameraId}/rois/{roiId}/tasks/{task.Id}", task);
        });

        app.MapPut("/api/v1/cameras/{cameraId}/rois/{roiId}/tasks/{taskId}", (
            string cameraId,
            string roiId,
            string taskId,
            CameraProcessingSettings task,
            ServiceSettingsStore store,
            DetectionRuntimeHost host) =>
        {
            AppSettings all = store.Detection;
            CameraProcessingSettings? existing = all.DetectionTask(cameraId, roiId, taskId);
            if (existing is null) return Results.NotFound();
            task.Id = taskId;
            existing.Type = task.Type;
            existing.Name = task.Name;
            existing.Enabled = task.Enabled;
            existing.MaxFps = task.MaxFps;
            existing.Threads = task.Threads;
            existing.Options = task.Options;
            store.SaveDetection(all, store.Service.Revision);
            host.ApplyDetectionSettings(all, store.Service.Runtime.AutoStartCameras);
            return Results.Ok(existing);
        });

        app.MapDelete("/api/v1/cameras/{cameraId}/rois/{roiId}/tasks/{taskId}", (string cameraId, string roiId, string taskId, ServiceSettingsStore store, DetectionRuntimeHost host) =>
        {
            AppSettings all = store.Detection;
            NamedRoi? roi = all.Cameras.FirstOrDefault(item => item.Id.Equals(cameraId, StringComparison.OrdinalIgnoreCase))?.Rois
                .FirstOrDefault(item => item.Id.Equals(roiId, StringComparison.OrdinalIgnoreCase));
            if (roi is null || roi.Processing.RemoveAll(item => item.Id.Equals(taskId, StringComparison.OrdinalIgnoreCase)) == 0)
                return Results.NotFound();
            store.SaveDetection(all, store.Service.Revision);
            host.ApplyDetectionSettings(all, store.Service.Runtime.AutoStartCameras);
            return Results.NoContent();
        });
    }
}
