using System.Drawing;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using Emgu.CV;
using Emgu.CV.CvEnum;
using HshDetectionEngin.Capture;

namespace HshDetectionEngin;

public sealed class ParkingSampler : IDisposable
{
    private sealed class CameraState(ParkingCamera configuration, ParkingSample initial)
    {
        public ParkingCamera Configuration { get; } = configuration;
        public ParkingOccupancy Occupancy { get; } = new(configuration.OccupiedConfirmations, configuration.EmptyConfirmations,
            configuration.AmbiguityTimeoutSeconds);
        public long NextDue;
        public long ValidUntil;
        public bool Busy;
        public ParkingSample Sample = initial;
        private readonly Dictionary<string, ParkingSpotState> _pending = initial.Spots
            .Where(s => s.SavedAtUtc.HasValue).ToDictionary(s => s.Id, StringComparer.Ordinal);

        // A saved value is only a display fallback until this spot first confirms in this run.
        public IReadOnlyList<ParkingSpotState> DisplayStates(IReadOnlyList<ParkingSpotState> observed)
        {
            if (_pending.Count == 0) return observed;
            var displayed = observed.ToArray();
            for (int i = 0; i < displayed.Length; i++)
            {
                var spot = displayed[i];
                if (spot.State != "unknown" || spot.AmbiguityExpired) _pending.Remove(spot.Id);
                else if (_pending.TryGetValue(spot.Id, out var saved)) displayed[i] = saved;
            }
            return displayed;
        }

        public byte[]? LastFingerprint;
        public long SourceSession, SourceSequence;
    }

    private sealed record Observation(ParkingSample Sample, byte[]? Fingerprint, long SourceSession, long SourceSequence,
        Mat? EvidenceFrame = null)
    {
        public bool FreshAtCapture { get; init; }
    }

    private sealed class SharedRead(Task<Observation?> task)
    {
        public Task<Observation?> Task { get; } = task;
        public int Readers;
    }

    private sealed record Confirmation(ParkingSpot Spot, string State, DateTime FirstObserved, ParkingBox? Box);

    private sealed record Input(ParkingSource Source, string Model, int InputSize, float Confidence, string TargetType);

    private readonly Func<IReadOnlyList<ParkingCamera>> _getCameras;
    private readonly ParkingFrameHub _frames;
    private readonly Func<bool> _canProcess;
    private readonly Action<ParkingHistoryObservation>? _recordHistory;
    private readonly Func<ParkingCamera, IReadOnlyDictionary<string, ParkingSpotState>>? _readCheckpoints;
    // Both the scheduler and the very first UI request can initialize the same configuration.
    private readonly ConditionalWeakTable<ParkingCamera, Lazy<CameraState>> _cameraStates = new();
    private readonly CancellationTokenSource _lifetime = new();
    private readonly object _stateGate = new();
    private readonly Dictionary<string, CameraState> _states = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<Input, SharedRead> _inFlight = [];
    private readonly ParkingDetectorPool<OnnxVehicleDetector> _detectors = new(Math.Min(2, Environment.ProcessorCount));
    internal int DetectorCount => _detectors.Count;
    private long _sequence;
    private int _previewActive;
    private int _disposed;

    public ParkingSampler(
        Func<IReadOnlyList<ParkingCamera>> getCameras,
        Func<string, CameraRuntime?> findSharedCamera,
        Func<bool> canProcess,
        Action<ParkingHistoryObservation>? recordHistory = null,
        Func<ParkingCamera, IReadOnlyDictionary<string, ParkingSpotState>>? readCheckpoints = null,
        Func<string, string, CameraRuntime?>? findRunningCamera = null)
        : this(getCameras, findSharedCamera, canProcess, recordHistory, readCheckpoints, findRunningCamera, null) { }

