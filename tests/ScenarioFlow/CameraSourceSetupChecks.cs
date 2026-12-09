using System.Drawing;
using Emgu.CV;
using Emgu.CV.CvEnum;
using Emgu.CV.Structure;
using HshDetectionEngin;
using HshDetectionEngin.Capture;

internal static class CameraSourceSetupChecks
{
    public static async Task Run(Action<bool, string> check)
    {
        string id = "usb:" + new string('A', 64);
        check(CameraSourceSetup.IsUsbSource("0") && CameraSourceSetup.IsUsbSource(id), "Stable and legacy USB IDs are accepted.");
        check(!CameraSourceSetup.IsUsbSource("-1") && !CameraSourceSetup.IsUsbSource("usb:no-device"), "Malformed USB IDs are rejected.");
        check(CameraSourceSetup.IsTestableSource("rtsps://camera.invalid/live") &&
              !CameraSourceSetup.IsTestableSource("movie.mp4") &&
              !CameraSourceSetup.IsTestableSource("https://camera.invalid") &&
              !CameraSourceSetup.IsTestableSource("rtsp://camera.invalid/\nvideo"),
            "The setup probe accepts RTSP sources and rejects files, web addresses, and control characters.");

        var source = new BorrowedSource(id);
        check(CameraSourceSetup.MatchesRunningSource(source, "TCP", id.ToLowerInvariant(), "UDP"),
            "The same physical USB camera can be shared independently of RTSP transport.");
        var network = new BorrowedSource("rtsp://camera.invalid/live");
        check(CameraSourceSetup.MatchesRunningSource(network, "TCP", network.Source, "tcp") &&
              !CameraSourceSetup.MatchesRunningSource(network, "TCP", network.Source, "udp"),
            "A changed RTSP transport requires its own test connection.");

        using var cancel = new CancellationTokenSource();
        Task<byte[]> pending = CameraSourceSetup.TestAsync(id, "TCP", source, cancel.Token);
        bool busy = false;
        try { await CameraSourceSetup.TestAsync(id, "TCP", source, CancellationToken.None); }
        catch (CameraSourceTestBusyException) { busy = true; }
        check(busy, "Simultaneous tests do not acquire more capture sessions.");
        cancel.Cancel();
        bool cancelled = false;
        try { await pending; }
        catch (OperationCanceledException) { cancelled = true; }
        check(cancelled && !source.HasSubscriber, "Cancelling removes the borrowed frame subscription.");

        Task<byte[]> retry = CameraSourceSetup.TestAsync(id, "TCP", source, CancellationToken.None);
        using var image = new Mat(1080, 1920, DepthType.Cv8U, 3);
        image.SetTo(new MCvScalar(0, 40, 100));
        source.Publish(image);
        using var jpeg = new MemoryStream(await retry);
        using var preview = Image.FromStream(jpeg);
        check(preview.Width == 1280 && preview.Height == 720 && !source.HasSubscriber && !image.IsEmpty,
            "Retry returns a bounded JPEG without disposing the borrowed source image.");
    }

    private sealed class BorrowedSource(string source) : IFrameSource
    {
        public event Action<string>? StateChanged { add { } remove { } }
        public event Action<Exception>? ErrorOccurred { add { } remove { } }
        public event Action<Mat>? FrameAvailable;
        public bool IsRunning => true;
        public bool HasSubscriber => FrameAvailable is not null;
        public void Publish(Mat frame) => FrameAvailable?.Invoke(frame);
        public string Source => source;
        public int QueueCount => 0;
        public long CapturedFrames => 0;
        public long DroppedFrames => 0;
        public void Configure(string address, string transport, int delay) => throw new NotSupportedException();
        public void Start() => throw new NotSupportedException();
        public void Stop() => throw new NotSupportedException();
        public void Dispose() => throw new NotSupportedException();
        public bool TryDequeueFrame(out Mat frame, int timeout, CancellationToken token) => throw new NotSupportedException();
    }
}
