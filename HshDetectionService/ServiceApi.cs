using HshDetectionEngin;

namespace HshDetectionService;

public static partial class ServiceApi
{
    public static void Map(WebApplication app)
    {
        app.MapCameraOnvif();
        app.MapCameraSourceSetup();
        ParkingApi.Map(app);
        DatabaseMaintenanceApi.Map(app);

        MapServiceStatus(app);
        MapModelCatalog(app);
        MapSettings(app);
        MapInvocations(app);
        MapSettingsValidation(app);

        MapCameras(app);
        MapCameraRegions(app);
        MapRegionTasks(app);

        MapEventHistory(app);
        MapEventDeletion(app);
        RejectedPlateApi.Map(app);
        MapEventDetails(app);

        MapStreams(app);
        MapWebRtc(app);

        MapFacePeople(app);
        MapFaceSamples(app);
        MapFaceDatabase(app);
        MapPalmRecognition(app);
        MapPersonPlates(app);
        MapFaceEnrollment(app);

        MapTriggers(app);

        app.MapHub<DetectionHub>("/hubs/detections");
    }

    private static void MapServiceStatus(WebApplication app)
    {
        app.MapGet("/health/live", () => Results.Ok(new { status = "live", utc = DateTime.UtcNow }));
        app.MapGet("/health/ready", (DetectionRuntimeHost host) => host.IsReady && host.License.IsValid
            ? Results.Ok(new { status = "ready", license = host.License.Message })
            : Results.Json(new { status = "not_ready", error = host.ReadinessError ?? host.License.Message }, statusCode: StatusCodes.Status503ServiceUnavailable));

        app.MapGet("/api/v1/service/status", (DetectionRuntimeHost host, ServiceSettingsStore store) =>
        {
            var r = Results.Ok(new
            {
                ready = host.IsReady && host.License.IsValid,
                revision = store.Service.Revision,
                serviceNodeId = store.Service.ServiceNodeId,
                license = new { host.License.IsValid, host.License.Message, features = host.License.Claims?.Features.ToString() },
                cameras = host.GetCameraStatuses(),
                eventSequence = host.Events.CurrentSequence(),
                droppedEventCount = host.DroppedEventCount
            });
            return r;
        });

        app.MapGet("/api/v1/service/capabilities", (DetectionRuntimeHost host) => Results.Ok(host.ProcessingModules.Modules.Select(module => new
        {
            type = module.Type.Value,
            displayName = module.DisplayName,
            kind = module.Kind.ToString(),
            optionsType = module.OptionsType?.FullName,
            editorKey = module.EditorKey,
            available = string.IsNullOrWhiteSpace(module.AvailabilityMessage),
            availabilityMessage = module.AvailabilityMessage
        })));
    }

    private static void MapSettings(WebApplication app)
    {
        app.MapPost("/api/v1/service/reload", (DetectionRuntimeHost host, ServiceSettingsStore store) =>
        {
            host.ApplyDetectionSettings(store.Detection, store.Service.Runtime.AutoStartCameras);
            return Results.Ok(new ServiceOperationResult(true, "Runtime reloaded.", store.Service.Revision));
        });

        app.MapGet("/api/v1/settings", (ServiceSettingsStore store) => Results.Ok(new
        {
            revision = store.Service.Revision,
            detection = store.Detection,
            service = store.Service
        }));

        app.MapPut("/api/v1/settings", (ConfigurationUpdateRequest request, ServiceSettingsStore store, DetectionRuntimeHost host) =>
        {
            try
            {
                long expectedRevision = request.Revision;
                bool applyCameraSettings = request.Detection is not null;
                if (request.Detection is not null)
                    store.SaveDetection(request.Detection, expectedRevision);
                if (request.Service is not null)
                {
                    var previous = store.Service;
                    store.SaveService(request.Service, request.Detection is null ? expectedRevision : previous.Revision);
                    applyCameraSettings |= previous.Runtime.AutoStartCameras != request.Service.Runtime.AutoStartCameras ||
                        previous.Runtime.PreviewFps != request.Service.Runtime.PreviewFps;
                }
                if (applyCameraSettings)
                    host.ApplyDetectionSettings(store.Detection, store.Service.Runtime.AutoStartCameras);
                return Results.Ok(new ServiceOperationResult(true, "Settings applied.", store.Service.Revision));
            }
            catch (ConfigurationConflictException ex)
            {
                return Results.Conflict(new { code = "configuration_conflict", expectedRevision = ex.ExpectedRevision, actualRevision = ex.ActualRevision });
            }
        });
    }

    private static void MapSettingsValidation(WebApplication app)
    {
        app.MapPost("/api/v1/settings/validate", (AppSettings settings, DetectionRuntimeHost host) =>
        {
            var errors = new List<string>();
            foreach (CameraSettings camera in settings.Cameras ?? [])
            {
                camera.EnsureProcessingDefaults();
                if (string.IsNullOrWhiteSpace(camera.Id)) errors.Add("Camera id is required.");
                if (string.IsNullOrWhiteSpace(camera.SourceUrl))
                    errors.Add($"Camera '{camera.Name}' source is empty.");
                foreach (NamedRoi roi in camera.Rois)
                    if (roi.Points.Count is > 0 and < 3)
                        errors.Add($"Camera '{camera.Name}' ROI '{roi.Name}' has fewer than three points.");
            }
            return Results.Ok(new { valid = errors.Count == 0, errors, modules = host.ProcessingModules.Descriptors });
        });
    }
}
