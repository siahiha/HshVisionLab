using System.Drawing;
using HshDetectionEngin;

namespace HshDetectionService;

public static partial class ServiceApi
{
    private static void MapStreams(WebApplication app)
    {
        app.MapGet("/api/v1/streams/diagnostics", (WebRtcGateway gateway) => Results.Ok(gateway.GetDiagnostics()));

        app.MapGet("/api/v1/streams/{cameraId}/snapshot", async (string cameraId, DetectionRuntimeHost host, CancellationToken cancellationToken) =>
        {
            using Bitmap? frame = await host.GetLatestFrameAsync(cameraId, cancellationToken);
            if (frame is null) return Results.NotFound();
            using var stream = new MemoryStream();
            frame.Save(stream, System.Drawing.Imaging.ImageFormat.Jpeg);
            return Results.File(stream.ToArray(), "image/jpeg");
        });

        app.MapGet("/api/v1/streams/{cameraId}/overlay", (string cameraId, DetectionRuntimeHost host) =>
        {
            if (!host.TryGetCamera(cameraId, out Camera? camera) || camera is null)
                return Results.NotFound();
            return Results.Ok(camera.GetLiveOverlaySnapshot());
        });
    }

    private static void MapWebRtc(WebApplication app)
    {
        app.MapPost("/api/v1/streams/{cameraId}/webrtc/offer", async (
            string cameraId,
            WebRtcOfferRequest request,
            DetectionRuntimeHost host,
            WebRtcGateway gateway,
            CancellationToken cancellationToken) =>
        {
            if (!host.TryGetCamera(cameraId, out Camera? camera) || camera is null)
                return Results.NotFound(new { error = "Camera was not found." });
            if (!camera.Settings.Enabled || !camera.IsRunning)
                return Results.Conflict(new { error = "Camera is not running." });
            try
            {
                WebRtcOfferResult answer = await gateway.AcceptOfferAsync(cameraId, request.Sdp, cancellationToken,
                    request.MaxWidth ?? 1280, request.MaxHeight ?? 720,
                    leased: request.MaxWidth.HasValue || request.MaxHeight.HasValue);
                if (!host.TryGetCamera(cameraId, out Camera? current) || !ReferenceEquals(current, camera) || !camera.IsRunning)
                {
                    gateway.Close(answer.SessionId);
                    return Results.Conflict(new { error = "Camera changed during video negotiation." });
                }
                return Results.Ok(answer);
            }
            catch (ArgumentException ex) { return Results.BadRequest(new { error = ex.Message }); }
            catch (InvalidOperationException ex) { return Results.BadRequest(new { error = ex.Message }); }
        });

        app.MapDelete("/api/v1/streams/webrtc/{sessionId}", (string sessionId, WebRtcGateway gateway) =>
            gateway.Close(sessionId) ? Results.NoContent() : Results.NotFound());

        app.MapPatch("/api/v1/streams/webrtc/{sessionId}", (string sessionId, WebRtcSessionDemandRequest request, WebRtcGateway gateway) =>
            gateway.UpdateSessionDemand(sessionId, request.MaxWidth, request.MaxHeight) ? Results.NoContent() : Results.NotFound());

        app.MapMethods("/api/v1/streams/{cameraId}/webrtc/whep/{viewerId}", ["OPTIONS", "POST", "PATCH", "DELETE"],
            (
                HttpContext context,
                string cameraId,
                string viewerId,
                ServiceSettingsStore store,
                MediaMtxWebRtcProxy proxy,
                CancellationToken cancellationToken)
                => proxy.HandleAsync(context, cameraId, viewerId, store, cancellationToken));
    }
}
