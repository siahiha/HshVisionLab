using System.Diagnostics;
using Emgu.CV;
using Emgu.CV.CvEnum;
using Emgu.CV.Structure;
using HshDetectionEngin;

internal static class ParkingBackgroundChecks
{
    public static async Task Run(Action<bool, string> check, string root)
    {
        foreach (string kind in new[] { "rtsp", "usb" })
            await CheckStreamAsync(check, Path.Combine(root, kind), kind);
        await CheckSchedulerAsync(check, Path.Combine(root, "scheduler"));
    }

    private static async Task CheckStreamAsync(Action<bool, string> check, string root, string kind)
    {
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var decoder = new ContinuousSource();
        int opens = 0;
        var hub = new ParkingFrameHub(_ => null, stop.Token, createDecoder: () =>
        {
            Interlocked.Increment(ref opens);
            return decoder;
        });
        var camera = new ParkingCamera { Id = kind, Name = kind, SourceKind = kind,
            SourceUrl = kind == "usb" ? "0" : "synthetic-background-stream", ReconnectDelaySec = 7,
            Spots = [new("one", "One", .5, .5)] };
        var source = ParkingSource.From(camera);
        var history = new ParkingHistoryStore(Path.Combine(root, "events.db"), Path.Combine(root, "photos"));
        var occupancy = new ParkingOccupancy(3, 2);
        long session = 0, sequence = 0;
        async Task ObserveAsync(bool occupied)
        {
            var frame = await hub.ReadAsync(source).WaitAsync(stop.Token);
            using var image = frame?.Image;
            check(frame is not null && frame.Session != 0 && frame.Sequence > sequence &&
                (session == 0 || frame.Session == session),
                "A headless stream provides distinct frames in one stable capture session.");
            session = frame!.Session;
            sequence = frame.Sequence;
            occupancy.Observe(camera.Spots, occupied ? [new(.2, .2, .6, .6, 2, .9f)] : [], frame.CapturedUtc,
                (spot, state, first, _) => history.Apply(new(camera.Id, camera.Name, spot.Id, spot.Name,
                    state, first, frame.CapturedUtc, null)));
        }
        try
        {
            await hub.SetMonitoringAsync([camera, camera with { Id = "same-source" },
                camera with { SourceUrl = "disabled-source", Enabled = false },
                camera with { SourceUrl = "camera-only", Model = "" }]);
            await UntilAsync(() => decoder.IsRunning, stop.Token);
            int idleReads = decoder.Reads;
            await Task.Delay(350, stop.Token);
            check(opens == 1 && decoder.Reads == idleReads && decoder.ReconnectDelayMs == 7000,
                "Headless monitoring shares one decoder, respects reconnect settings and does no preview reads while idle.");
            await ObserveAsync(false); await ObserveAsync(false);
            check(history.Read(camera.Id).Items.Count == 0 && history.ReadCheckpoints(camera)["one"].State == "empty",
                "A headless empty baseline is saved without inventing a change event.");
            await ObserveAsync(true); await ObserveAsync(true); await ObserveAsync(true);
            check(history.Read(camera.Id).Items.Single().State == "occupied",
                "Three distinct frames with unchanged pixels confirm and persist an arrival without a viewer.");

            using (var viewer = new CancellationTokenSource())
            {
                await using var live = hub.WatchAsync(source, () => true, viewer.Token).GetAsyncEnumerator();
                check(await live.MoveNextAsync() && live.Current.Jpeg.Length > 0,
                    "Opening a menu borrows the monitored stream for its live preview.");
            }
            await Task.Delay(250, stop.Token);
            check(opens == 1 && decoder.IsRunning && decoder.Disposals == 0,
                "Closing the last menu or browser viewer leaves the monitored decoder running.");
            await ObserveAsync(false); await ObserveAsync(false);
            check(history.Read(camera.Id).Items.Select(e => e.State).SequenceEqual(["empty", "occupied"]),
                "Vacancy is confirmed and persisted after the last viewer closes.");
            await hub.SetMonitoringAsync([camera with { Enabled = false }]);
            await UntilAsync(() => decoder.Disposals == 1, stop.Token);
            check(!hub.HasFeed(source) && opens == 1,
                "Disabling monitoring releases the sole decoder and feed after its owner exits.");
        }
        finally { stop.Cancel(); }
    }

