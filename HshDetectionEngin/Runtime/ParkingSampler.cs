using System.Drawing;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using Emgu.CV;
using Emgu.CV.CvEnum;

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
        Mat? EvidenceFrame = null);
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
    private readonly object _modelGate = new();
    private readonly Dictionary<(string Model, int InputSize), OnnxVehicleDetector> _detectors = [];
    private long _sequence;
    private int _previewActive;
    private int _disposed;

    public ParkingSampler(Func<IReadOnlyList<ParkingCamera>> getCameras,
        Func<string, CameraRuntime?> findSharedCamera, Func<bool> canProcess,
        Action<ParkingHistoryObservation>? recordHistory = null,
        Func<ParkingCamera, IReadOnlyDictionary<string, ParkingSpotState>>? readCheckpoints = null,
        Func<string, string, CameraRuntime?>? findRunningCamera = null)
    {
        _getCameras = getCameras;
        _canProcess = canProcess;
        _recordHistory = recordHistory;
        _readCheckpoints = readCheckpoints;
        _frames = new(findSharedCamera, _lifetime.Token, findRunningCamera);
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
        try { return await GetImageAsync().WaitAsync(TimeSpan.FromSeconds(10), cancellationToken).ConfigureAwait(false); }
        catch (TimeoutException) { return null; }
    }

    public async Task RunAsync(CancellationToken cancellationToken)
    {
        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _lifetime.Token);
        var running = new List<Task>(2);
        IReadOnlyList<ParkingCamera>? configured = null;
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
                if (!ReferenceEquals(configured, cameras))
                {
                    lock (_modelGate) ReleaseUnusedDetectors(cameras);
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
                    try { _recordHistory!(change); break; }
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
            if (!_states.TryGetValue(camera.Id, out CameraState? current) || !ReferenceEquals(state, current)) return null;
            // Drop missed cycles after slow I/O instead of immediately replaying them.
            long interval = IntervalMs(camera);
            long completedAt = Environment.TickCount64;
            long scheduledFor = state.NextDue;
            long elapsed = completedAt - startedAt;
            state.NextDue = startedAt + (elapsed / interval + 1) * interval;
            if (observation is null || observation.Sample.Status != "ok" || observation.Sample.CapturedAtUtc is not DateTime captured)
            {
                if (observation is null) state.NextDue = completedAt + camera.ReconnectDelaySec * 1000L;
                MarkUnknown(state, "unavailable");
                return null;
            }
            bool repeated = observation.SourceSession != 0
                ? observation.SourceSession == state.SourceSession && observation.SourceSequence <= state.SourceSequence
                : state.LastFingerprint is not null && observation.Fingerprint.AsSpan().SequenceEqual(state.LastFingerprint);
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
        long sequence = Interlocked.Increment(ref _sequence);
        cancellationToken.ThrowIfCancellationRequested();
        byte[] jpeg = PreviewJpeg(frame);
        IReadOnlyList<ParkingBox> boxes;
        try
        {
            lock (_modelGate)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var key = (input.Model, input.InputSize);
                if (!_detectors.TryGetValue(key, out var detector))
                {
                    // Keep the installed models in use by saved cameras and at most one extra draft model.
                    ReleaseUnusedDetectors(_getCameras());
                    detector = new OnnxVehicleDetector(input.Model, input.InputSize);
                    _detectors.Add(key, detector);
                }
                var options = new VehicleColorSettings { VehicleDetectionConfidence = input.Confidence };
                boxes = detector.Detect(frame, options, input.TargetType).Select(vehicle => new ParkingBox(
                    (double)vehicle.Bounds.X / frame.Width, (double)vehicle.Bounds.Y / frame.Height,
                    (double)vehicle.Bounds.Width / frame.Width, (double)vehicle.Bounds.Height / frame.Height,
                    vehicle.ClassId, vehicle.Score)).ToArray();
            }
        }
        catch (Exception) when (!cancellationToken.IsCancellationRequested)
        {
            // Source geometry remains usable in the unsaved point editor if the detector fails.
            return new(new(captured, null, "unavailable", [], [], jpeg) { FrameId = sequence }, null, 0, 0);
        }
        return new(new(captured, captured, "ok", boxes, [], jpeg) { FrameId = sequence },
            raw.Session == 0 ? Fingerprint(frame) : null, raw.Session, raw.Sequence,
            _recordHistory is not null && boxes.Count > 0 ? new Mat(frame, new Rectangle(Point.Empty, frame.Size)) : null);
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

    // Called with _modelGate held so a session cannot be disposed during inference.
    private void ReleaseUnusedDetectors(IReadOnlyList<ParkingCamera> cameras)
    {
        var retained = cameras.Where(camera => camera.Enabled && !string.IsNullOrWhiteSpace(camera.Model))
            .Select(DetectorKey).ToHashSet();
        foreach (var key in _detectors.Keys.ToArray())
        {
            if (retained.Contains(key)) continue;
            _detectors[key].Dispose();
            _detectors.Remove(key);
        }
    }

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
        lock (_modelGate)
        {
            ReleaseUnusedDetectors([]);
        }
        lock (_stateGate) _states.Clear();
    }
}
