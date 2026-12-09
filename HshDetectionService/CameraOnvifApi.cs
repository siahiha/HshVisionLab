using HshDetectionEngin.Capture;

namespace HshDetectionService;

public static class CameraOnvifApi
{
    private sealed class ProfileRequest
    {
        public string DeviceId { get; set; } = "";
        public string? Username { get; set; }
        public string? Password { get; set; }
    }

    public static void MapCameraOnvif(this WebApplication app)
    {
        var client = new CameraOnvifClient();
        var group = app.MapGroup("/api/v1/camera-setup/onvif");
        group.AddEndpointFilter(async (context, next) =>
        {
            context.HttpContext.Response.Headers.CacheControl = "no-store";
            try { return await next(context); }
            catch (OnvifCameraException ex)
            {
                int status = ex.Code switch
                {
                    "onvif_device_expired" => StatusCodes.Status400BadRequest,
                    "onvif_busy" => StatusCodes.Status429TooManyRequests,
                    "onvif_timeout" => StatusCodes.Status504GatewayTimeout,
                    _ => StatusCodes.Status422UnprocessableEntity
                };
                return Results.Json(new { code = ex.Code }, statusCode: status);
            }
        });
        group.MapPost("/discover", async (CancellationToken token) =>
            Results.Ok(new { devices = await client.DiscoverAsync(token) }));
        group.MapPost("/profiles", async (ProfileRequest request, CancellationToken token) =>
            Results.Ok(new { profiles = await client.GetProfilesAsync(request.DeviceId, request.Username, request.Password, token) }));
    }
}