    internal ParkingSampler(
        Func<IReadOnlyList<ParkingCamera>> getCameras,
        Func<string, CameraRuntime?> findSharedCamera,
        Func<bool> canProcess,
        Action<ParkingHistoryObservation>? recordHistory,
        Func<ParkingCamera, IReadOnlyDictionary<string, ParkingSpotState>>? readCheckpoints,
        Func<string, string, CameraRuntime?>? findRunningCamera,
        Func<IFrameSource>? createDecoder)
    {
        _getCameras = getCameras;
        _canProcess = canProcess;
        _recordHistory = recordHistory;
        _readCheckpoints = readCheckpoints;
        _frames = new(findSharedCamera, _lifetime.Token, findRunningCamera, createDecoder: createDecoder);
    }

    public IAsyncEnumerable<ParkingLiveFrame> WatchLiveAsync(ParkingCamera camera, CancellationToken cancellationToken)
    {
        IReadOnlyList<ParkingCamera>? previous = null;
        bool current = false;
        bool CanWatch()
        {
            if (!camera.Enabled || !_canProcess()) return false;
            var cameras = _getCameras();
            if (!ReferenceEquals(cameras, previous))
            {
                current = cameras.Any(saved => ReferenceEquals(camera, saved));
                previous = cameras;
            }
            return current;
        }
        return _frames.WatchAsync(ParkingSource.From(camera), CanWatch, cancellationToken, camera.ReconnectDelaySec);
    }

    private CameraState StateFor(ParkingCamera camera) =>
        _cameraStates.GetValue(camera, key => new(() => CreateState(key))).Value;

    private CameraState CreateState(ParkingCamera camera)
    {
        // Saving a display preference must not restart pending occupancy votes or discard an in-flight sample.
        CameraState? active;
        lock (_stateGate) _states.TryGetValue(camera.Id, out active);
        if (active is not null)
        {
            var previous = active.Configuration;
            var comparable = camera with { Revision = previous.Revision, ShowVehicleBoxes = previous.ShowVehicleBoxes, Spots = previous.Spots };
            if (previous == comparable && previous.Spots.SequenceEqual(camera.Spots)) return active;
        }
        IReadOnlyDictionary<string, ParkingSpotState>? saved = null;
        if (camera.Spots.Length > 0 && _readCheckpoints is not null)
        {
            try
            {
                saved = _readCheckpoints(camera);
            }
            catch (Exception ex) when (ex is Microsoft.Data.Sqlite.SqliteException or IOException or UnauthorizedAccessException)
            {
                System.Diagnostics.Trace.TraceWarning("Parking checkpoints unavailable ({0}).", ex.GetType().Name);
            }
        }
        return new(camera, ParkingSample.FromCheckpoints(camera, saved));
    }

    public ParkingSample GetSample(ParkingCamera camera)
    {
        var state = StateFor(camera);
        lock (_stateGate)
        {
            var spots = state.Occupancy.ExpireAmbiguities(state.Sample.Spots, DateTime.UtcNow);
            if (!ReferenceEquals(spots, state.Sample.Spots))
                state.Sample = state.Sample with { Spots = state.DisplayStates(spots) };
            if (state.Sample.Status == "ok" && Environment.TickCount64 >= state.ValidUntil)
                MarkUnknown(state, "stale");
            return state.Sample;
        }
    }

    public async Task<ParkingSample?> PreviewAsync(ParkingCamera camera, CancellationToken cancellationToken)
    {
        // A preview fetch never votes on occupancy or accumulates a queue of editor requests.
        if (Interlocked.CompareExchange(ref _previewActive, 1, 0) != 0) return null;
        try
        {
            return await WithObservationAsync(camera, observation =>
                observation is null ? null : observation.Sample with { Spots = UnknownSpots(camera) },
                cancellationToken).ConfigureAwait(false);
        }
        finally { Volatile.Write(ref _previewActive, 0); }
    }

