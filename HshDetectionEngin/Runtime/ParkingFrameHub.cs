using System.Runtime.CompilerServices;
using System.Globalization;
using Emgu.CV;
using HshDetectionEngin.Capture;

namespace HshDetectionEngin;

public sealed record ParkingLiveFrame(long Sequence, DateTime CapturedUtc, byte[] Jpeg);

internal sealed record ParkingSource(string Kind, string Address, string Transport)
{
    public static ParkingSource From(ParkingCamera camera) => Create(camera.SourceKind,
        (camera.SourceKind == "shared" ? camera.SharedCameraId : camera.SourceUrl) ?? "",
        camera.Transport);

    public static ParkingSource Create(string kind, string address, string transport)
    {
        if (kind == "usb")
            address = CameraSourceAddress.TryGetUsbIndex(address, out int index) ? index.ToString(CultureInfo.InvariantCulture)
                : address.ToUpperInvariant();
        return new(kind, address, kind == "rtsp" ? transport.ToLowerInvariant() : "");
    }

    public override string ToString() => Kind;
}

internal sealed record ParkingSourceFrame(Mat Image, long Session, long Sequence, DateTime CapturedUtc);

// A successful dequeue owns a newly decoded frame even if a parked scene has
// identical pixels. Negative session IDs cannot collide with managed cameras.
internal sealed class ParkingDecodedFrameClock
{
    private static long _nextSession;
    private readonly long _session = -Interlocked.Increment(ref _nextSession);
    private long _sequence;
    public ParkingSourceFrame Next(Mat image) => new(image, _session, Interlocked.Increment(ref _sequence), DateTime.UtcNow);
}

