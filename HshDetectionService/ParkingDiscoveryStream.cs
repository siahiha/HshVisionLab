using System.Text;
using System.Text.Json;
using HshDetectionEngin;
using Microsoft.AspNetCore.Http.Features;

namespace HshDetectionService;

// JPEG bytes are written directly. Each producer owns a single replaceable latest
// value, so a slow network never queues images or intermediate geometry results.
internal sealed class ParkingDiscoveryStream(ParkingCamera camera, ParkingDiscoveryOptions options) : IResult
{
    private const string Boundary = "parking-discovery";
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private sealed class ProgressSink(Action<ParkingDiscoveryUpdate> publish) : IProgress<ParkingDiscoveryUpdate>
    {
        public void Report(ParkingDiscoveryUpdate value) => publish(value);
    }

    public Task ExecuteAsync(HttpContext context)
    {
        var monitor = context.RequestServices.GetRequiredService<ParkingMonitor>();
        var store = context.RequestServices.GetRequiredService<ParkingStore>();
        var lifetime = context.RequestServices.GetRequiredService<IHostApplicationLifetime>();
        return WriteAsync(context, (token, updates, live) => monitor.DiscoverSpotsAsync(camera, options, token, updates, live),
            () => { if (camera.Revision > 0) store.PrepareSourceTest(camera); }, lifetime.ApplicationStopping);
    }

    internal static async Task WriteAsync(HttpContext context,
        Func<CancellationToken, IProgress<ParkingDiscoveryUpdate>, Action<ParkingLiveFrame>, Task<ParkingDiscoveryResult>> run,
        Action validateFinal, CancellationToken stoppingToken)
    {
        using var request = CancellationTokenSource.CreateLinkedTokenSource(context.RequestAborted, stoppingToken);
        using var wake = new SemaphoreSlim(0, 1);
        ParkingDiscoveryUpdate? pendingUpdate = null;
        ParkingLiveFrame? pendingFrame = null;
        void Wake()
        {
            if (wake.CurrentCount == 0)
                try { wake.Release(); } catch (SemaphoreFullException) { }
        }
        var progress = new ProgressSink(update =>
{
    Interlocked.Exchange(ref pendingUpdate, update);
    Wake();
});
        Task<ParkingDiscoveryResult> scan = run(request.Token, progress,
            frame =>
{
    Interlocked.Exchange(ref pendingFrame, frame);
    Wake();
});
        async Task SignalCompletion() { try { await scan; } catch { } finally { Wake(); } }
        Task completion = SignalCompletion();
        ParkingDiscoveryResult? lastPreview = null;
        var response = context.Response;
        context.Features.Get<IHttpResponseBodyFeature>()?.DisableBuffering();
        response.ContentType = $"multipart/x-mixed-replace; boundary={Boundary}";
        response.Headers["X-Accel-Buffering"] = "no";
        response.Headers.CacheControl = "no-store";
        async Task WritePart(string contentType, ReadOnlyMemory<byte> bytes, DateTime? captured = null)
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(request.Token);
            timeout.CancelAfter(TimeSpan.FromSeconds(12));
            string timestamp = captured.HasValue ? $"X-Capture-Time: {captured:O}\r\n" : "";
            byte[] header = Encoding.ASCII.GetBytes(FormattableString.Invariant($"--{Boundary}\r\nContent-Type: {contentType}\r\nContent-Length: {bytes.Length}\r\n{timestamp}\r\n"));
            await response.Body.WriteAsync(header, timeout.Token);
            await response.Body.WriteAsync(bytes, timeout.Token);
            await response.Body.WriteAsync("\r\n"u8.ToArray(), timeout.Token);
            await response.Body.FlushAsync(timeout.Token);
        }
        Task WriteJson(object message) => WritePart("application/json", JsonSerializer.SerializeToUtf8Bytes(message, Json));
        async Task WriteError(string code)
        {
            try { await WriteJson(new { type = "error", code }); }
            catch (Exception ex) when (ex is IOException or OperationCanceledException) { request.Cancel(); }
        }
        try
        {
            while (true)
            {
                var update = Interlocked.Exchange(ref pendingUpdate, null);
                if (update is not null)
                {
                    // The separate JPEG part already supplies video; progress never repeats it.
                    var preview = update.Preview;
                    if (ReferenceEquals(preview, lastPreview)) preview = null;
                    else lastPreview = preview;
                    if (preview?.Sample is { } sample)
                        preview = preview with { Sample = sample with { Jpeg = null } };
                    await WriteJson(new { type = "progress", update = update with { Preview = preview } });
                }
                var frame = Interlocked.Exchange(ref pendingFrame, null);
                if (frame is not null) await WritePart("image/jpeg", frame.Jpeg, frame.CapturedUtc);
                if (scan.IsCompleted)
                {
                    var result = await scan;
                    validateFinal();
                    await WriteJson(new { type = "result", result });
                    break;
                }
                if (update is null && frame is null) await wake.WaitAsync(request.Token);
            }
        }
        catch (ParkingSettingsException error) when (!request.IsCancellationRequested)
        {
            await WriteError(error.Code);
        }
        catch (OperationCanceledException) { request.Cancel(); }
        catch (IOException) { request.Cancel(); }
        catch (Exception) when (!request.IsCancellationRequested) { await WriteError("parking_unavailable"); }
        finally
        {
            request.Cancel();
            try { await scan; } catch { /* Never echo native errors or private source addresses. */ }
            await completion;
        }
    }
}