    private static async Task CheckSchedulerAsync(Action<bool, string> check, string root)
    {
        var history = new ParkingHistoryStore(Path.Combine(root, "events.db"), Path.Combine(root, "photos"));
        var camera = new ParkingCamera { Id = "background", Name = "Background", SourceKind = "rtsp",
            SourceUrl = "synthetic-scheduled-stream", Model = "yolox_nano.onnx", InputSize = 416,
            IntervalSeconds = 1, Spots = [new("one", "One", .5, .5)] };
        DateTime baseline = DateTime.UtcNow.AddMinutes(-1);
        history.Apply(new(camera.Id, camera.Name, "one", "One", "occupied", baseline, baseline, null));
        ParkingCamera[] cameras = [camera];
        int ready = 0, confirmations = 0, opens = 0;
        var decoders = new List<ContinuousSource>();
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        using var sampler = new ParkingSampler(() => Volatile.Read(ref cameras), _ => null,
            () => Volatile.Read(ref ready) != 0,
            observation => { history.Apply(observation); Interlocked.Increment(ref confirmations); },
            history.ReadCheckpoints, null, () =>
            {
                var decoder = new ContinuousSource();
                lock (decoders) decoders.Add(decoder);
                Interlocked.Increment(ref opens);
                return decoder;
            });
        Task scheduler = sampler.RunAsync(stop.Token);
        try
        {
            await Task.Delay(300, stop.Token);
            check(opens == 0, "The scheduler does not open a monitored stream before processing is available.");
            Volatile.Write(ref ready, 1);
            // Deliberately no GetSample, preview, live, HTTP or other UI request.
            await UntilAsync(() => Volatile.Read(ref confirmations) >= 1, stop.Token);
            check(opens == 1 && history.Read(camera.Id).Items.Single().State == "empty" &&
                history.ReadCheckpoints(camera)["one"].State == "empty",
                "The actual scheduler and installed detector confirm and persist vacancy without any UI request.");
            using (var viewer = new CancellationTokenSource())
            {
                await using var live = sampler.WatchLiveAsync(camera, viewer.Token).GetAsyncEnumerator();
                check(await live.MoveNextAsync(), "A scheduled stream also serves a temporary menu viewer.");
            }
            Volatile.Write(ref cameras, [camera with { Revision = 1, OccupiedConfirmations = 4 }]);
            await UntilAsync(() => Volatile.Read(ref confirmations) >= 2, stop.Token);
            check(opens == 1 && history.Read(camera.Id).Items.Count == 1,
                "After closing the viewer, scheduled confirmations continue without reconnecting or duplicating history.");
            Volatile.Write(ref ready, 0);
            await UntilAsync(() => { lock (decoders) return decoders.All(d => d.Disposals == 1); }, stop.Token);
            check(opens == 1, "Loss of processing availability releases background capture.");
            Volatile.Write(ref ready, 1);
            await UntilAsync(() => Volatile.Read(ref confirmations) >= 3, stop.Token);
            check(opens == 2, "Processing resumes with a new capture session and fresh confirmations without opening a menu.");
            Volatile.Write(ref cameras, []);
            await UntilAsync(() => { lock (decoders) return decoders.All(d => d.Disposals == 1); }, stop.Token);
            check(opens == 2, "Removing the monitored camera releases its background capture.");
        }
        finally { stop.Cancel(); await scheduler; }
    }

    private static async Task UntilAsync(Func<bool> predicate, CancellationToken token)
    {
        var deadline = Stopwatch.StartNew();
        while (!predicate())
        {
            if (deadline.Elapsed > TimeSpan.FromSeconds(12))
                throw new TimeoutException("Background parking condition did not complete.");
            await Task.Delay(25, token);
        }
    }

    private sealed class ContinuousSource : IFrameSource
    {
        private int _running, _reads, _disposals;
        public int Reads => Volatile.Read(ref _reads);
        public int Disposals => Volatile.Read(ref _disposals);
        public int ReconnectDelayMs { get; private set; }
        public event Action<string>? StateChanged { add { } remove { } }
        public event Action<Exception>? ErrorOccurred { add { } remove { } }
        public event Action<Mat>? FrameAvailable { add { } remove { } }
        public bool IsRunning => Volatile.Read(ref _running) != 0;
        public int QueueCount => 0;
        public long CapturedFrames => Reads;
        public long DroppedFrames => 0;
        public string Source { get; private set; } = "";
        public void Configure(string source, string transport, int delay) { Source = source; ReconnectDelayMs = delay; }
        public void Start() => Volatile.Write(ref _running, 1);
        public void Stop() => Volatile.Write(ref _running, 0);
        public bool TryDequeueFrame(out Mat frame, int timeout, CancellationToken token)
        {
            frame = null!;
            if (token.WaitHandle.WaitOne(20) || !IsRunning) return false;
            frame = new Mat(72, 128, DepthType.Cv8U, 3);
            frame.SetTo(new MCvScalar(0, 0, 0));
            Interlocked.Increment(ref _reads);
            return true;
        }
        public void Dispose() { Stop(); Interlocked.Increment(ref _disposals); }
    }
}
