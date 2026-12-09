using System.Drawing;
using Emgu.CV;
using Emgu.CV.CvEnum;
using Emgu.CV.Structure;
using HshDetectionEngin;
using HshDetectionEngin.Capture;

internal static class ParkingUsbFrameChecks
{
    public static async Task Run(Action<bool, string> check, string usbId)
    {
        var source = new TestCameraSource();
        using var runtime = new CameraRuntime(new CameraSettings { Id = "managed", SourceUrl = usbId }, source);
        runtime.Start();
        var enabled = new ParkingCamera { Id = "parking", SourceKind = "usb", SourceUrl = usbId, Model = "" };
        var disabled = enabled with { Id = "disabled", Enabled = false, Model = "unused.onnx" };
        ParkingCamera[] cameras = [enabled, disabled];
        int lookups = 0;
        using var sampler = new ParkingSampler(() => cameras, id => id == "managed" ? runtime : null, () => true,
            findRunningCamera: (address, transport) =>
            {
                Interlocked.Increment(ref lookups);
                return CameraSourceSetup.MatchesRunningSource(source, "TCP", address, transport) ? runtime : null;
            });
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(8));
        Task scheduler = sampler.RunAsync(stop.Token);
        try
        {
            await Task.Delay(350, stop.Token);
            check(lookups == 0 && sampler.GetSample(disabled).Status == "disabled",
                "The scheduler leaves disabled cameras and camera-only definitions idle.");
            await using var hidden = sampler.WatchLiveAsync(disabled, stop.Token).GetAsyncEnumerator();
            check(!await hidden.MoveNextAsync(), "A disabled camera does not start a live reader.");

            await using var live = sampler.WatchLiveAsync(enabled, stop.Token).GetAsyncEnumerator();
            Task<bool> next = live.MoveNextAsync().AsTask();
            await source.WaitForParkingReader(stop.Token);
            Task<byte[]?> tested = sampler.TestSourceAsync(disabled, stop.Token);
            using var frame = new Mat(72, 128, DepthType.Cv8U, 3);
            frame.SetTo(new MCvScalar(0, 60, 120));
            source.Publish(frame);
            check(await next && live.Current.Jpeg.Length > 0, "A USB camera has a live image without a parking model.");
            using var jpeg = new MemoryStream((await tested)!);
            using var image = Image.FromStream(jpeg);
            check(image.Width == 128 && image.Height == 72 && source.Starts == 1 && lookups == 1 && !frame.IsEmpty,
                "Camera-only test on a disabled draft and live preview borrow the same USB frame from its active owner.");
            check(sampler.TryTestActiveSourceAsync("usb:" + new string('B', 64), "TCP", stop.Token) is null,
                "Camera management can fall back if parking is not using the selected device.");
            var managementTest = sampler.TryTestActiveSourceAsync(usbId, "TCP", stop.Token);
            await source.WaitForParkingReader(stop.Token);
            source.Publish(frame);
            check(managementTest != null && await managementTest is { Length: > 0 } && source.Starts == 1,
                "Camera management can get a test frame through the existing parking capture.");
        }
        finally
        {
            stop.Cancel();
            await scheduler;
        }
        await CheckAliasLookupAsync(check, usbId);
    }

    private static async Task CheckAliasLookupAsync(Action<bool, string> check, string usbId)
    {
        var source = new TestCameraSource();
        using var runtime = new CameraRuntime(new CameraSettings { Id = "managed", SourceUrl = usbId }, source);
        runtime.Start();
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        using var release = new ManualResetEventSlim();
        var resolving = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        int numericOpens = 0;
        var hub = new ParkingFrameHub(_ => runtime, stop.Token, (address, _) =>
        {
            if (address == "0") Interlocked.Increment(ref numericOpens);
            return runtime;
        }, address =>
        {
            resolving.TrySetResult();
            release.Wait(stop.Token);
            return address == "0" ? usbId : null;
        });
        await using var live = hub.WatchAsync(ParkingSource.Create("usb", usbId, ""), () => true, stop.Token).GetAsyncEnumerator();
        Task<bool> next = live.MoveNextAsync().AsTask();
        await source.WaitForParkingReader(stop.Token);
        var numeric = hub.ReadAsync(ParkingSource.Create("usb", "0", ""));
        try
        {
            await resolving.Task.WaitAsync(stop.Token);
            var other = Task.Run(() => hub.ReadAsync(ParkingSource.Create("rtsp", "synthetic-other-input", "TCP")));
            await source.WaitForParkingReader(stop.Token);
            using var frame = new Mat(72, 128, DepthType.Cv8U, 3);
            frame.SetTo(new MCvScalar(0, 60, 120));
            source.Publish(frame);
            using var independent = (await other.WaitAsync(stop.Token))?.Image;
            check(independent is { IsEmpty: false } && await next.WaitAsync(stop.Token),
                "A stalled USB driver alias lookup leaves unrelated capture and live publication responsive.");
            release.Set();
            while (!numeric.IsCompleted)
            {
                source.Publish(frame);
                await Task.Delay(20, stop.Token);
            }
            using var shared = (await numeric)?.Image;
            check(shared is { IsEmpty: false } && numericOpens == 0,
                "A legacy index resolves to the already active hardware-ID feed without a second capture.");
        }
        finally { release.Set(); stop.Cancel(); }
    }

    internal sealed class TestCameraSource : IFrameSource
    {
        private readonly object _gate = new();
        private readonly SemaphoreSlim _subscribed = new(0);
        private Action<Mat>? _frames;
        public event Action<string>? StateChanged;
        public event Action<Exception>? ErrorOccurred { add { } remove { } }
        public event Action<Mat>? FrameAvailable
        {
            add
            {
                lock (_gate)
                {
                    _frames += value;
                    if (_frames!.GetInvocationList().Length > 1) _subscribed.Release();
                }
            }
            remove { lock (_gate) _frames -= value; }
        }
        public Task WaitForParkingReader(CancellationToken token) => _subscribed.WaitAsync(token);
        public void Publish(Mat frame) { Action<Mat>? send; lock (_gate) send = _frames; send?.Invoke(frame); }
        public int Starts { get; private set; }
        public bool IsRunning { get; private set; }
        public int QueueCount => 0;
        public long CapturedFrames => 0;
        public long DroppedFrames => 0;
        public string Source { get; private set; } = "";
        public void Configure(string source, string transport, int delay) => Source = source;
        public void Start() { Starts++; IsRunning = true; StateChanged?.Invoke("connected"); }
        public void Stop() => IsRunning = false;
        public bool TryDequeueFrame(out Mat frame, int timeout, CancellationToken token)
        {
            frame = null!;
            token.WaitHandle.WaitOne(timeout);
            return false;
        }
        public void Dispose() { Stop(); _subscribed.Dispose(); }
    }
}
