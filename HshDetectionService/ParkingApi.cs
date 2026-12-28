using HshDetectionEngin;
using Microsoft.AspNetCore.Routing;
using System.Text.Json;

namespace HshDetectionService;

public static class ParkingApi
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public sealed class PresenceMergeQuery
    {
        public ParkingMergeMode? MergeMode { get; set; }
        public int? MergeMinutes { get; set; }
        internal ParkingPresenceMerge Filter => new(MergeMode ?? ParkingMergeMode.None, MergeMinutes ?? ParkingPresenceMerge.DefaultMinutes);
        internal bool IsValid => Enum.IsDefined(Filter.Mode) && Filter.Minutes > 0;
    }

    public static void Map(WebApplication app)
    {
        var group = app.MapGroup("/api/v1/parking");
        ConfigureEndpointFilter(group);
        MapParkingStatus(group);
        MapParkingHistory(group);
        MapCameraManagement(group);
        MapCameraStreams(group);
        MapSpotDiscovery(group);
    }

    private static void ConfigureEndpointFilter(RouteGroupBuilder group)
    {
        group.AddEndpointFilter(async (context, next) =>
        {
            context.HttpContext.Response.Headers.CacheControl = "no-store";
            try { return await next(context); }
            catch (ParkingSettingsException error)
            {
                int status = error.Code switch
                {
                    "camera_not_found" => StatusCodes.Status404NotFound,
                    "duplicate_camera_id" or "parking_conflict" => StatusCodes.Status409Conflict,
                    _ => StatusCodes.Status400BadRequest
                };
                return Results.Json(new { code = error.Code }, statusCode: status);
            }
        });
    }

    private static void MapParkingStatus(RouteGroupBuilder group)
    {
        group.MapGet("/options", (ServiceSettingsStore settings) => Results.Ok(new
        {
            sharedCameras = settings.Detection.Cameras.Select(c => new { c.Id, c.Name }),
            models = InstalledModelNames(),
            modelInputSizes = InstalledModelNames().ToDictionary(model => model, VehicleModelCatalog.InputSizes)
        }));
        group.MapGet("/cameras", (ParkingStore store) => Results.Ok(store.Cameras.Select(CameraResponse)));
        group.MapPost("/spots/status", ParkingSpotStatusApi.Read);
    }

    private static void MapParkingHistory(RouteGroupBuilder group)
    {
        group.MapGet("/cameras/{id}/history", (string id, long? before, int? limit, DateTimeOffset? fromUtc, DateTimeOffset? untilUtc, ParkingHistoryStore history) =>
            fromUtc >= untilUtc ? Results.BadRequest(new { code = "invalid_date_range" }) :
            Results.Ok(history.Read(id, before, limit ?? 50, fromUtc, untilUtc)));
        group.MapGet("/cameras/{id}/presence", (
            string id,
            long? offset,
            long? through,
            int? limit,
            DateTimeOffset? fromUtc,
            DateTimeOffset? untilUtc,
            string? spotId,
            [AsParameters] PresenceMergeQuery merge,
            ParkingHistoryStore history) =>
            fromUtc >= untilUtc ? Results.BadRequest(new { code = "invalid_date_range" }) :
            !merge.IsValid ? Results.BadRequest(new { code = "invalid_presence_merge" }) :
            Results.Ok(history.ReadPresence(id, offset ?? 0, through, limit ?? 50, fromUtc, untilUtc, spotId, merge.Filter)));
        group.MapGet("/cameras/{id}/presence/groups", (
            string id,
            long? offset,
            long? through,
            int? limit,
            DateTimeOffset? fromUtc,
            DateTimeOffset? untilUtc,
            [AsParameters] PresenceMergeQuery merge,
            ParkingHistoryStore history) =>
            fromUtc >= untilUtc ? Results.BadRequest(new { code = "invalid_date_range" }) :
            !merge.IsValid ? Results.BadRequest(new { code = "invalid_presence_merge" }) :
            Results.Ok(history.ReadPresenceGroups(id, offset ?? 0, through, limit ?? 50, fromUtc, untilUtc, merge.Filter)));
        group.MapGet("/history/{eventId}/photo", (string eventId, ParkingHistoryStore history) =>
            history.OpenPhoto(eventId) is { } jpeg ? Results.Stream(jpeg, "image/jpeg") : Results.NotFound());
    }

    private static void MapCameraManagement(RouteGroupBuilder group)
    {
        group.MapPost("/cameras", (ParkingCamera draft, ParkingStore store) =>
            Results.Ok(CameraResponse(store.Create(draft))));
        group.MapPut("/cameras/{id}", UpdateCamera);
        group.MapDelete("/cameras/{id}", (string id, long revision, ParkingStore store) =>
        {
            store.Delete(id, revision);
            return Results.NoContent();
        });

        group.MapGet("/cameras/{id}/checkpoints", (string id, long? revision, ParkingStore store, ParkingHistoryStore history) =>
        {
            var camera = store.Find(id);
            if (camera is null) return Results.NotFound(new { code = "camera_not_found" });
            if (revision.HasValue && camera.Revision != revision)
                return Results.Conflict(new { code = "parking_conflict" });
            return Results.Ok(history.ReadInitialSample(camera));
        });
    }

    private static void MapCameraStreams(RouteGroupBuilder group)
    {
        group.MapGet("/cameras/{id}/sample", (
            string id,
            long? revision,
            bool? includeImage,
            DateTimeOffset? knownCapture,
            ParkingStore store,
            ParkingMonitor monitor) =>
        {
            var camera = store.Find(id);
            if (camera is null) return Results.NotFound(new { code = "camera_not_found" });
            if (revision.HasValue && camera.Revision != revision)
                return Results.Conflict(new { code = "parking_conflict" });
            var sample = monitor.GetSample(camera);
            return Results.Ok(includeImage == false || knownCapture.HasValue && knownCapture.Value.UtcDateTime == sample.CapturedAtUtc
                ? sample with { Jpeg = null }
                : sample);
        });
        group.MapGet("/cameras/{id}/live", (string id, long? revision, ParkingStore store) =>
        {
            var camera = store.Find(id);
            if (camera is null) return Results.NotFound(new { code = "camera_not_found" });
            if (revision.HasValue && camera.Revision != revision)
                return Results.Conflict(new { code = "parking_conflict" });
            return (IResult)new ParkingLiveStream(camera);
        });
        group.MapPost("/preview", async (ParkingCamera draft, ParkingStore store, ParkingMonitor monitor, CancellationToken ct) =>
        {
            var camera = store.PreparePreview(draft);
            var sample = await monitor.PreviewAsync(camera, ct);
            return sample?.Jpeg is { Length: > 0 } ? Results.Ok(sample)
                : Results.Json(new { code = "parking_unavailable" }, statusCode: StatusCodes.Status503ServiceUnavailable);
        });
        group.MapPost("/source-test", async (ParkingCamera draft, ParkingStore store, ParkingMonitor monitor, CancellationToken ct) =>
        {
            byte[]? jpeg = await monitor.TestSourceAsync(store.PrepareSourceTest(draft), ct);
            return jpeg is { Length: > 0 } ? Results.File(jpeg, "image/jpeg") :
                Results.Json(new { code = "parking_unavailable" }, statusCode: StatusCodes.Status503ServiceUnavailable);
        });
    }

    private static void MapSpotDiscovery(RouteGroupBuilder group)
    {
        group.MapPost("/discover", async (ParkingDiscoveryRequest request, ParkingStore store, HttpContext context, CancellationToken ct) =>
        {
            if (request.Camera is null || request.Options is null)
                return Results.BadRequest(new { code = "invalid_discovery_options" });
            request.Options.Validate();
            var spots = request.Camera.Spots ?? [];
            ParkingSpotDiscovery.ValidateSpots(spots);
            // Validate/recover the source by revision without persisting an editor draft.
            var camera = store.PreparePreview(request.Camera with { Spots = [] }) with { Spots = spots };
            var result = await context.RequestServices.GetRequiredService<ParkingMonitor>().DiscoverSpotsAsync(camera, request.Options, ct);
            // An edit by another client during the scan must never be applied to this draft.
            if (camera.Revision > 0) store.PrepareSourceTest(camera);
            return Results.Ok(result);
        });
        group.MapPost("/discover/live", (ParkingDiscoveryRequest request, ParkingStore store) =>
        {
            if (request.Camera is null || request.Options is null)
                return (IResult)Results.BadRequest(new { code = "invalid_discovery_options" });
            request.Options.Validate();
            var spots = request.Camera.Spots ?? [];
            ParkingSpotDiscovery.ValidateSpots(spots);
            var camera = store.PreparePreview(request.Camera with { Spots = [] }) with { Spots = spots };
            return new ParkingDiscoveryStream(camera, request.Options);
        });
    }

    private static IResult UpdateCamera(string id, JsonElement body, ParkingStore store)
    {
        var current = store.Find(id) ?? throw new ParkingSettingsException("camera_not_found");
        ParkingCamera? draft;
        try { draft = body.Deserialize<ParkingCamera>(Json); }
        catch (JsonException) { return Results.BadRequest(new { code = "invalid_camera" }); }
        if (draft is null) return Results.BadRequest(new { code = "invalid_camera" });
        // A client from before camera properties were added may still edit processing settings.
        // Preserve the saved values when its payload omits those fields.
        var fields = body.EnumerateObject().Select(field => field.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        draft = draft with
        {
            CameraCode = fields.Contains(nameof(draft.CameraCode)) ? draft.CameraCode : current.CameraCode,
            Enabled = fields.Contains(nameof(draft.Enabled)) ? draft.Enabled : current.Enabled,
            ReconnectDelaySec = fields.Contains(nameof(draft.ReconnectDelaySec)) ? draft.ReconnectDelaySec : current.ReconnectDelaySec,
            InputSize = fields.Contains(nameof(draft.InputSize)) ? draft.InputSize :
                string.Equals(draft.Model, current.Model, StringComparison.OrdinalIgnoreCase) ? current.InputSize : 0,
            AmbiguityTimeoutSeconds = fields.Contains(nameof(draft.AmbiguityTimeoutSeconds))
                ? draft.AmbiguityTimeoutSeconds : current.AmbiguityTimeoutSeconds
        };
        return Results.Ok(CameraResponse(store.Update(id, draft)));
    }

    internal static string[] InstalledModelNames() => VehicleModelCatalog.Enumerate()
        .Where(model => model.Capability == "VehicleDetection").Select(model => model.Name).ToArray();

    private static object CameraResponse(ParkingCamera camera) => new
    {
        camera.Id,
        camera.Name,
        camera.CameraCode,
        camera.Enabled,
        camera.ReconnectDelaySec,
        camera.TargetType,
        camera.SourceKind,
        camera.SharedCameraId,
        sourceUrl = camera.SourceKind == "usb" && CameraSourceAddress.IsUsb(camera.SourceUrl) ? camera.SourceUrl : null,
        hasSourceUrl = !string.IsNullOrEmpty(camera.SourceUrl),
        camera.Transport,
        camera.Model,
        camera.InputSize,
        camera.Confidence,
        camera.IntervalSeconds,
        camera.ShowVehicleBoxes,
        camera.OccupiedConfirmations,
        camera.EmptyConfirmations,
        camera.AmbiguityTimeoutSeconds,
        camera.Spots,
        camera.Revision
    };
}