    public async Task<ParkingDiscoveryResult> DiscoverSpotsAsync(
        ParkingCamera camera,
        ParkingDiscoveryOptions options,
        CancellationToken cancellationToken,
        IProgress<int>? progress = null,
        IProgress<ParkingDiscoveryUpdate>? updates = null,
        Action<ParkingLiveFrame>? liveFrame = null)
    {
        options.Validate();
        ParkingSpotDiscovery.ValidateSpots(camera.Spots);
        if (Interlocked.CompareExchange(ref _previewActive, 1, 0) != 0)
            throw new ParkingSettingsException("discovery_busy");
        using var request = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _lifetime.Token);
        try
        {
            var session = new ParkingDiscoverySession(camera.Spots, options);
            var firstFrame = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            ParkingDiscoveryResult? preview = null;
            int samples = 0, legacyProgress = 0;
            long start = 0;
            int duration = options.DurationSeconds * 1000;
            void Publish()
            {
                long started = Interlocked.Read(ref start);
                int elapsed = started == 0 ? 0 : (int)Math.Clamp(Environment.TickCount64 - started, 0, duration);
                updates?.Report(new(elapsed, duration, Volatile.Read(ref samples), started == 0 ? "connecting" : elapsed < duration ? "checking" : "finishing", Volatile.Read(ref preview)));
                int step = started == 0 ? 0 : Math.Min(options.DurationSeconds, elapsed / 1000 + 1);
                if (step > legacyProgress)
                {
                    legacyProgress = step;
                    progress?.Report(step);
                }
            }
            async Task WatchAsync()
            {
                try
                {
                    // This viewer leases the existing feed for drafts too. Standalone RTSP
                    // keeps its single decoder running throughout warm-up and sampling.
                    await foreach (var frame in _frames.WatchAsync(ParkingSource.From(camera), _canProcess, request.Token, camera.ReconnectDelaySec))
                    {
                        firstFrame.TrySetResult();
                        liveFrame?.Invoke(frame);
                    }
                }
                finally { firstFrame.TrySetCanceled(request.Token); }
            }
            async Task TickAsync()
            {
                using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(250));
                while (await timer.WaitForNextTickAsync(request.Token).ConfigureAwait(false)) Publish();
            }
            Publish();
            Task live = WatchAsync(), ticks = TickAsync();
            try
            {
                if (!_canProcess()) throw new ParkingSettingsException("parking_unavailable");
                try
                {
                    await firstFrame.Task.WaitAsync(TimeSpan.FromSeconds(12), request.Token).ConfigureAwait(false);
                }
                catch (TimeoutException) { throw new ParkingSettingsException("parking_unavailable"); }
                Interlocked.Exchange(ref start, Environment.TickCount64);
                long next = start;
                while (Environment.TickCount64 < start + duration)
                {
                    request.Token.ThrowIfCancellationRequested();
                    long delay = next - Environment.TickCount64;
                    if (delay > 0)
                        await Task.Delay(TimeSpan.FromMilliseconds(delay), request.Token).ConfigureAwait(false);
                    if (Environment.TickCount64 >= start + duration) break;
                    long begun = Environment.TickCount64;
                    await WithObservationAsync(camera, observation =>
                    {
                        if (observation?.Sample is { Status: "unavailable", Jpeg.Length: > 0 })
                            throw new ParkingSettingsException("parking_detection_unavailable");
                        return session.Add(observation?.Sample, observation?.SourceSession ?? 0, observation?.SourceSequence ?? 0, observation?.FreshAtCapture ?? false);
                    }, request.Token).ConfigureAwait(false);
                    Volatile.Write(ref samples, session.Samples);
                    Volatile.Write(ref preview, session.Progress(request.Token));
                    // At most one inference begins per second; slow work drops missed slots.
                    next = Math.Max(begun + 1000, Environment.TickCount64);
                }
                request.Token.ThrowIfCancellationRequested();
                updates?.Report(new(duration, duration, session.Samples, "finishing", Volatile.Read(ref preview)));
                return session.Complete(request.Token);
            }
            finally
            {
                request.Cancel();
                try { await Task.WhenAll(live, ticks).ConfigureAwait(false); }
                catch (OperationCanceledException) when (request.IsCancellationRequested) { }
            }
        }
        finally { Volatile.Write(ref _previewActive, 0); }
    }

    public Task<byte[]?> TestSourceAsync(ParkingCamera camera, CancellationToken cancellationToken) =>
        TestSourceAsync(ParkingSource.From(camera), cancellationToken);

    public Task<byte[]?>? TryTestActiveSourceAsync(string source, string transport, CancellationToken token)
    {
        var target = ParkingSource.Create(CameraSourceAddress.IsUsb(source) ? "usb" : "rtsp", source, transport);
        return _frames.HasFeed(target) ? TestSourceAsync(target, token) : null;
    }

    private async Task<byte[]?> TestSourceAsync(ParkingSource source, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (Interlocked.CompareExchange(ref _previewActive, 1, 0) != 0) return null;
        // A cancelled or timed-out HTTP request must not open another native device while the
        // first read is still unwinding. The worker releases the slot after disposing the frame.
        async Task<byte[]?> GetImageAsync()
        {
            try
            {
                var raw = await _frames.ReadAsync(source).ConfigureAwait(false);
                using var frame = raw?.Image;
                return frame is null || cancellationToken.IsCancellationRequested ? null : PreviewJpeg(frame);
            }
            catch (Exception) { return null; }
            finally { Volatile.Write(ref _previewActive, 0); }
        }
        try
        {
            return await GetImageAsync().WaitAsync(TimeSpan.FromSeconds(10), cancellationToken).ConfigureAwait(false);
        }
        catch (TimeoutException) { return null; }
    }

    public async Task RunAsync(CancellationToken cancellationToken)
    {
        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _lifetime.Token);
        var running = new List<Task>(2);
        IReadOnlyList<ParkingCamera>? configured = null;
        IReadOnlyList<ParkingCamera>? monitored = null;
        bool processing = false;
        try
        {
            while (!lifetime.IsCancellationRequested)
            {
                for (int i = running.Count - 1; i >= 0; i--)
                {
                    if (!running[i].IsCompleted) continue;
                    await running[i].ConfigureAwait(false);
                    running.RemoveAt(i);
                }

                IReadOnlyList<ParkingCamera> cameras = _getCameras();
                bool canProcess = _canProcess();
                if (!ReferenceEquals(monitored, cameras) || processing != canProcess)
                {
                    await _frames.SetMonitoringAsync(canProcess ? cameras : []).ConfigureAwait(false);
                    monitored = cameras;
                    processing = canProcess;
                }
                if (!ReferenceEquals(configured, cameras))
                {
                    _detectors.Retain(DetectorKeys(cameras));
                    var states = cameras.Where(camera => camera.Enabled && !string.IsNullOrWhiteSpace(camera.Model))
                        .Select(StateFor).ToArray();
                    lock (_stateGate) SynchronizeCameras(states, Environment.TickCount64);
                    configured = cameras;
                }
                long now = Environment.TickCount64;
                CameraState[] due;
                lock (_stateGate)
                {
                    // Earliest due first, even when a slow or offline source has occupied both workers.
                    due = _states.Values.Where(state => !state.Busy && state.NextDue <= now)
                        .OrderBy(state => state.NextDue).Take(2 - running.Count).ToArray();
                    foreach (CameraState state in due) state.Busy = true;
                }
                foreach (CameraState state in due) running.Add(SampleScheduledAsync(state, now));
                await Task.Delay(cameras.Count == 0 ? 750 : 150, lifetime.Token).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (lifetime.IsCancellationRequested) { }
        finally
        {
            _lifetime.Cancel();
            await Task.WhenAll(running).ConfigureAwait(false);
        }
    }

    // Called with _stateGate held. Restoring/adding/removing placements discards their old votes and image.
    private void SynchronizeCameras(CameraState[] states, long now)
    {
        for (int i = 0; i < states.Length; i++)
        {
            CameraState state = states[i];
            if (state.NextDue == 0)
                state.NextDue = now + (long)i * Math.Min(2000, IntervalMs(state.Configuration)) / states.Length;
        }
        _states.Clear();
        foreach (var state in states) _states.Add(state.Configuration.Id, state);
    }

    private async Task SampleScheduledAsync(CameraState state, long startedAt)
    {
        try
        {
            var changes = await WithObservationAsync(state.Configuration,
                observation => UpdateSample(state, startedAt, observation), CancellationToken.None).ConfigureAwait(false);
            if (changes is null) return;
            foreach (var change in changes)
            {
                // Keep chronological order and bounded memory when the history store is temporarily unavailable.
                int delay = 1000;
                while (true)
                {
                    try
                    {
                        _recordHistory!(change);
                        break;
                    }
                    catch (Exception ex) when (ex is not OutOfMemoryException)
                    {
                        System.Diagnostics.Trace.TraceError("Parking history write failed ({0}). Retrying.", ex.GetType().Name);
                        try { await Task.Delay(delay, _lifetime.Token).ConfigureAwait(false); }
                        catch (OperationCanceledException) when (_lifetime.IsCancellationRequested) { return; }
                        delay = Math.Min(30_000, delay * 2);
                    }
                }
            }
        }
        finally { lock (_stateGate) state.Busy = false; }
    }

    private List<ParkingHistoryObservation>? UpdateSample(CameraState state, long startedAt, Observation? observation)
    {
        ParkingCamera camera = state.Configuration;
        List<Confirmation>? confirmations = null;
        void Confirm(ParkingSpot spot, string value, DateTime first, ParkingBox? box) =>
            (confirmations ??= []).Add(new(spot, value, first, box));
        lock (_stateGate)
        {
            if (!_states.TryGetValue(camera.Id, out CameraState? current) || !ReferenceEquals(state, current))
                return null;
            // A slow check starts one fresh cycle when its worker is available;
            // it never queues missed cycles or adds a further interval of idle time.
            long interval = IntervalMs(camera);
            long completedAt = Environment.TickCount64;
            long scheduledFor = state.NextDue;
            state.NextDue = NextSampleDue(startedAt, completedAt, interval);
            if (observation is null || observation.Sample.Status != "ok" || observation.Sample.CapturedAtUtc is not DateTime captured)
            {
                if (observation is null) state.NextDue = completedAt + camera.ReconnectDelaySec * 1000L;
                MarkUnknown(state, "unavailable");
                return null;
            }
            bool repeated = IsRepeatedObservation(observation.SourceSession, observation.SourceSequence,
                state.SourceSession, state.SourceSequence, observation.Fingerprint, state.LastFingerprint);
            long validFor = ResultLifetimeMs(interval, state.NextDue - scheduledFor, DateTime.UtcNow - captured);
            if (repeated || validFor <= 0)
            {
                MarkUnknown(state, "stale");
                return null;
            }
            if (observation.SourceSession != state.SourceSession || completedAt >= state.ValidUntil ||
                captured < state.Sample.CapturedAtUtc)
                state.Occupancy.Reset();
            state.ValidUntil = completedAt + validFor;
            state.SourceSession = observation.SourceSession;
            state.SourceSequence = observation.SourceSequence;
            state.LastFingerprint = observation.Fingerprint;
            state.Sample = observation.Sample with
            {
                Spots = state.DisplayStates(state.Occupancy.Observe(camera.Spots, observation.Sample.Boxes, captured,
                    _recordHistory is null ? null : Confirm))
            };
        }
        if (confirmations is null) return null;
        var changes = new List<ParkingHistoryObservation>(confirmations.Count);
        var crops = new Dictionary<ParkingBox, byte[]?>();
        foreach (var confirmation in confirmations)
        {
            byte[]? jpeg = null;
            if (confirmation.Box is { } box && observation.EvidenceFrame is { } frame && !crops.TryGetValue(box, out jpeg))
                crops[box] = jpeg = CropVehicle(frame, box);
            changes.Add(new(camera.Id, camera.Name, confirmation.Spot.Id, confirmation.Spot.Name,
                confirmation.State, confirmation.FirstObserved, observation.Sample.CapturedAtUtc!.Value, jpeg, camera.TargetType));
        }
        return changes;
    }

    private static long IntervalMs(ParkingCamera camera) => Math.Max(1L, camera.IntervalSeconds) * 1000;

    internal static long NextSampleDue(long startedAt, long completedAt, long intervalMs) =>
        Math.Max(startedAt + intervalMs, completedAt);

    internal static bool IsRepeatedObservation(
        long session,
        long sequence,
        long previousSession,
        long previousSequence,
        byte[]? fingerprint,
        byte[]? previousFingerprint) => session != 0
            ? session == previousSession && sequence <= previousSequence
            : previousFingerprint is not null && fingerprint.AsSpan().SequenceEqual(previousFingerprint);

    internal static long ResultLifetimeMs(long intervalMs, long observedCycleMs, TimeSpan imageAge)
    {
        // A scheduled cycle includes waiting for a worker, acquiring a frame and running its model.
        // Give the next cycle time to finish, but never extend an old image indefinitely after a stall.
        long maxAgeMs = Math.Max(60_000, intervalMs * 2);
        long windowMs = Math.Clamp(observedCycleMs * 2, Math.Max(3_000, intervalMs * 2), maxAgeMs);
        return Math.Min(windowMs, maxAgeMs - (long)Math.Max(0, imageAge.TotalMilliseconds));
    }

    private static ParkingSpotState[] UnknownSpots(ParkingCamera camera) =>
        camera.Spots.Select(spot => new ParkingSpotState(spot.Id, "unknown")).ToArray();

    private static void MarkUnknown(CameraState state, string status)
    {
        state.Occupancy.Reset();
        if (state.Sample.Status == status) return;
        state.Sample = state.Sample with { Status = status, Boxes = [], Spots = state.DisplayStates(UnknownSpots(state.Configuration)) };
    }

    private async Task<T> WithObservationAsync<T>(ParkingCamera camera, Func<Observation?, T> consume,
        CancellationToken cancellationToken)
    {
        var key = DetectorKey(camera);
        var input = new Input(ParkingSource.From(camera), key.Model, key.InputSize, camera.Confidence, camera.TargetType);
        SharedRead read;
        lock (_inFlight)
        {
            if (_lifetime.IsCancellationRequested || Volatile.Read(ref _disposed) != 0)
                return consume(null);
            if (!_inFlight.TryGetValue(input, out read!))
            {
                read = new(Task.Run(async () =>
                {
                    try { return await CaptureAsync(input, _lifetime.Token).ConfigureAwait(false); }
                    catch (Exception) { return null; } // Native camera errors can contain private source addresses.
                    finally { lock (_inFlight) _inFlight.Remove(input); }
                }));
                _inFlight.Add(input, read);
            }
            read.Readers++;
        }
        try { return consume(await read.Task.WaitAsync(cancellationToken).ConfigureAwait(false)); }
        finally
        {
            // Even a disconnected editor owns its share until the native read finishes.
            Observation? result = await read.Task.ConfigureAwait(false);
            lock (_inFlight)
                if (--read.Readers == 0) result?.EvidenceFrame?.Dispose();
        }
    }

    private async Task<Observation?> CaptureAsync(Input input, CancellationToken cancellationToken)
    {
        if (input.Source.Address.Length == 0 || !_canProcess()) return null;
        ParkingSourceFrame? raw = await _frames.ReadAsync(input.Source).ConfigureAwait(false);
        if (raw is null) return null;
        using Mat frame = raw.Image;
        if (frame.IsEmpty || frame.Depth != DepthType.Cv8U || frame.NumberOfChannels != 3) return null;
        DateTime captured = raw.CapturedUtc;
        bool freshAtCapture = DateTime.UtcNow - captured < TimeSpan.FromSeconds(3);
        long sequence = Interlocked.Increment(ref _sequence);
        cancellationToken.ThrowIfCancellationRequested();
        byte[] jpeg = PreviewJpeg(frame);
        IReadOnlyList<ParkingBox> boxes;
        try
        {
            var key = (input.Model, input.InputSize);
            boxes = await _detectors.RunAsync(key, () => new OnnxVehicleDetector(input.Model, input.InputSize),
                DetectorKeys(_getCameras()), detector =>
            {
                cancellationToken.ThrowIfCancellationRequested();
                var options = new VehicleColorSettings { VehicleDetectionConfidence = input.Confidence };
                return (IReadOnlyList<ParkingBox>)detector.Detect(frame, options, input.TargetType).Select(vehicle => new ParkingBox(
                    (double)vehicle.Bounds.X / frame.Width, (double)vehicle.Bounds.Y / frame.Height,
                    (double)vehicle.Bounds.Width / frame.Width, (double)vehicle.Bounds.Height / frame.Height,
                    vehicle.ClassId, vehicle.Score)).ToArray();
            }, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception) when (!cancellationToken.IsCancellationRequested)
        {
            // Source geometry remains usable in the unsaved point editor if the detector fails.
            return new(new(captured, null, "unavailable", [], [], jpeg) { FrameId = sequence }, null, 0, 0);
        }
        return new(new(captured, captured, "ok", boxes, [], jpeg) { FrameId = sequence },
            raw.Session == 0 ? Fingerprint(frame) : null, raw.Session, raw.Sequence,
            _recordHistory is not null && boxes.Count > 0 ? new Mat(frame, new Rectangle(Point.Empty, frame.Size)) : null)
        { FreshAtCapture = freshAtCapture };
    }

    internal static byte[]? CropVehicle(Mat frame, ParkingBox box)
    {
        int left = Math.Clamp((int)Math.Round(box.X * frame.Width), 0, frame.Width);
        int top = Math.Clamp((int)Math.Round(box.Y * frame.Height), 0, frame.Height);
        int right = Math.Clamp((int)Math.Round((box.X + box.Width) * frame.Width), 0, frame.Width);
        int bottom = Math.Clamp((int)Math.Round((box.Y + box.Height) * frame.Height), 0, frame.Height);
        if (left >= right || top >= bottom) return null;
        try
        {
            using var region = new Mat(frame, Rectangle.FromLTRB(left, top, right, bottom));
            return CvInvoke.Imencode(".jpg", region, new KeyValuePair<ImwriteFlags, int>(ImwriteFlags.JpegQuality, 85));
        }
        catch (Emgu.CV.Util.CvException)
        {
            // A JPEG encoder failure must not stop occupancy monitoring.
            System.Diagnostics.Trace.TraceError("Parking vehicle image encoding failed.");
            return null;
        }
    }

    private static (string Model, int InputSize) DetectorKey(ParkingCamera camera) =>
        (Path.ChangeExtension(Path.GetFileName(camera.Model), ".onnx").ToLowerInvariant(),
            camera.InputSize == 0 ? VehicleModelCatalog.DefaultInputSize(camera.Model) : camera.InputSize);

    private static IReadOnlySet<(string Model, int InputSize)> DetectorKeys(IReadOnlyList<ParkingCamera> cameras) =>
        cameras.Where(camera => camera.Enabled && !string.IsNullOrWhiteSpace(camera.Model)).Select(DetectorKey).ToHashSet();

    internal static byte[] PreviewJpeg(Mat frame, int maxWidth = 1280, int maxHeight = 720, int quality = 78)
    {
        double scale = Math.Min(1, Math.Min((double)maxWidth / frame.Width, (double)maxHeight / frame.Height));
        using var reduced = new Mat();
        if (scale < 1)
            CvInvoke.Resize(frame, reduced, new Size(Math.Max(1, (int)Math.Round(frame.Width * scale)),
                Math.Max(1, (int)Math.Round(frame.Height * scale))), 0, 0, Inter.Area);
        return CvInvoke.Imencode(".jpg", scale < 1 ? reduced : frame,
            new KeyValuePair<ImwriteFlags, int>(ImwriteFlags.JpegQuality, quality));
    }

    // Compare the actual source pixels, including subtle changes lost in the preview JPEG.
    private static unsafe byte[] Fingerprint(Mat frame)
    {
        int widthBytes = checked(frame.Width * 3);
        byte* first = (byte*)frame.DataPointer;
        if (frame.Step == widthBytes)
            return SHA256.HashData(new ReadOnlySpan<byte>(first, checked(widthBytes * frame.Height)));
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        for (int y = 0; y < frame.Height; y++)
            hash.AppendData(new ReadOnlySpan<byte>(first + y * frame.Step, widthBytes));
        return hash.GetHashAndReset();
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        _lifetime.Cancel();
        _detectors.Dispose();
        lock (_stateGate) _states.Clear();
    }
}
