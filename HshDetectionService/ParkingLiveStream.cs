using System.Text;
using HshDetectionEngin;
using Microsoft.AspNetCore.Http.Features;

namespace HshDetectionService;

internal sealed class ParkingLiveStream(ParkingCamera camera) : IResult
{
    private const string Boundary = "parking-frame";
    private static readonly byte[] LineEnd = "\r\n"u8.ToArray();
    private static readonly byte[] ClosingBoundary = Encoding.ASCII.GetBytes($"--{Boundary}--\r\n");
    private static readonly TimeSpan IdleTimeout = TimeSpan.FromSeconds(12);

    public async Task ExecuteAsync(HttpContext context)
    {
        var monitor = context.RequestServices.GetRequiredService<ParkingMonitor>();
        var lifetime = context.RequestServices.GetRequiredService<IHostApplicationLifetime>();
        using var watch = CancellationTokenSource.CreateLinkedTokenSource(context.RequestAborted, lifetime.ApplicationStopping);
        HttpResponse response = context.Response;
        try
        {
            watch.CancelAfter(IdleTimeout);
            await foreach (ParkingLiveFrame frame in monitor.WatchLiveAsync(camera, watch.Token))
            {
                if (!response.HasStarted)
                {
                    context.Features.Get<IHttpResponseBodyFeature>()?.DisableBuffering();
                    response.ContentType = $"multipart/x-mixed-replace; boundary={Boundary}";
                    response.Headers["X-Accel-Buffering"] = "no";
                }
                // A slow reader must catch up to the latest frame before obtaining another.
                // The deadline also releases the viewer if either capture or the client stalls.
                watch.CancelAfter(IdleTimeout);
                byte[] header = Encoding.ASCII.GetBytes(FormattableString.Invariant(
                    $"--{Boundary}\r\nContent-Type: image/jpeg\r\nContent-Length: {frame.Jpeg.Length}\r\nX-Capture-Time: {frame.CapturedUtc:O}\r\n\r\n"));
                await response.Body.WriteAsync(header, watch.Token);
                await response.Body.WriteAsync(frame.Jpeg, watch.Token);
                await response.Body.WriteAsync(LineEnd, watch.Token);
                await response.Body.FlushAsync(watch.Token);
            }
            if (response.HasStarted)
                await response.Body.WriteAsync(ClosingBoundary, watch.Token);
        }
        catch (OperationCanceledException) when (watch.IsCancellationRequested) { }
        catch (IOException) when (response.HasStarted || context.RequestAborted.IsCancellationRequested) { }

        if (!response.HasStarted && !context.RequestAborted.IsCancellationRequested && !lifetime.ApplicationStopping.IsCancellationRequested)
            await Results.Json(new { code = "parking_unavailable" }, statusCode: StatusCodes.Status503ServiceUnavailable)
                .ExecuteAsync(context);
    }
}