// A source has one capture owner for its live viewers and periodic sample requests.
internal sealed class ParkingFrameHub(Func<string, CameraRuntime?> findSharedCamera, CancellationToken lifetime,
    Func<string, string, CameraRuntime?>? findRunningCamera = null,
    Func<string, string?>? resolveUsbAlias = null,
    Func<IFrameSource>? createDecoder = null)
{
    private sealed class Feed(ParkingSource source)
    {
        public ParkingSource Source { get; } = source;
        public int Viewers;
        public bool Monitored;
        public int ReconnectDelayMs = 3000;
        public ParkingLiveFrame? Latest;
        public TaskCompletionSource Changed = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource? RetryWait;
        public List<TaskCompletionSource<ParkingSourceFrame?>> Reads { get; } = [];
    }

    private readonly object _gate = new();
    private readonly Dictionary<ParkingSource, Feed> _feeds = [];
    private long _sequence;

    // Scheduled monitoring owns the stream independently of any browser/window.
    // No preview is encoded for this demand; the decoder retains only its newest frame.
    public async ValueTask SetMonitoringAsync(IReadOnlyList<ParkingCamera> cameras)
    {
        var retained = new HashSet<Feed>();
        foreach (var camera in cameras)
        {
            if (!camera.Enabled || string.IsNullOrWhiteSpace(camera.Model) || camera.SourceKind is not ("rtsp" or "usb")) continue;
            var source = ParkingSource.From(camera);
            if (source.Address.Length == 0) continue;
            var feed = await WithFeedKeyAsync(source, key =>
            {
                var active = GetFeed(key);
                active.Monitored = true;
                active.ReconnectDelayMs = Math.Clamp(camera.ReconnectDelaySec, 1, 120) * 1000;
                return active;
            }).ConfigureAwait(false);
            retained.Add(feed);
        }
        lock (_gate)
            foreach (var feed in _feeds.Values)
                if (!retained.Contains(feed))
                {
                    feed.Monitored = false;
                    feed.RetryWait?.TrySetResult();
                }
    }

    public async Task<ParkingSourceFrame?> ReadAsync(ParkingSource source)
    {
        var result = await WithFeedKeyAsync(source, key =>
        {
            if (lifetime.IsCancellationRequested) return Task.FromResult<ParkingSourceFrame?>(null);
            var read = new TaskCompletionSource<ParkingSourceFrame?>(TaskCreationOptions.RunContinuationsAsynchronously);
            var feed = GetFeed(key);
            feed.Reads.Add(read);
            feed.RetryWait?.TrySetResult();
            return read.Task;
        }).ConfigureAwait(false);
        return await result.ConfigureAwait(false);
    }

    public async IAsyncEnumerable<ParkingLiveFrame> WatchAsync(ParkingSource source, Func<bool> canWatch,
        [EnumeratorCancellation] CancellationToken cancellationToken, int reconnectDelaySec = 3)
    {
        using var watch = CancellationTokenSource.CreateLinkedTokenSource(lifetime, cancellationToken);
        if (source.Address.Length == 0 || watch.IsCancellationRequested || !canWatch()) yield break;
        var feed = await WithFeedKeyAsync(source, key =>
        {
            var active = GetFeed(key);
            if (active.Viewers++ == 0) active.ReconnectDelayMs = Math.Clamp(reconnectDelaySec, 1, 120) * 1000;
            return active;
        }).ConfigureAwait(false);
        try
        {
            long sequence = 0;
            while (!watch.IsCancellationRequested && canWatch())
            {
                ParkingLiveFrame? latest;
                Task changed;
                lock (_gate)
                {
                    latest = feed.Latest;
                    changed = feed.Changed.Task;
                }
                if (latest is not null && latest.Sequence != sequence &&
                    DateTime.UtcNow - latest.CapturedUtc < TimeSpan.FromSeconds(3))
                {
                    sequence = latest.Sequence;
                    yield return latest;
                    continue;
                }
                // Recheck the selected configuration and license even if the source is offline.
                try { await changed.WaitAsync(TimeSpan.FromSeconds(1), watch.Token).ConfigureAwait(false); }
                catch (TimeoutException) { }
            }
        }
        finally
        {
            lock (_gate)
                if (--feed.Viewers == 0)
                {
                    feed.Latest = null;
                    feed.RetryWait?.TrySetResult();
                }
        }
    }

    public bool HasFeed(ParkingSource source)
    {
        var found = WithFeedKeyAsync(source, key => !lifetime.IsCancellationRequested && _feeds.ContainsKey(key));
        return found.IsCompletedSuccessfully ? found.Result : found.AsTask().GetAwaiter().GetResult();
    }

    // Apply the lookup and any demand registration atomically. Only mixed legacy-index and
    // hardware-ID feeds need the Windows device list. Query the driver outside the hub lock.
    private ValueTask<T> WithFeedKeyAsync<T>(ParkingSource source, Func<ParkingSource, T> action)
    {
        lock (_gate)
        {
            if (source.Kind != "usb" || _feeds.ContainsKey(source) || !_feeds.Keys.Any(key => key.Kind == "usb" &&
                    CameraSourceAddress.TryGetUsbIndex(key.Address, out _) != CameraSourceAddress.TryGetUsbIndex(source.Address, out _)))
                return ValueTask.FromResult(action(source));
        }
        return ResolveAsync();

        async ValueTask<T> ResolveAsync()
        {
            string? other = await Task.Run(() => (resolveUsbAlias ?? CameraSourceSetup.FindUsbAlias)(source.Address)).ConfigureAwait(false);
            var alternate = other is null ? null : ParkingSource.Create("usb", other, "");
            lock (_gate)
            {
                var key = alternate is not null && !_feeds.ContainsKey(source) && _feeds.ContainsKey(alternate) ? alternate : source;
                return action(key);
            }
        }
    }

    // Called with _gate held. Keep this entry until any native decoder has closed.
    private Feed GetFeed(ParkingSource source)
    {
        if (_feeds.TryGetValue(source, out var existing)) return existing;
        var feed = new Feed(source);
        _feeds.Add(source, feed);
        _ = Task.Run(() => PumpAsync(feed));
        return feed;
    }

    private async Task PumpAsync(Feed feed)
    {
        IFrameSource? decoder = null;
        ParkingDecodedFrameClock? decodedFrames = null;
        CameraRuntime? managed = null;
        long nextLookup = 0;
        try
        {
            while (!lifetime.IsCancellationRequested)
            {
                bool watched;
                bool monitored;
                bool hasReads;
                lock (_gate)
                {
                    watched = feed.Viewers != 0;
                    monitored = feed.Monitored;
                    hasReads = feed.Reads.Count != 0;
                }
                if (!watched && !monitored && !hasReads) break;
                var started = Environment.TickCount64;
                ParkingSourceFrame? frame = null;
                try
                {
                    var source = feed.Source;
                    bool stream = source.Kind is "rtsp" or "usb";
                    if (source.Kind == "shared") managed = findSharedCamera(source.Address);
                    else if (stream && started >= nextLookup)
                    {
                        managed = findRunningCamera?.Invoke(source.Address, source.Transport);
                        nextLookup = started + 1000;
                    }
                    if (managed is { IsRunning: true })
                    {
                        decoder?.Dispose();
                        decoder = null;
                        if (watched || hasReads)
                            frame = await ReadSharedFrameAsync(managed).ConfigureAwait(false);
                    }
                    else if (stream && (monitored || watched || decoder is not null))
                    {
                        if (decoder is null)
                        {
                            decoder = createDecoder?.Invoke() ?? new FrameSource();
                            decodedFrames = new();
                            decoder.Configure(source.Address, source.Transport, feed.ReconnectDelayMs);
                            decoder.Start();
                        }
                        if ((watched || hasReads) && decoder.TryDequeueFrame(out Mat image, hasReads ? 5000 : 350, lifetime))
                            frame = decodedFrames!.Next(image);
                    }
                    else if (source.Kind != "shared")
                    {
                        Mat? image = FrameSource.ReadSingleFrame(source.Address, source.Transport, lifetime);
                        if (image is not null) frame = new(image, 0, 0, DateTime.UtcNow);
                    }

                    if (watched && frame is not null && !lifetime.IsCancellationRequested)
                        PublishPreview(feed, frame);
                }
                catch (Exception) { /* Native read/encode errors can include a private source URL. */ }
                finally
                {
                    if (watched || hasReads) CompleteReads(feed, frame);
                }

                if (!watched && !monitored) continue;
                if (frame is null && feed.Source.Kind == "snapshot")
                {
                    Task wait;
                    lock (_gate)
                    {
                        if (feed.Viewers == 0 || feed.Reads.Count != 0) continue;
                        feed.RetryWait = new(TaskCreationOptions.RunContinuationsAsynchronously);
                        wait = feed.RetryWait.Task;
                    }
                    try { await wait.WaitAsync(TimeSpan.FromMilliseconds(feed.ReconnectDelayMs), lifetime).ConfigureAwait(false); }
                    catch (TimeoutException) { }
                    finally { lock (_gate) feed.RetryWait = null; }
                    continue;
                }
                int period = !watched ? 150 : frame is null || feed.Source.Kind == "snapshot" ? 500 : 67;
                int delay = (int)Math.Max(0, period - (Environment.TickCount64 - started));
                if (delay > 0) await Task.Delay(delay, lifetime).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (lifetime.IsCancellationRequested) { }
        finally
        {
            decoder?.Dispose();
            lock (_gate)
            {
                // Demand may arrive while the final native read is unwinding.
                if (!lifetime.IsCancellationRequested && (feed.Monitored || feed.Viewers > 0 || feed.Reads.Count > 0))
                    _ = Task.Run(() => PumpAsync(feed));
                else
                {
                    _feeds.Remove(feed.Source);
                    foreach (var read in feed.Reads) read.TrySetResult(null);
                    feed.Reads.Clear();
                    feed.Changed.TrySetResult();
                }
            }
        }
    }

    private void PublishPreview(Feed feed, ParkingSourceFrame frame)
    {
        lock (_gate)
            if (feed.Viewers == 0) return;
        byte[] jpeg = ParkingSampler.PreviewJpeg(frame.Image, 960, 540, 72);
        lock (_gate)
        {
            if (feed.Viewers == 0 || lifetime.IsCancellationRequested) return;
            feed.Latest = new(++_sequence, frame.CapturedUtc, jpeg);
            feed.Changed.TrySetResult();
            feed.Changed = new(TaskCreationOptions.RunContinuationsAsynchronously);
        }
    }

    // Transfer the capture to its last sample consumer. Only simultaneous independent
    // model requests need separate full-resolution images.
    private void CompleteReads(Feed feed, ParkingSourceFrame? frame)
    {
        try
        {
            TaskCompletionSource<ParkingSourceFrame?>[] reads;
            lock (_gate)
            {
                if (feed.Reads.Count == 0) return;
                reads = feed.Reads.ToArray();
                feed.Reads.Clear();
            }
            for (int i = 0; i < reads.Length; i++)
            {
                if (frame is null || lifetime.IsCancellationRequested)
                    reads[i].SetResult(null);
                else if (i == reads.Length - 1)
                {
                    reads[i].SetResult(frame);
                    frame = null;
                }
                else
                {
                    try { reads[i].SetResult(frame with { Image = frame.Image.Clone() }); }
                    catch (Exception) { reads[i].TrySetResult(null); }
                }
            }
        }
        finally { frame?.Image.Dispose(); }
    }

    private async Task<ParkingSourceFrame?> ReadSharedFrameAsync(CameraRuntime camera)
    {
        var result = new TaskCompletionSource<ParkingSourceFrame?>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(lifetime);
        timeout.CancelAfter(TimeSpan.FromSeconds(5));
        using var registration = timeout.Token.Register(() => result.TrySetResult(null));
        void CopyBorrowedFrame(Mat borrowed)
        {
            if (result.Task.IsCompleted || camera.GetCaptureStamp(borrowed) is not { } stamp) return;
            Mat copy = borrowed.Clone();
            if (!result.TrySetResult(new(copy, stamp.Session, stamp.Sequence, stamp.CapturedUtc))) copy.Dispose();
        }

        camera.FrameSource.FrameAvailable += CopyBorrowedFrame;
        try
        {
            ParkingSourceFrame? frame = await result.Task.ConfigureAwait(false);
            if (camera.IsRunning && ReferenceEquals(camera, findSharedCamera(camera.Settings.Id))) return frame;
            frame?.Image.Dispose();
            return null;
        }
        finally { camera.FrameSource.FrameAvailable -= CopyBorrowedFrame; }
    }
}
