using HshDetectionEngin;
using HshDetectionEngin.Capture;

namespace HshDetectionService;

internal static class CameraSourceSetupApi
{
    private static readonly object UsbListGate = new();
    private static Task<IReadOnlyList<UsbCameraDevice>>? _usbList;

    public static void MapCameraSourceSetup(this WebApplication app)
    {
        app.MapGet("/api/v1/camera-sources/usb", ListUsbAsync);
        app.MapPost("/api/v1/camera-sources/test", TestAsync);
    }

    private static async Task<IResult> ListUsbAsync(HttpContext context, CancellationToken cancellationToken)
    {
        context.Response.Headers.CacheControl = "no-store";
        if (!OperatingSystem.IsWindows()) return Results.Ok(Array.Empty<UsbCameraDevice>());
        Task<IReadOnlyList<UsbCameraDevice>> devices;
        lock (UsbListGate)
        {
            if (_usbList is null || _usbList.IsCompleted)
                _usbList = Task.Run(CameraSourceSetup.ListUsbDevices);
            devices = _usbList;
        }
        try { return Results.Ok(await devices.WaitAsync(TimeSpan.FromSeconds(5), cancellationToken)); }
        catch (Exception) when (!cancellationToken.IsCancellationRequested)
        {
            return Results.Json(new { error = "usb_enumeration_failed" }, statusCode: 503);
        }
    }

    private sealed record SourceTestRequest(string? SourceUrl, string? Transport, string? CameraId)
    {
        public override string ToString() => nameof(SourceTestRequest);
    }

    private static async Task<IResult> TestAsync(
        SourceTestRequest request,
        DetectionRuntimeHost host,
        ParkingMonitor parking,
        HttpContext context,
        CancellationToken cancellationToken)
    {
        context.Response.Headers.CacheControl = "no-store";
        string source = request.SourceUrl?.Trim() ?? "";
        string transport = request.Transport?.Trim().ToUpperInvariant() ?? "TCP";
        if (!CameraSourceSetup.IsTestableSource(source) || transport is not ("TCP" or "UDP"))
            return Results.BadRequest(new { error = "invalid_camera_source" });
        if (CameraSourceSetup.IsUsbSource(source) && !OperatingSystem.IsWindows())
            return Results.Json(new { error = "usb_unavailable" }, statusCode: 503);
        try
        {
            IFrameSource? running = host.FindRunningCamera(source, transport, request.CameraId)?.FrameSource;
            if (running is null && parking.TryTestActiveSourceAsync(source, transport, cancellationToken) is { } parkingRead)
                return await parkingRead is { } image ? Results.File(image, "image/jpeg") :
                    Results.Json(new { error = "camera_test_failed" }, statusCode: 422);
            byte[] jpeg = await CameraSourceSetup.TestAsync(source, transport, running, cancellationToken);
            return Results.File(jpeg, "image/jpeg");
        }
        catch (CameraSourceTestBusyException) { return Results.Conflict(new { error = "camera_test_busy" }); }
        catch (TimeoutException) { return Results.Json(new { error = "camera_test_timeout" }, statusCode: 504); }
        catch (Exception) when (!cancellationToken.IsCancellationRequested)
        {
            return Results.Json(new { error = "camera_test_failed" }, statusCode: 422);
        }
    }
}

public sealed partial class DetectionRuntimeHost
{
    internal Camera? FindRunningCamera(string source, string transport, string? cameraId = null)
    {
        Camera[] cameras;
        lock (_gate) cameras = _cameras.Values.ToArray();
        foreach (var camera in cameras.OrderByDescending(c =>
                     string.Equals(c.Settings.Id, cameraId, StringComparison.OrdinalIgnoreCase)))
        {
            if (CameraSourceSetup.MatchesRunningSource(camera.FrameSource, camera.Settings.Transport, source, transport))
                return camera;
        }
        return null;
    }
}
