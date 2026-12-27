using System.Reflection;
using System.Text;
using HshDetectionEngin;
using HshDetectionService;
using Microsoft.AspNetCore.Http;

internal static class ParkingDiscoveryStreamChecks
{
    public static async Task Run(Action<bool, string> check)
    {
        var method = typeof(ParkingApi).Assembly.GetType("HshDetectionService.ParkingDiscoveryStream", true)!
            .GetMethod("WriteAsync", BindingFlags.Static | BindingFlags.NonPublic)!;
        Task Write(HttpContext context, Func<CancellationToken, IProgress<ParkingDiscoveryUpdate>, Action<ParkingLiveFrame>, Task<ParkingDiscoveryResult>> run, Action? validate = null) =>
            (Task)method.Invoke(null, [context, run, validate ?? (() => { }), CancellationToken.None])!;
        var sample = new ParkingSample(DateTime.UtcNow, DateTime.UtcNow, "ok", [], [], [1, 2, 3]);
        var result = new ParkingDiscoveryResult([], 0, 0, 0, 3, sample);
        var context = new DefaultHttpContext();
        using var output = new MemoryStream(); context.Response.Body = output;
        bool validated = false;
        await Write(context, async (token, progress, frame) =>
        {
            for (int i = 0; i < 100; i++)
            {
                progress.Report(new(i * 100, 10000, 3, "checking", result));
                frame(new(i, DateTime.UtcNow, [(byte)i, 255, 216, 217]));
            }
            await Task.Delay(25, token);
            return result;
        }, () => validated = true);
        string body = Encoding.UTF8.GetString(output.ToArray());
        check(context.Response.ContentType!.StartsWith("multipart/x-mixed-replace") && context.Response.Headers["X-Accel-Buffering"] == "no",
            "Discovery starts a non-buffered authenticated response using the existing request.");
        check(body.Contains("\"type\":\"progress\"") && body.Contains("\"elapsedMilliseconds\":9900") && body.Contains("\"jpeg\":null"),
            "Only the newest progress is retained and preview JPEGs are not repeated inside JSON.");
        check(body.Split("Content-Type: image/jpeg").Length == 2 && output.ToArray().AsSpan().IndexOf(new byte[] { 99, 255, 216, 217 }) >= 0,
            "A slow consumer receives the latest original JPEG bytes without a queue or base64 conversion.");
        check(validated && body.Contains("\"type\":\"result\""), "The final result is revision-checked before delivery.");

        var failed = new DefaultHttpContext(); using var failedOutput = new MemoryStream(); failed.Response.Body = failedOutput;
        await Write(failed, async (token, progress, _) =>
        {
            progress.Report(new(0, 10000, 0, "connecting", null));
            await Task.Delay(10, token);
            throw new ParkingSettingsException("parking_detection_unavailable");
        });
        string failure = Encoding.UTF8.GetString(failedOutput.ToArray());
        check(failure.Contains("\"type\":\"error\"") && failure.Contains("parking_detection_unavailable") && !failure.Contains("\"type\":\"result\""),
            "A running stream reports a plain error code and never publishes an incomplete final layout.");

        using var cancel = new CancellationTokenSource(50);
        var cancelled = new DefaultHttpContext { RequestAborted = cancel.Token };
        using var cancelledOutput = new MemoryStream(); cancelled.Response.Body = cancelledOutput;
        bool stopped = false;
        await Write(cancelled, async (token, progress, _) =>
        {
            try { progress.Report(new(0, 10000, 0, "connecting", null)); await Task.Delay(Timeout.Infinite, token); return result; }
            finally { stopped = true; }
        });
        check(stopped && !Encoding.UTF8.GetString(cancelledOutput.ToArray()).Contains("\"type\":\"result\""),
            "Disconnecting the live request cancels the producer and never commits its partial geometry.");
    }
}
