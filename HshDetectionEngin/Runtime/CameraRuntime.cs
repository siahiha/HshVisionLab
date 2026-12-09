using Emgu.CV;
using Emgu.CV.CvEnum;
using Emgu.CV.Structure;
using Emgu.CV.Util;
using HshDetectionEngin.Capture;
using HshDetectionEngin.Detection;
using HshDetectionEngin.Licensing;
using System.Diagnostics;
using System.Drawing.Drawing2D;
using System.Text;
using System.Text.Json;
using System.Drawing.Imaging;

namespace HshDetectionEngin;

/// <summary>Independent processing service for one camera. No state is shared with another camera.</summary>
public class CameraRuntime : IDisposable
{
    private const float OverlayReferenceWidth = 850f;
    private const float OverlayReferenceHeight = 480f;
    private const float OverlayFontSize = 17f;

    public CameraSettings Settings { get; }
    public string TrackingSessionId { get; private set; } = Guid.NewGuid().ToString("N");
    public IFrameSource FrameSource { get; }
    private readonly CameraPipelineCoordinator _pipelineCoordinator;
    private TrackingCompletionWorker? _completionWorker;
    private readonly bool _enableTrackingCompletion;
    private sealed record FrameStamp(long Sequence, DateTime ReceivedAtUtc, long CompletionGeneration);
    private readonly System.Runtime.CompilerServices.ConditionalWeakTable<Mat, FrameStamp> _frameStamps = new();
    private long _receivedFrameSequence;
    private static long _nextCaptureSession;
    private long _captureSession = Interlocked.Increment(ref _nextCaptureSession);
    public IReadOnlyList<SampleBufferStatus> CompletionBufferStatus => _completionWorker?.Status ?? [];
    public IReadOnlyList<SampleBufferEntry> CompletionBufferEntries => _completionWorker?.Entries ?? [];
    private readonly Dictionary<string, MotionDetector> _motionDetectors = new();
    private CancellationTokenSource? _cts;
    private Thread? _thread;
    private Thread? _previewThread;
    private readonly object _previewFrameGate = new();
    private readonly AutoResetEvent _previewFrameReady = new(false);
    private int _disposed;
    private Mat? _latestPreviewFrame;
    private Mat? _sparePreviewFrame;
    private Mat? _secondSparePreviewFrame;
    private long _latestPreviewReceivedTimestamp;
    private long _latestPreviewSequence;
    private sealed record PreviewConfiguration(Size MaxSize, bool Enabled, int MaxFps);
    private PreviewConfiguration _previewConfiguration = new(new Size(1280, 720), true, PreviewFps);
    private PreviewFrameTiming _previewTiming = new(0, 0, 0);
    private readonly object _rawFrameGate = new();
    private Bitmap? _latestRawFrame;
    private long _latestRawFrameSequence;
    private volatile bool _running;
    private volatile bool _motionActive;
    private long _motionActiveUntilTicks;
    private long _nextPreviewTicks;
    private readonly Stopwatch _stats = Stopwatch.StartNew();
    private long _processed;
    private double _fps;
    private double _lastInferenceMs;
    private Size _lastFrameSize = Size.Empty;
    private readonly object _overlayGate = new();
    private readonly Dictionary<AnalysisKind, PlateOverlayInfo> _plateOverlay = new();
    private readonly Dictionary<AnalysisKind, AnalysisOverlayInfo> _analysisOverlay = new();
    private readonly ProcessingHistoryCooldown _historyCooldown = new();
    private readonly object _historyGate = new();
    private readonly List<HistoryItem> _history = [];
    private readonly object _analysisHistoryGate = new();
    private readonly List<AnalysisHistoryItem> _analysisHistory = [];
    private readonly object _renderGate = new();
    private IReadOnlyList<AnalysisDetection> _lastAnalysisDetections = [];
    private IReadOnlyList<ProcessingOverlay> _lastProcessingOverlays = [];
    private DateTime _lastProcessingOverlaysUpdatedUtc = DateTime.MinValue;

    public IFrameRenderer? Renderer { get; set; }
    public LicenseValidationResult License { get; }
    public ProcessingRegistry ProcessingModules => _pipelineCoordinator.Registry;

    /// <summary>The subscriber owns and must dispose the delivered bitmap.</summary>
    public event Action<CameraRuntime, Bitmap>? FrameReady;
    public event Action<CameraRuntime, HistoryItem>? PlateDetected;
    public event Action<CameraRuntime, AnalysisHistoryItem>? AnalysisDetected;
    public event Action<CameraRuntime, IReadOnlyList<AnalysisDetection>>? PipelineResultsReady;
    public event Action<CameraRuntime, IReadOnlyList<AnalysisDetection>, Mat, DateTime, long>? FrameResultsReady;
    /// <summary>The source frame is borrowed until this callback returns. Time and sequence belong to that frame.</summary>
    public event Action<CameraRuntime, IReadOnlyList<AnalysisDetection>, Mat, DateTime, long>? RejectedPlateResultsReady;
    public event Action<CameraRuntime, string, bool>? StatusChanged;
    public event Action<CameraRuntime>? StatsChanged;

    public bool IsRunning => _running;
    public override string ToString() => Settings.Name;
    public double ProcessingFps => _fps;
    public double LastInferenceMs => Volatile.Read(ref _lastInferenceMs);
    public Size LastFrameSize => _lastFrameSize;
    public long DroppedFrames => FrameSource.DroppedFrames;
    /// <summary>Timing for the bitmap currently being delivered by FrameReady.</summary>
    public PreviewFrameTiming PreviewTiming => Volatile.Read(ref _previewTiming);
    public int ConfiguredRoiCount => Settings.Rois.Count(roi => roi.Enabled);
    public int ConfiguredTaskCount => Settings.Rois
        .Where(roi => roi.Enabled)
        .SelectMany(roi => roi.Processing ?? [])
        .Count(item => item.Enabled);
    public int ActivePipelineCount => _pipelineCoordinator.ActivePipelineCount;
    public IReadOnlyList<HistoryItem> History { get { lock (_historyGate) return _history.ToArray(); } }
    public IReadOnlyList<AnalysisHistoryItem> AnalysisHistory { get { lock (_analysisHistoryGate) return _analysisHistory.ToArray(); } }
    public IReadOnlyList<HistoryItem> ArchivedHistory => CameraHistoryArchive.LoadPlate(Settings.Id);
    public IReadOnlyList<AnalysisHistoryItem> ArchivedAnalysisHistory => CameraHistoryArchive.LoadAnalysis(Settings.Id);

    public void ClearDetectionHistory(DateTime? fromUtc = null, DateTime? toUtc = null)
    {
        // Do not recreate deleted history from observations still waiting for completion.
        _completionWorker?.Invalidate();
        DateTime? from = fromUtc?.ToUniversalTime();
        DateTime? to = toUtc?.ToUniversalTime();

        lock (_historyGate)
        {
            foreach (HistoryItem item in _history.Where(item => IsInRange(item.Timestamp, from, to)).ToArray())
                item.Crop.Dispose();
            _history.RemoveAll(item => IsInRange(item.Timestamp, from, to));
        }

        lock (_analysisHistoryGate)
        {
            foreach (AnalysisHistoryItem item in _analysisHistory.Where(item => IsInRange(item.Timestamp, from, to)).ToArray())
                item.Crop.Dispose();
            _analysisHistory.RemoveAll(item => IsInRange(item.Timestamp, from, to));
        }

        _historyCooldown.Clear(from, to);

        CameraHistoryArchive.Remove(Settings.Id, from, to);
    }

    private static bool IsInRange(DateTime timestamp, DateTime? fromUtc, DateTime? toUtc)
    {
        DateTime utc = timestamp.ToUniversalTime();
        return (!fromUtc.HasValue || utc >= fromUtc.Value) && (!toUtc.HasValue || utc <= toUtc.Value);
    }

    /// <summary>
    /// Returns the raw source frame captured for the latest detection pass.
    /// This is separate from FrameReady, which may contain ROI and detection
    /// drawings for the live preview.
    /// </summary>
    public Bitmap? TryGetLatestRawFrame(out long sequence)
    {
        lock (_rawFrameGate)
        {
            sequence = _latestRawFrameSequence;
            return _latestRawFrame is null ? null : new Bitmap(_latestRawFrame);
        }
    }

    private const int PreviewFps = 15;

    /// <summary>
    /// Monotonic timestamps for local receive-to-render/display measurements.
    /// These do not include buffering inside the camera or its RTSP decoder.
    /// </summary>
    public sealed record PreviewFrameTiming(long ReceivedTimestamp, long ReadyTimestamp, long Sequence)
    {
        public double ReceiveToReadyMs => ReceivedTimestamp > 0 && ReadyTimestamp >= ReceivedTimestamp
            ? (ReadyTimestamp - ReceivedTimestamp) * 1000.0 / Stopwatch.Frequency
            : 0;
    }

    /// <summary>
    /// Sets preview demand without accessing host controls. A hidden preview does
    /// no frame copying or rendering. The built-in renderer fits the requested
    /// size, bounded by the existing 1280x720 ceiling. Detection keeps source resolution.
    /// Hosts that do not configure demand retain the previous preview defaults.
    /// </summary>
    public void ConfigurePreview(Size maxSize, bool enabled = true, int maxFps = PreviewFps)
    {
        var size = new Size(
            maxSize.Width > 0 ? Math.Min(maxSize.Width, 1280) : 1280,
            maxSize.Height > 0 ? Math.Min(maxSize.Height, 720) : 720);
        lock (_previewFrameGate)
        {
            if (Volatile.Read(ref _disposed) != 0) return;
            PreviewConfiguration previous = _previewConfiguration;
            int fps = Math.Clamp(maxFps, 1, PreviewFps);
            if (previous.MaxSize == size && previous.Enabled == enabled && previous.MaxFps == fps) return;
            Volatile.Write(ref _previewConfiguration, new PreviewConfiguration(size, enabled, fps));
            // Resuming should accept the next fresh frame immediately.
            if (enabled && (!previous.Enabled || previous.MaxFps != fps)) _nextPreviewTicks = 0;
            if (!enabled) DrainPreviewFramesLocked();
            _previewFrameReady.Set();
        }
    }

    private bool HasPreviewDemand => Volatile.Read(ref _disposed) == 0 && _running && Volatile.Read(ref _previewConfiguration).Enabled && FrameReady is not null;

    private int DetectionOverlayHoldMs => Math.Max(0, Settings.DetectionOverlayHoldMs);

    private bool IsOverlayActive(DateTime updatedUtc, DateTime now)
        => (now - updatedUtc).TotalMilliseconds <= DetectionOverlayHoldMs;

    internal sealed record RuntimeRoi(
        string Id,
        string Name,
        PointF[] Polygon,
        Rectangle Bounds,
        bool Enabled,
        string ProcessingMode);
    private sealed record PlateOverlayInfo(string Key, AnalysisDetection Detection, string Text, float Confidence, DateTime UpdatedUtc, Bitmap? Crop, bool Accepted);
    private sealed record AnalysisOverlayInfo(string Key, AnalysisDetection Detection, DateTime UpdatedUtc);
    public sealed record HistoryItem(Bitmap Crop, string Text, float Confidence, DateTime Timestamp, string OwnerKey)
    {
        /// <summary>Borrowed only during the event callback. Never retained in history.</summary>
        public Bitmap? SourceFrame { get; init; }
        public AnalysisDetection? Detection { get; init; }
    }
    public sealed record AnalysisHistoryItem(Bitmap Crop, AnalysisDetection Detection, DateTime Timestamp)
    {
        public Bitmap? SourceFrame { get; init; }
    }
    public sealed record LiveOverlayPoint(double X, double Y);
    public sealed record LiveOverlayRect(int X, int Y, int Width, int Height);
    public sealed record LiveOverlayRoi(string Id, string Name, bool Enabled, IReadOnlyList<LiveOverlayPoint> Points);
    public sealed record LiveOverlayDetection(
        string Kind,
        string Label,
        string? Text,
        float Confidence,
        LiveOverlayRect Bounds,
        int? TrackId,
        bool Accepted);
    public sealed record LiveOverlayPrimitive(
        string Kind,
        IReadOnlyList<LiveOverlayPoint> Points,
        LiveOverlayRect Bounds,
        int Radius,
        int Red,
        int Green,
        int Blue,
        int Thickness,
        bool Filled);
    public sealed record LiveOverlaySnapshot(
        int Width,
        int Height,
        IReadOnlyList<LiveOverlayRoi> Rois,
        IReadOnlyList<LiveOverlayRoi> MotionRois,
        IReadOnlyList<LiveOverlayDetection> Detections,
        IReadOnlyList<LiveOverlayPrimitive> ProcessingOverlays,
        DateTime UpdatedUtc);

    public CameraRuntime(
        CameraSettings settings,
        IFrameSource? frameSource = null,
        ProcessingRegistry? processingRegistry = null,
        LicenseValidationResult? license = null,
        bool enableTrackingCompletion = false)
    {
        Settings = settings;
        _enableTrackingCompletion = enableTrackingCompletion;
        License = license ?? LicenseValidator.Load(Path.Combine(AppContext.BaseDirectory, "license.hshlic"));
        FrameSource = frameSource ?? new FrameSource();
        _pipelineCoordinator = new CameraPipelineCoordinator(
            Settings,
            processingRegistry ?? new ProcessingRegistry(),
            (message, isError) => StatusChanged?.Invoke(this, message, isError),
            value => Volatile.Write(ref _lastInferenceMs, value));
        AttachFrameSource(FrameSource);
        Settings.EnsureProcessingDefaults();
        if (Settings.Enabled) RebuildRoiPipelines();
    }

    private void AttachFrameSource(IFrameSource source)
    {
        source.StateChanged += FrameSource_StateChanged;
        source.ErrorOccurred += FrameSource_ErrorOccurred;
        source.FrameAvailable += FrameSource_FrameAvailable;
    }

    private void FrameSource_StateChanged(string state)
    {
        Interlocked.Exchange(ref _captureSession, Interlocked.Increment(ref _nextCaptureSession));
        _pipelineCoordinator.ResetMotion();
        _completionWorker?.Invalidate();
        StatusChanged?.Invoke(this, state, false);
    }
    private void FrameSource_ErrorOccurred(Exception error) => StatusChanged?.Invoke(this, error.Message, true);

    // Called on the source callback while the Mat is borrowed, after the runtime has stamped it.
    internal (long Session, long Sequence, DateTime CapturedUtc)? GetCaptureStamp(Mat frame) =>
        _frameStamps.TryGetValue(frame, out FrameStamp? stamp)
            ? (Interlocked.Read(ref _captureSession), stamp.Sequence, stamp.ReceivedAtUtc)
            : null;

    private void FrameSource_FrameAvailable(Mat frame)
    {
        long receivedTimestamp = Stopwatch.GetTimestamp();
        long sequence = Interlocked.Increment(ref _receivedFrameSequence);
        _frameStamps.Remove(frame);
        _frameStamps.Add(frame, new FrameStamp(sequence, DateTime.UtcNow, _completionWorker?.Generation ?? 0));
        if (!_running || frame.IsEmpty)
        {
            return;
        }

        _lastFrameSize = frame.Size;

        if (!HasPreviewDemand) return;

        // The source raises FrameAvailable on its RTSP reader thread. Keep
        // that thread free from resize/bitmap/UI work: publish only the newest
        // preview frame and let the dedicated preview worker render it.
        lock (_previewFrameGate)
        {
            if (!HasPreviewDemand || receivedTimestamp < _nextPreviewTicks) return;
            long interval = Math.Max(1, Stopwatch.Frequency / _previewConfiguration.MaxFps);
            // Keep the deadline anchored. Resetting it to now + interval makes a
            // 30 FPS source settle at 10 FPS whenever callbacks arrive just early.
            _nextPreviewTicks = _nextPreviewTicks <= 0
                ? receivedTimestamp + interval
                : _nextPreviewTicks + ((receivedTimestamp - _nextPreviewTicks) / interval + 1) * interval;

            // At most two source-sized Mats exist across the worker, pending
            // slot and retained spares. CopyTo reuses native storage, including
            // when a slow renderer requires the pending frame to be replaced.
            Mat? previewFrame = _latestPreviewFrame;
            if (previewFrame is null)
            {
                previewFrame = _sparePreviewFrame ?? new Mat();
                _sparePreviewFrame = _secondSparePreviewFrame;
                _secondSparePreviewFrame = null;
            }
            try
            {
                frame.CopyTo(previewFrame);
                _latestPreviewFrame = previewFrame;
                _latestPreviewReceivedTimestamp = receivedTimestamp;
                _latestPreviewSequence = sequence;
            }
            catch
            {
                _latestPreviewFrame = null;
                previewFrame.Dispose();
                throw;
            }
        }
        _previewFrameReady.Set();
    }

    /// <summary>
    /// Returns only the lightweight geometry/state needed to draw the current
    /// overlays over a raw MediaMTX browser stream. The video itself never
    /// passes through the processing renderer or the custom WebRTC encoder.
    /// </summary>
    public LiveOverlaySnapshot GetLiveOverlaySnapshot()
    {
        Size size = _lastFrameSize;
        DateTime now = DateTime.UtcNow;
        IReadOnlyList<LiveOverlayRoi> rois = [];
        IReadOnlyList<LiveOverlayRoi> motionRois = [];
        if (Settings.DrawBoxes && size.Width > 0 && size.Height > 0)
        {
            List<RuntimeRoi> detectionRois = GetNamedRois(size);
            rois = detectionRois.Select(roi => ToLiveOverlayRoi(roi, size)).ToArray();
            motionRois = GetMotionRois(size, detectionRois)
                .Select(roi => ToLiveOverlayRoi(roi, size))
                .ToArray();
        }

        lock (_overlayGate)
        {
            var detections = new List<LiveOverlayDetection>();
            if (Settings.DrawBoxes)
            {
                foreach (PlateOverlayInfo overlay in _plateOverlay.Values)
                {
                    if (!IsOverlayActive(overlay.UpdatedUtc, now)) continue;
                    detections.Add(ToLiveOverlayDetection(
                        overlay.Detection,
                        overlay.Accepted,
                        overlay.Text));
                }

                foreach (AnalysisOverlayInfo overlay in _analysisOverlay.Values)
                {
                    if (!IsOverlayActive(overlay.UpdatedUtc, now)) continue;
                    detections.Add(ToLiveOverlayDetection(
                        overlay.Detection,
                        IsDetectionAcceptedForOverlay(overlay.Detection),
                        null));
                }
            }

            IReadOnlyList<LiveOverlayPrimitive> processingOverlays =
                Settings.DrawBoxes && IsOverlayActive(_lastProcessingOverlaysUpdatedUtc, now)
                    ? _lastProcessingOverlays.Select(ToLiveOverlayPrimitive).ToArray()
                    : [];

            return new LiveOverlaySnapshot(
                size.Width,
                size.Height,
                rois,
                motionRois,
                detections,
                processingOverlays,
                now);
        }
    }

    private static LiveOverlayRoi ToLiveOverlayRoi(RuntimeRoi roi, Size size)
        => new(
            roi.Id,
            roi.Name,
            roi.Enabled,
            roi.Polygon.Select(point => new LiveOverlayPoint(
                point.X / Math.Max(1, size.Width - 1),
                point.Y / Math.Max(1, size.Height - 1))).ToArray());

    private static LiveOverlayDetection ToLiveOverlayDetection(
        AnalysisDetection detection,
        bool accepted,
        string? text)
        => new(
            detection.Kind.ToString(),
            detection.Label,
            text,
            detection.Confidence,
            new LiveOverlayRect(
                detection.Bounds.X,
                detection.Bounds.Y,
                detection.Bounds.Width,
                detection.Bounds.Height),
            detection.TrackId,
            accepted);

    private static LiveOverlayPrimitive ToLiveOverlayPrimitive(ProcessingOverlay overlay)
    {
        Color color = overlay.Color.IsEmpty ? Color.Lime : overlay.Color;
        return new LiveOverlayPrimitive(
            overlay.Kind.ToString(),
            overlay.Points.Select(point => new LiveOverlayPoint(point.X, point.Y)).ToArray(),
            new LiveOverlayRect(
                overlay.Bounds.X,
                overlay.Bounds.Y,
                overlay.Bounds.Width,
                overlay.Bounds.Height),
            overlay.Radius,
            color.R,
            color.G,
            color.B,
            Math.Max(1, overlay.Thickness),
            overlay.Filled);
    }

    /// <summary>Registers or replaces a processing capability for this camera.</summary>
    public void RegisterProcessingModule(IProcessingModule module)
    {
        _pipelineCoordinator.Registry.Register(module);
        RebuildRoiPipelines();
    }

    /// <summary>
    /// Compatibility adapter for older hosts. New integrations should register
    /// an IProcessingModule directly so every capability follows the same path.
    /// </summary>
    [Obsolete("RegisterProcessingModule should be used for new processing capabilities.")]
    public void ConfigureExternalPipelines(Func<string, CameraProcessingSettings, IEnumerable<IProcessingPipeline>>? factory)
    {
        if (factory is null)
        {
            _pipelineCoordinator.Registry.Remove(ProcessingType.Face);
        }
        else
        {
            RegisterProcessingModule(new ProcessingModuleRegistration(
                ProcessingType.Face,
                "Face detection",
                AnalysisKind.Face,
                (context, item) => factory(context.TargetName, item)));
        }

        RebuildRoiPipelines();
    }

    private void RebuildRoiPipelines()
    {
        _pipelineCoordinator.Rebuild();
        TrackingSessionId = Guid.NewGuid().ToString("N");
    }

    public void UpdateFromSettings()
    {
        bool restart = IsRunning;
        if (restart) Stop();
        Settings.EnsureProcessingDefaults();
        if (!Settings.Enabled) Stop();
        if (Settings.Enabled) RebuildRoiPipelines();
        if (restart && Settings.Enabled) Start();
    }

    public void Start()
    {
        if (_running || Volatile.Read(ref _disposed) != 0) return;
        if (!Settings.Enabled)
        {
            StatusChanged?.Invoke(this, "Camera is disabled.", true);
            return;
        }
        if (string.IsNullOrWhiteSpace(Settings.SourceUrl)) { StatusChanged?.Invoke(this, "Camera source is empty.", true); return; }
        bool tracked = Settings.Rois.Where(r => r.Enabled).SelectMany(r => r.Processing).Any(t => t.Enabled && t.ExecutionMode == "TrackAndQueue");
        if (tracked && !_enableTrackingCompletion)
        {
            StatusChanged?.Invoke(this, "Tracked completion is currently supported by the Windows host only.", true);
            return;
        }
        if (tracked)
        {
            try
            {
                _completionWorker = new TrackingCompletionWorker(Settings, ProcessingModules, PublishCompletedDetection,
                    message => StatusChanged?.Invoke(this, message, true));
            }
            catch (Exception ex) { StatusChanged?.Invoke(this, ex.Message, true); return; }
        }
        RebuildRoiPipelines();
        FrameSource.Configure(Settings.SourceUrl, Settings.Transport, Settings.ReconnectDelaySec * 1000);
        _motionActive = false; _motionActiveUntilTicks = 0;
        foreach (var m in _motionDetectors.Values) m.Dispose(); _motionDetectors.Clear();
        _processed = 0; _stats.Restart(); _nextPreviewTicks = Stopwatch.GetTimestamp();
        var cts = new CancellationTokenSource();
        _cts = cts;
        _previewThread = new Thread(() => PreviewLoop(cts.Token)) { IsBackground = true, Name = $"PreviewLoop-{Settings.Name}", Priority = ThreadPriority.BelowNormal };
        // Keep the web/API thread pool responsive when an ONNX session is
        // configured with multiple intra-op workers. Native workers are still
        // controlled by the model's thread setting, but the camera scheduler
        // itself should yield to interactive/service traffic.
        _thread = new Thread(() => ProcessLoop(cts.Token)) { IsBackground = true, Name = $"DetectLoop-{Settings.Name}", Priority = ThreadPriority.BelowNormal };
        _running = true;
        _previewThread.Start();
        FrameSource.Start();
        _thread.Start();
        StatusChanged?.Invoke(this, "Connecting to camera ...", false);
    }

    public void Stop()
    {
        if (!_running) return;
        _running = false;
        _completionWorker?.Invalidate();
        try { _cts?.Cancel(); } catch { }
        try { _previewFrameReady.Set(); } catch { }
        // Native inference must drain before sessions/settings can be replaced.
        if (_thread != Thread.CurrentThread) _thread?.Join();
        if (_previewThread != Thread.CurrentThread) _previewThread?.Join();
        _pipelineCoordinator.ResetMotion();
        _thread = null;
        _previewThread = null;
        DrainPreviewFrame();
        _cts?.Dispose(); _cts = null;
        FrameSource.Stop();
        _completionWorker?.Dispose();
        _completionWorker = null;
        foreach (var m in _motionDetectors.Values) m.Dispose(); _motionDetectors.Clear();
        StatusChanged?.Invoke(this, "Stopped", false);
    }

    private void ProcessLoop(CancellationToken ct)
    {
        using var plateReads = new InlinePlateReadBuffer();
        string readSession = TrackingSessionId;
        long nextDetectionTicks = 0, nextMotionTicks = 0;
        long motionIntervalTicks = Math.Max(1, Stopwatch.Frequency / Math.Max(1, Settings.MotionFps));
        while (!ct.IsCancellationRequested)
        {
            if (readSession != TrackingSessionId)
            {
                plateReads.Dispose();
                readSession = TrackingSessionId;
            }
            if (!FrameSource.TryDequeueFrame(out var frame, 500, ct))
            {
                plateReads.Flush(Environment.TickCount64, PublishDeferredPlate);
                continue;
            }
            try
            {
                // Resolution belongs to the captured frame, not only to an inference pass.
                _lastFrameSize = frame.Size;
                FrameStamp stamp = _frameStamps.TryGetValue(frame, out var capturedStamp)
                    ? capturedStamp : new FrameStamp(FrameSource.CapturedFrames, DateTime.UtcNow, _completionWorker?.Generation ?? 0);
                long now = Stopwatch.GetTimestamp();
                var rois = GetNamedRois(frame.Size);
                var motionRois = GetMotionRois(frame.Size, rois);
                bool anyValidRoi = rois.Any(r => r.Polygon.Length >= 3 && r.Bounds.Width >= 32 && r.Bounds.Height >= 32);
                if (Settings.MotionGateEnabled && now >= nextMotionTicks)
                {
                    nextMotionTicks = now + motionIntervalTicks;
                    bool motion = false;
                    foreach (var r in motionRois)
                    {
                        if (r.Polygon.Length < 3 || r.Bounds.Width < 32 || r.Bounds.Height < 32) continue;
                        if (!_motionDetectors.TryGetValue(r.Name, out var md))
                        { md = new MotionDetector(320, 180, Settings.MotionThreshold, Settings.MotionChangedPercent); _motionDetectors[r.Name] = md; }
                        motion |= md.HasMotion(frame, r.Bounds, ToLocalPolygon(r.Polygon, r.Bounds));
                    }
                    if (motion) { _motionActive = true; _motionActiveUntilTicks = now + Stopwatch.Frequency * Math.Max(100, Settings.MotionHoldMs) / 1000; nextDetectionTicks = 0; }
                    else if (_motionActive && now > _motionActiveUntilTicks) { _motionActive = false; }
                }
                else if (!Settings.MotionGateEnabled) _motionActive = true;

                int configuredFps = _motionActive ? Math.Max(1, Settings.ActiveDetectionFps) : Settings.IdleDetectionFps;

                // CameraSettings.MaxFps is a legacy camera-level default used
                // when a new processing item is created. It must not become a
                // hidden cap for existing Plate/Face items. Each pipeline
                // applies its own CameraProcessingSettings.MaxFps in Process;
                // this loop only applies the intentional active/idle runtime
                // gate shared by the camera.
                int targetFps = configuredFps;
                bool runDetection = targetFps > 0 && now >= nextDetectionTicks;
                if (runDetection)
                {
                    nextDetectionTicks = now + Stopwatch.Frequency / targetFps;
                    Volatile.Write(ref _lastInferenceMs, 0);
                    if (anyValidRoi && HasConfiguredRoiPipelines())
                    {
                        // Pipelines may transform their input. Preserve a
                        // clean copy before running them for event artifacts.
                        using Mat rawFrame = frame.Clone();
                        CameraPipelineCoordinator.PipelineExecutionResult execution = RunPipelines(frame, rois);
                        var trackedDetections = execution.Detections.Where(IsTrackPending).ToArray();
                        if (trackedDetections.Length > 0) _completionWorker?.Offer(rawFrame, trackedDetections, stamp.ReceivedAtUtc, stamp.Sequence, stamp.CompletionGeneration);
                        // Color and direction are optional attributes, never acceptance criteria.
                        long readTime = Environment.TickCount64;
                        var completedInline = execution.Detections.Where(d => !IsTrackPending(d) &&
                            plateReads.CanPublish(d, rawFrame, stamp.ReceivedAtUtc, stamp.Sequence, readTime)).ToArray();
                        if (_completionWorker is not null)
                            for (int i = 0; i < execution.Detections.Count; i++)
                                if (IsTrackPending(execution.Detections[i])) execution.Detections[i] = _completionWorker.Display(execution.Detections[i]);
                        if (execution.Detections.Count > 0)
                            StoreLatestRawFrame(rawFrame, stamp.Sequence);
                        UpdatePlateOverlays(frame, execution.Detections);
                        UpdateAnalysisOverlays(execution.Detections);
                        UpdateProcessingOverlays(execution);
                        PublishPlateHistory(frame, completedInline);
                        PublishAnalysisHistory(frame, completedInline);
                        lock (_renderGate)
                        {
                            _lastAnalysisDetections = execution.Detections.ToArray();
                        }
                        if (completedInline.Length > 0)
                        {
                            PipelineResultsReady?.Invoke(this, completedInline);
                            FrameResultsReady?.Invoke(this, completedInline, rawFrame, stamp.ReceivedAtUtc, stamp.Sequence);
                            if (capturedStamp is not null)
                                PublishRejectedPlateResults(completedInline, rawFrame, capturedStamp.ReceivedAtUtc, capturedStamp.Sequence);
                        }
                        Interlocked.Increment(ref _processed);
                        _fps = _processed / Math.Max(0.001, _stats.Elapsed.TotalSeconds);
                        StatsChanged?.Invoke(this);
                    }
                }

            }
            catch (Exception ex) { StatusChanged?.Invoke(this, ex.Message, true); }
            finally { frame.Dispose(); }
            plateReads.Flush(Environment.TickCount64, PublishDeferredPlate);
        }
        plateReads.Flush(long.MaxValue, PublishDeferredPlate);
    }

    private void PublishDeferredPlate(AnalysisDetection detection, Mat frame, DateTime observedAt, long sequence)
    {
        try
        {
            AnalysisDetection[] results = [detection];
            if (IsAcceptedPlate(detection))
            {
                using Bitmap raw = frame.ToBitmap();
                PublishPlateHistory(frame, results, observedAt, raw);
                FrameResultsReady?.Invoke(this, results, frame, observedAt, sequence);
            }
            else PublishRejectedPlateResults(results, frame, observedAt, sequence);
            PipelineResultsReady?.Invoke(this, results);
        }
        catch (Exception ex) { StatusChanged?.Invoke(this, ex.Message, true); }
    }

    private void PreviewLoop(CancellationToken ct)
    {
        Mat? resizedPreview = null;
        try
        {
            while (!ct.IsCancellationRequested)
            {
                _previewFrameReady.WaitOne();
                if (ct.IsCancellationRequested) break;
                if (!HasPreviewDemand)
                {
                    DrainPreviewFrame();
                    resizedPreview?.Dispose();
                    resizedPreview = null;
                    continue;
                }

                Mat? frame;
                long receivedTimestamp, sequence;
                lock (_previewFrameGate)
                {
                    frame = _latestPreviewFrame;
                    _latestPreviewFrame = null;
                    receivedTimestamp = _latestPreviewReceivedTimestamp;
                    sequence = _latestPreviewSequence;
                }

                if (frame is null) continue;
                try { PublishPreview(frame, receivedTimestamp, sequence, ref resizedPreview); }
                finally
                {
                    lock (_previewFrameGate)
                    {
                        if (!HasPreviewDemand) frame.Dispose();
                        else if (_sparePreviewFrame is null) _sparePreviewFrame = frame;
                        else if (_secondSparePreviewFrame is null) _secondSparePreviewFrame = frame;
                        else frame.Dispose();
                    }
                }
            }
        }
        finally { resizedPreview?.Dispose(); }
    }

    private void DrainPreviewFrame()
    {
        lock (_previewFrameGate)
        {
            DrainPreviewFramesLocked();
        }
    }

    private void DrainPreviewFramesLocked()
    {
        _latestPreviewFrame?.Dispose();
        _latestPreviewFrame = null;
        _sparePreviewFrame?.Dispose();
        _sparePreviewFrame = null;
        _secondSparePreviewFrame?.Dispose();
        _secondSparePreviewFrame = null;
        _latestPreviewReceivedTimestamp = 0;
        _latestPreviewSequence = 0;
    }

    private void StoreLatestRawFrame(Mat frame, long sequence)
    {
        using Bitmap bitmap = frame.ToBitmap();
        Bitmap replacement = new(bitmap);
        lock (_rawFrameGate)
        {
            Bitmap? previous = _latestRawFrame;
            _latestRawFrame = replacement;
            _latestRawFrameSequence = sequence;
            previous?.Dispose();
        }
    }

    private CameraPipelineCoordinator.PipelineExecutionResult RunPipelines(Mat frame, List<RuntimeRoi> rois)
        => _pipelineCoordinator.Run(frame, rois);

    private bool HasConfiguredRoiPipelines()
        => _pipelineCoordinator.HasConfiguredPipelines();

    private static string GetProcessingItemKey(AnalysisDetection detection) =>
        detection.Metadata?.TryGetValue("ProcessingItemId", out object? value) == true &&
        value is string id && !string.IsNullOrWhiteSpace(id)
            ? id
            : "camera-default";

    private static string GetRoiKey(AnalysisDetection detection) =>
        detection.Metadata?.TryGetValue("RoiName", out object? value) == true &&
        value is string name && !string.IsNullOrWhiteSpace(name)
            ? name
            : "camera-default";

    private static string GetDetectionOwnerKey(AnalysisDetection detection) =>
        $"{GetRoiKey(detection)}:{GetProcessingItemKey(detection)}";

    private static float GetAnalysisRecordConfidence(AnalysisDetection detection)
    {
        string key = detection.Kind == AnalysisKind.Palm ? "PalmRecordConfidence" : "FaceRecordConfidence";
        return detection.Metadata?.TryGetValue(key, out object? value) == true
            ? Convert.ToSingle(value, System.Globalization.CultureInfo.InvariantCulture)
            : detection.Confidence;
    }

    /// <summary>
    /// Shared visual status contract for processing modules. A module may
    /// provide Accepted and/or OverlayThreshold in detection metadata.
    /// </summary>
    private static bool IsDetectionAcceptedForOverlay(AnalysisDetection detection)
    {
        if (detection.Metadata?.TryGetValue("Accepted", out object? acceptedValue) == true &&
            acceptedValue is bool accepted)
            return accepted;

        return detection.Confidence >= GetDetectionOverlayThreshold(detection);
    }

    private static float GetDetectionOverlayThreshold(AnalysisDetection detection)
    {
        if (detection.Metadata?.TryGetValue("OverlayThreshold", out object? overlayValue) == true)
            return Convert.ToSingle(overlayValue, System.Globalization.CultureInfo.InvariantCulture);
        if (detection.Metadata?.TryGetValue("Threshold", out object? legacyValue) == true)
            return Convert.ToSingle(legacyValue, System.Globalization.CultureInfo.InvariantCulture);
        return detection.Kind == AnalysisKind.Face ? 0.80f : detection.Confidence;
    }

    private static bool IsTrackPending(AnalysisDetection detection) =>
        detection.Metadata?.TryGetValue("TrackPending", out object? value) == true && value is true;

    private void PublishRejectedPlateResults(IReadOnlyList<AnalysisDetection> detections, Mat sourceFrame, DateTime observedAtUtc, long sequence)
    {
        var publish = RejectedPlateResultsReady;
        if (publish is null) return;
        var rejected = detections.Where(item => IsRejectedPlateForHistory(item, 0f)).ToArray();
        if (rejected.Length > 0) publish(this, rejected, sourceFrame, observedAtUtc, sequence);
    }

    public static bool IsRejectedPlateForHistory(AnalysisDetection detection, float minimumBoxConfidence) =>
        detection.Kind == AnalysisKind.Plate &&
        detection.Metadata?.GetValueOrDefault("Accepted") is false &&
        detection.Metadata.GetValueOrDefault("PlateReadAttempted") is true &&
        detection.Metadata.GetValueOrDefault("RejectionReason") is ("IncompleteText" or "LowRecognitionConfidence") &&
        detection.Metadata.GetValueOrDefault("Threshold") is float taskThreshold and >= 0f and <= 1f &&
        detection.Confidence is >= 0f and <= 1f &&
        detection.Confidence >= Math.Max(taskThreshold, minimumBoxConfidence);

    private static bool IsTrackingAwaitingCompletion(AnalysisDetection detection) => IsTrackPending(detection) && IsDetectionAcceptedForOverlay(detection) &&
        !(detection.Metadata?.TryGetValue("TrackingCompleted", out object? value) == true && value is true);

    private void PublishCompletedDetection(Mat frame, AnalysisDetection detection, DateTime observedAt, long sequence)
    {
        if (!IsRunning) return;
        if (detection.Kind == AnalysisKind.Plate && !IsAcceptedPlate(detection))
        {
            PublishRejectedPlateResults([detection], frame, observedAt, sequence);
            return;
        }
        using Bitmap raw = frame.ToBitmap();
        PublishPlateHistory(frame, [detection], observedAt, raw);
        PublishAnalysisHistory(frame, [detection], observedAt, raw);
        StatsChanged?.Invoke(this);
    }

    private static MCvScalar GetDetectionOverlayColor(AnalysisDetection detection) =>
        IsTrackingAwaitingCompletion(detection) ? new MCvScalar(0, 210, 255) : IsDetectionAcceptedForOverlay(detection)
            ? new MCvScalar(0, 220, 0)
            : new MCvScalar(0, 0, 255);

    private static int GetHistoryEventCooldownSeconds(AnalysisDetection detection)
    {
        if (detection.Metadata?.TryGetValue("HistoryEventCooldownSeconds", out object? configured) == true)
            return Math.Clamp(Convert.ToInt32(configured, System.Globalization.CultureInfo.InvariantCulture), 0, 3600);
        string key = detection.Kind switch
        {
            AnalysisKind.Plate => "PlateEventCooldownSeconds",
            AnalysisKind.Palm => "PalmEventCooldownSeconds",
            _ => "FaceEventCooldownSeconds"
        };
        return detection.Metadata?.TryGetValue(key, out object? value) == true
            ? Math.Clamp(Convert.ToInt32(value, System.Globalization.CultureInfo.InvariantCulture), 0, 3600)
            : 60;
    }

    private string? GetHistoryRepeatKey(AnalysisDetection detection)
    {
        string? identity = detection.Kind == AnalysisKind.Plate ? GetPlateText(detection) :
            detection.Metadata?.GetValueOrDefault("IdentityId") as string;
        // A stable identity takes precedence over TrackId. Generic labels must
        // never merge unrelated unrecognized people.
        if (string.IsNullOrWhiteSpace(identity))
            identity = detection.TrackId is int track ? $"track:{TrackingSessionId}:{track}" : null;
        if (identity is null) return null;
        string roi = detection.Metadata?.GetValueOrDefault("RoiId") as string ?? GetRoiKey(detection);
        return JsonSerializer.Serialize(new[] { detection.Kind.ToString(), roi, GetProcessingItemKey(detection), identity }
            .Select(value => value.Trim().ToUpperInvariant()));
    }

    private void PublishPreview(Mat frame, long receivedTimestamp, long sequence, ref Mat? resizedPreview)
    {
        Bitmap? bitmap = null;
        try
        {
            if (!HasPreviewDemand) return;
            PreviewConfiguration configuration = Volatile.Read(ref _previewConfiguration);
            IReadOnlyList<ProcessingOverlay> overlays = GetActiveProcessingOverlays();
            IFrameRenderer? renderer = Renderer;
            if (renderer is not null)
            {
                IReadOnlyList<AnalysisDetection> results;
                lock (_renderGate) results = _lastAnalysisDetections.ToArray();
                bitmap = renderer.Render(frame, results, Settings, overlays);
            }
            else
            {
                Size sourceSize = frame.Size;
                double scale = Math.Min((double)configuration.MaxSize.Width / frame.Width, (double)configuration.MaxSize.Height / frame.Height);
                Mat preview = frame;
                if (scale < 1)
                {
                    resizedPreview ??= new Mat();
                    CvInvoke.Resize(frame, resizedPreview, new Size(Math.Max(1, (int)(frame.Width * scale)), Math.Max(1, (int)(frame.Height * scale))), 0, 0, Inter.Linear);
                    preview = resizedPreview;
                }

                // This frame already belongs exclusively to the preview worker.
                // Drawing on it when no resize is needed avoids another native
                // frame copy; the source/inference Mat is never modified.
                IReadOnlyList<AnalysisDetection> detections = Settings.DrawBoxes ? GetActiveAnalysisDetections() : [];
                if (Settings.DrawBoxes)
                {
                    DrawRois(preview, GetNamedRois(preview.Size));
                    DrawAnalysisDetections(preview, detections, sourceSize);
                    DrawProcessingOverlays(preview, overlays, sourceSize);
                }

                bitmap = preview.ToBitmap();
                if (Settings.DrawBoxes)
                {
                    DrawOverlay(bitmap);
                    DrawMotionRois(bitmap, GetMotionRois(bitmap.Size, GetNamedRois(bitmap.Size)));
                    DrawAnalysisLabels(bitmap, detections, sourceSize);
                    DrawPlateLabels(bitmap, sourceSize);
                }
            }

            Action<CameraRuntime, Bitmap>? handler = FrameReady;
            if (handler is null || !HasPreviewDemand) return;
            Volatile.Write(ref _previewTiming, new PreviewFrameTiming(receivedTimestamp, Stopwatch.GetTimestamp(), sequence));
            Bitmap delivered = bitmap;
            bitmap = null; // Ownership transfers before invoking host code.
            handler(this, delivered);
        }
        catch { }
        finally { bitmap?.Dispose(); }
    }

    private void UpdatePlateOverlays(Mat frame, IReadOnlyList<AnalysisDetection> detections)
    {
        AnalysisDetection? detection = detections
            .Where(item => item.Kind == AnalysisKind.Plate)
            .OrderByDescending(item => item.Confidence)
            .FirstOrDefault();
        if (detection is not null)
        {
            Rectangle bounds = Rectangle.Intersect(detection.Bounds, new Rectangle(Point.Empty, frame.Size));
            if (bounds.Width <= 0 || bounds.Height <= 0)
            {
                CleanupPlateOverlays();
                return;
            }

            bool accepted = detection.Metadata?.TryGetValue("Accepted", out object? acceptedValue) == true && acceptedValue is bool acceptedFlag && acceptedFlag;
            string text = detection.Metadata?.TryGetValue("PlateText", out object? textValue) == true && textValue is string plateText
                ? plateText
                : detection.Label;
            string roiKey = GetRoiKey(detection);
            string processingKey = GetProcessingItemKey(detection);
            string key = detection.TrackId is int trackId
                ? $"plate:{roiKey}:{processingKey}:track:{trackId}"
                : $"plate:{roiKey}:{processingKey}:bounds:{bounds.X}:{bounds.Y}:{bounds.Width}:{bounds.Height}";

            using var cropView = new Mat(frame, bounds);
            using var crop = cropView.Clone();
            using Bitmap bitmap = crop.ToBitmap();
            lock (_overlayGate)
            {
                if (_plateOverlay.Remove(AnalysisKind.Plate, out PlateOverlayInfo? old)) old.Crop?.Dispose();
                _plateOverlay[AnalysisKind.Plate] = new PlateOverlayInfo(
                    key, detection, text, detection.Confidence, DateTime.UtcNow, new Bitmap(bitmap), accepted);
            }
        }

        CleanupPlateOverlays();
    }

    private void PublishPlateHistory(Mat frame, IReadOnlyList<AnalysisDetection> detections, DateTime? observedAt = null, Bitmap? sourceFrame = null)
    {
        foreach (AnalysisDetection detection in detections.Where(d => d.Kind == AnalysisKind.Plate && IsAcceptedPlate(d)))
        {
            string text = GetPlateText(detection);
            if (string.IsNullOrWhiteSpace(text)) continue;

            Rectangle bounds = Rectangle.Intersect(detection.Bounds, new Rectangle(Point.Empty, frame.Size));
            if (bounds.Width <= 0 || bounds.Height <= 0) continue;
            DateTime timestamp = observedAt?.ToUniversalTime() ?? DateTime.UtcNow;
            if (!_historyCooldown.TryRecord(GetHistoryRepeatKey(detection), timestamp, GetHistoryEventCooldownSeconds(detection))) continue;
            using var cropView = new Mat(frame, bounds);
            using var crop = cropView.Clone();
            using Bitmap bitmap = crop.ToBitmap();
            string ownerKey = GetDetectionOwnerKey(detection);
            var item = new HistoryItem(new Bitmap(bitmap), text, detection.Confidence, timestamp.ToLocalTime(), ownerKey);

            lock (_historyGate)
            {
                _history.Insert(0, item);
                while (_history.Count > 15)
                {
                    HistoryItem evicted = _history[^1];
                    if (!CameraHistoryArchive.TryAppendPlate(Settings.Id, evicted)) break;
                    _history.RemoveAt(_history.Count - 1);
                    evicted.Crop.Dispose();
                }
            }

            PlateDetected?.Invoke(this, item with { SourceFrame = sourceFrame, Detection = detection });
        }
    }

    private static bool IsAcceptedPlate(AnalysisDetection detection) =>
        detection.Metadata?.TryGetValue("Accepted", out object? value) == true && value is bool accepted && accepted;

    private static string GetPlateText(AnalysisDetection detection) =>
        detection.Metadata?.TryGetValue("PlateText", out object? value) == true && value is string text
            ? text
            : detection.Label;

    // Preview frames are resized before annotation. Scale the entire label,
    // including its spacing, using the rendered size rather than source pixels.
    private static float GetOverlayScale(Size size) =>
        Math.Clamp(Math.Min(size.Width / OverlayReferenceWidth, size.Height / OverlayReferenceHeight), 9f / OverlayFontSize, 1f);

    private static Font CreateOverlayFont(Size size, float scale = 1f) =>
        new("Tahoma", Math.Max(8f, OverlayFontSize * GetOverlayScale(size) * scale),
            scale < 1f ? FontStyle.Regular : FontStyle.Bold, GraphicsUnit.Pixel);

    private static StringFormat CreateOverlayTextFormat() => new(StringFormat.GenericTypographic)
    {
        FormatFlags = StringFormatFlags.NoWrap,
        Trimming = StringTrimming.EllipsisCharacter,
        LineAlignment = StringAlignment.Near
    };

    private static RectangleF PlaceOverlayLabel(Size frame, RectangleF detection, SizeF label, float gap)
    {
        const float margin = 2f;
        float width = Math.Min(label.Width, Math.Max(1f, frame.Width - margin * 2f));
        float height = Math.Min(label.Height, Math.Max(1f, frame.Height - margin * 2f));
        float x = Math.Clamp(detection.Left, margin, Math.Max(margin, frame.Width - width - margin));
        float y = detection.Bottom + gap;
        if (y + height > frame.Height - margin) y = detection.Top - height - gap;
        y = Math.Clamp(y, margin, Math.Max(margin, frame.Height - height - margin));
        return new RectangleF(x, y, width, height);
    }

    private void DrawOverlay(Bitmap bitmap)
    {
        using Graphics graphics = Graphics.FromImage(bitmap);
        graphics.SmoothingMode = SmoothingMode.AntiAlias;
        graphics.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;
        float scale = GetOverlayScale(bitmap.Size);
        using Font font = CreateOverlayFont(bitmap.Size, .80f);
        using StringFormat format = CreateOverlayTextFormat();
        string text = $"{Settings.Name} | FPS {_fps:0.0} | {LastInferenceMs:0.#} ms | {(_motionActive ? "MOTION" : "IDLE")} | q:{FrameSource.QueueCount}";
        SizeF textSize = graphics.MeasureString(text, font);
        float margin = 5f * scale;
        float padding = 4f * scale;
        RectangleF background = new(margin, margin, Math.Max(1f, Math.Min(bitmap.Width - margin * 2f, textSize.Width + padding * 2f)), textSize.Height + padding * 2f);
        using Brush backgroundBrush = new SolidBrush(Color.FromArgb(185, 5, 13, 24));
        using Pen border = new(Color.FromArgb(220, 255, 193, 7), 1f);
        using Brush foreground = new SolidBrush(Color.FromArgb(255, 255, 224, 126));
        graphics.FillRectangle(backgroundBrush, background);
        graphics.DrawRectangle(border, background.X, background.Y, background.Width, background.Height);
        graphics.DrawString(text, font, foreground, new RectangleF(background.X + padding, background.Y + padding,
            Math.Max(1f, background.Width - padding * 2f), textSize.Height), format);
    }

    private void DrawAnalysisDetections(Mat frame, IReadOnlyList<AnalysisDetection> detections, Size sourceSize)
    {
        if (sourceSize.Width <= 0 || sourceSize.Height <= 0) return;
        float sx = frame.Width / (float)sourceSize.Width;
        float sy = frame.Height / (float)sourceSize.Height;
        foreach (AnalysisDetection detection in detections)
        {
            if (detection.Kind == AnalysisKind.Plate) continue;
            Rectangle bounds = new(
                Math.Max(0, (int)(detection.Bounds.X * sx)),
                Math.Max(0, (int)(detection.Bounds.Y * sy)),
                Math.Max(1, (int)(detection.Bounds.Width * sx)),
                Math.Max(1, (int)(detection.Bounds.Height * sy)));
            MCvScalar color = GetDetectionOverlayColor(detection);
            CvInvoke.Rectangle(frame, bounds, color, 2);
        }
    }

    private static void DrawAnalysisLabels(Bitmap bitmap, IReadOnlyList<AnalysisDetection> detections, Size sourceSize)
    {
        if (sourceSize.Width <= 0 || sourceSize.Height <= 0) return;

        float sx = bitmap.Width / (float)sourceSize.Width;
        float sy = bitmap.Height / (float)sourceSize.Height;
        using Graphics graphics = Graphics.FromImage(bitmap);
        graphics.SmoothingMode = SmoothingMode.AntiAlias;
        graphics.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;
        float scale = GetOverlayScale(bitmap.Size);
        using Font font = CreateOverlayFont(bitmap.Size, .86f);
        using Brush shadow = new SolidBrush(Color.FromArgb(220, 0, 0, 0));
        using StringFormat format = CreateOverlayTextFormat();

        foreach (AnalysisDetection detection in detections)
        {
            if (detection.Kind == AnalysisKind.Plate) continue;

            Rectangle bounds = new(
                Math.Max(0, (int)(detection.Bounds.X * sx)),
                Math.Max(0, (int)(detection.Bounds.Y * sy)),
                Math.Max(1, (int)(detection.Bounds.Width * sx)),
                Math.Max(1, (int)(detection.Bounds.Height * sy)));
            string label = detection.TrackId is int trackId
                ? $"{detection.Label} #{trackId} {detection.Confidence:P0}"
                : $"{detection.Label} {detection.Confidence:P0}";
            label += MotionCaption(detection);
            SizeF labelSize = graphics.MeasureString(label, font);
            float padding = 3f * scale;
            RectangleF labelBackground = PlaceOverlayLabel(bitmap.Size, bounds,
                new SizeF(labelSize.Width + padding * 2f, labelSize.Height + padding * 2f), 3f * scale);
            RectangleF textArea = RectangleF.Inflate(labelBackground, -padding, -padding);
            bool accepted = IsDetectionAcceptedForOverlay(detection);
            using Brush backgroundBrush = new SolidBrush(Color.FromArgb(205, 4, 12, 22));
            using Pen border = new(IsTrackingAwaitingCompletion(detection) ? Color.Gold : accepted ? Color.FromArgb(235, 55, 205, 105) : Color.FromArgb(235, 235, 75, 75), Math.Max(1f, 1.5f * scale));
            using Brush foreground = new SolidBrush(accepted ? Color.FromArgb(255, 180, 255, 195) : Color.FromArgb(255, 255, 170, 170));
            graphics.FillRectangle(backgroundBrush, labelBackground);
            graphics.DrawRectangle(border, labelBackground.X, labelBackground.Y, labelBackground.Width, labelBackground.Height);
            DrawTextWithShadow(graphics, label, font, foreground, shadow, textArea, format);
        }
    }

    private void UpdateAnalysisOverlays(IReadOnlyList<AnalysisDetection> detections)
    {
        lock (_overlayGate)
        {
            foreach (AnalysisDetection detection in detections
                .Where(item => item.Kind != AnalysisKind.Plate)
                .GroupBy(item => item.Kind)
                .Select(group => group.OrderByDescending(item => item.Confidence).First()))
            {
                string processingKey = GetProcessingItemKey(detection);
                string key = detection.TrackId is int trackId
                    ? $"{processingKey}:{detection.Kind}:{trackId}"
                    : $"{processingKey}:{detection.Kind}:{detection.Label}:{detection.Bounds.X}:{detection.Bounds.Y}";
                _analysisOverlay[detection.Kind] = new AnalysisOverlayInfo(key, detection, DateTime.UtcNow);
            }
            DateTime now = DateTime.UtcNow;
            foreach (AnalysisKind kind in _analysisOverlay
                .Where(item => !IsOverlayActive(item.Value.UpdatedUtc, now))
                .Select(item => item.Key)
                .ToList())
                _analysisOverlay.Remove(kind);
        }
    }

    private IReadOnlyList<AnalysisDetection> GetActiveAnalysisDetections()
    {
        lock (_overlayGate)
        {
            DateTime now = DateTime.UtcNow;
            return _analysisOverlay.Values
                .Where(item => IsOverlayActive(item.UpdatedUtc, now))
                .Select(item => item.Detection)
                .ToArray();
        }
    }

    private void UpdateProcessingOverlays(CameraPipelineCoordinator.PipelineExecutionResult execution)
    {
        if (!execution.OverlaysUpdated) return;

        lock (_overlayGate)
        {
            _lastProcessingOverlays = execution.Overlays.ToArray();
            _lastProcessingOverlaysUpdatedUtc = DateTime.UtcNow;
        }
    }

    private IReadOnlyList<ProcessingOverlay> GetActiveProcessingOverlays()
    {
        lock (_overlayGate)
        {
            if (!IsOverlayActive(_lastProcessingOverlaysUpdatedUtc, DateTime.UtcNow))
                return [];

            return _lastProcessingOverlays;
        }
    }

    private static void DrawProcessingOverlays(
        Mat frame,
        IReadOnlyList<ProcessingOverlay> overlays,
        Size sourceSize)
    {
        if (sourceSize.Width <= 0 || sourceSize.Height <= 0) return;

        float sx = frame.Width / (float)sourceSize.Width;
        float sy = frame.Height / (float)sourceSize.Height;

        foreach (ProcessingOverlay overlay in overlays)
        {
            Color colorValue = overlay.Color.IsEmpty ? Color.Lime : overlay.Color;
            MCvScalar color = new(colorValue.B, colorValue.G, colorValue.R);
            int thickness = Math.Max(1, overlay.Thickness);

            Point Map(Point point) => new(
                Math.Clamp((int)Math.Round(point.X * sx), 0, Math.Max(0, frame.Width - 1)),
                Math.Clamp((int)Math.Round(point.Y * sy), 0, Math.Max(0, frame.Height - 1)));

            switch (overlay.Kind)
            {
                case ProcessingOverlayKind.Polyline:
                case ProcessingOverlayKind.Polygon:
                    if (overlay.Points.Count >= 2)
                    {
                        using var points = new VectorOfPoint(overlay.Points.Select(Map).ToArray());
                        CvInvoke.Polylines(
                            frame,
                            points,
                            overlay.Kind == ProcessingOverlayKind.Polygon,
                            color,
                            thickness,
                            LineType.AntiAlias);
                    }
                    break;

                case ProcessingOverlayKind.Points:
                    foreach (Point point in overlay.Points)
                        CvInvoke.Circle(frame, Map(point), Math.Max(1, overlay.Radius), color, -1, LineType.AntiAlias);
                    break;

                case ProcessingOverlayKind.Circle:
                    if (overlay.Points.Count > 0)
                    {
                        int radius = Math.Max(1, (int)Math.Round(overlay.Radius * Math.Min(sx, sy)));
                        CvInvoke.Circle(
                            frame,
                            Map(overlay.Points[0]),
                            radius,
                            color,
                            overlay.Filled ? -1 : thickness,
                            LineType.AntiAlias);
                    }
                    break;

                case ProcessingOverlayKind.Rectangle:
                    if (!overlay.Bounds.IsEmpty)
                    {
                        Rectangle mapped = new(
                            (int)Math.Round(overlay.Bounds.X * sx),
                            (int)Math.Round(overlay.Bounds.Y * sy),
                            Math.Max(1, (int)Math.Round(overlay.Bounds.Width * sx)),
                            Math.Max(1, (int)Math.Round(overlay.Bounds.Height * sy)));
                        CvInvoke.Rectangle(
                            frame,
                            mapped,
                            color,
                            overlay.Filled ? -1 : thickness);
                    }
                    break;
            }
        }
    }

    private void PublishAnalysisHistory(Mat frame, IReadOnlyList<AnalysisDetection> detections, DateTime? observedAt = null, Bitmap? sourceFrame = null)
    {
        foreach (AnalysisDetection detection in detections.Where(d =>
            (d.Kind == AnalysisKind.Face || d.Kind == AnalysisKind.Palm) &&
            IsDetectionAcceptedForOverlay(d) &&
            d.Confidence >= GetAnalysisRecordConfidence(d)))
        {
            Rectangle bounds = Rectangle.Intersect(detection.Bounds, new Rectangle(Point.Empty, frame.Size));
            if (bounds.Width <= 0 || bounds.Height <= 0) continue;
            DateTime timestamp = observedAt?.ToUniversalTime() ?? DateTime.UtcNow;
            if (!_historyCooldown.TryRecord(GetHistoryRepeatKey(detection), timestamp, GetHistoryEventCooldownSeconds(detection))) continue;
            using var cropView = new Mat(frame, bounds);
            using var crop = cropView.Clone();
            using Bitmap bitmap = crop.ToBitmap();
            var stored = new AnalysisHistoryItem(new Bitmap(bitmap), detection, timestamp.ToLocalTime());
            lock (_analysisHistoryGate)
            {
                _analysisHistory.Insert(0, stored);
                while (_analysisHistory.Count > 15)
                {
                    AnalysisHistoryItem evicted = _analysisHistory[^1];
                    if (!CameraHistoryArchive.TryAppendAnalysis(Settings.Id, evicted)) break;
                    _analysisHistory.RemoveAt(_analysisHistory.Count - 1);
                    evicted.Crop.Dispose();
                }
            }
            var item = new AnalysisHistoryItem(new Bitmap(bitmap), detection, timestamp.ToLocalTime()) { SourceFrame = sourceFrame };
            try { AnalysisDetected?.Invoke(this, item); }
            finally { item.Crop.Dispose(); }
        }
    }

    private void DrawRois(Mat frame, List<RuntimeRoi> rois)
    {
        float scale = GetOverlayScale(frame.Size);
        foreach (var roi in rois)
        {
            if (roi.Polygon.Length < 3) continue;
            using var points = new VectorOfPoint(roi.Polygon.Select(p => new Point((int)p.X, (int)p.Y)).ToArray());
            CvInvoke.Polylines(frame, points, true, new MCvScalar(0, 180, 255), Math.Max(1, (int)Math.Round(2f * scale)));
            CvInvoke.PutText(frame, roi.Name, new Point((int)roi.Polygon[0].X, (int)roi.Polygon[0].Y),
                FontFace.HersheySimplex, .55 * scale, new MCvScalar(0, 180, 255), 1);
        }
    }

    private static void DrawMotionRois(Bitmap bitmap, List<RuntimeRoi> rois)
    {
        using Graphics graphics = Graphics.FromImage(bitmap);
        graphics.SmoothingMode = SmoothingMode.AntiAlias;
        using Pen pen = new(Color.FromArgb(255, 255, 190, 0), Math.Max(1.5f, bitmap.Width / 900f))
        {
            DashStyle = DashStyle.Dash,
            DashCap = DashCap.Round
        };

        foreach (var roi in rois)
        {
            if (roi.Polygon.Length >= 3)
            {
                graphics.DrawPolygon(pen, roi.Polygon);
            }
        }
    }

    private void DrawPlateLabels(Bitmap bitmap, Size sourceSize)
    {
        lock (_overlayGate)
        {
            if (_plateOverlay.Count == 0 || sourceSize.Width <= 0 || sourceSize.Height <= 0)
            {
                return;
            }

            float scaleX = bitmap.Width / (float)sourceSize.Width;
            float scaleY = bitmap.Height / (float)sourceSize.Height;

            using Graphics graphics = Graphics.FromImage(bitmap);
            graphics.SmoothingMode = SmoothingMode.AntiAlias;
            graphics.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;

            float scale = GetOverlayScale(bitmap.Size);
            using Font plateFont = CreateOverlayFont(bitmap.Size);
            using Font specFont = CreateOverlayFont(bitmap.Size, .86f);
            using StringFormat format = CreateOverlayTextFormat();
            using Brush shadowBrush = new SolidBrush(Color.FromArgb(220, 0, 0, 0));

            foreach (PlateOverlayInfo overlay in _plateOverlay.Values)
            {
                if (!IsOverlayActive(overlay.UpdatedUtc, DateTime.UtcNow)) continue;
                AnalysisDetection detection = overlay.Detection;

            RectangleF plateRectangle = new(
                detection.Bounds.X * scaleX,
                detection.Bounds.Y * scaleY,
                Math.Max(1f, detection.Bounds.Width * scaleX),
                Math.Max(1f, detection.Bounds.Height * scaleY));

            if (overlay.Crop is not null)
            {
                graphics.DrawImage(overlay.Crop, plateRectangle);
            }

            using Pen statusPen = new(
                IsTrackingAwaitingCompletion(detection) ? Color.Gold : IsTrackPending(detection) ? Color.LimeGreen : overlay.Accepted ? Color.LimeGreen : Color.Red,
                Math.Max(1f, 2f * scale));
            using Brush textBrush = new SolidBrush(Color.White);
            using Brush specBrush = new SolidBrush(overlay.Accepted ? Color.FromArgb(255, 160, 255, 180) : Color.FromArgb(255, 255, 160, 160));
            graphics.DrawRectangle(statusPen, plateRectangle.X, plateRectangle.Y, plateRectangle.Width, plateRectangle.Height);

            string plateText = IsTrackPending(detection) ? detection.Label : overlay.Text;
            string specifications = $"Score: {overlay.Confidence:P1}  Min: {GetDetectionOverlayThreshold(detection):P0}" + PlateAcceptanceCaption(detection) + MotionCaption(detection) + VehicleColorCaption(detection);

            SizeF plateSize = graphics.MeasureString(plateText, plateFont);
            SizeF specificationSize = graphics.MeasureString(specifications, specFont);
            float padding = 3f * scale;
            float rowGap = scale;
            RectangleF labelBackground = PlaceOverlayLabel(bitmap.Size, plateRectangle,
                new SizeF(Math.Max(plateSize.Width, specificationSize.Width) + padding * 2f,
                    plateSize.Height + specificationSize.Height + rowGap + padding * 2f), 4f * scale);
            using Brush labelBackgroundBrush = new SolidBrush(Color.FromArgb(205, 4, 12, 22));
            using Pen labelBorder = new(overlay.Accepted ? Color.FromArgb(235, 55, 205, 105) : Color.FromArgb(235, 235, 75, 75), Math.Max(1f, 1.5f * scale));
            graphics.FillRectangle(labelBackgroundBrush, labelBackground);
            graphics.DrawRectangle(labelBorder, labelBackground.X, labelBackground.Y, labelBackground.Width, labelBackground.Height);

            // Plate number is deliberately outside the plate rectangle.
            // No character labels are drawn over the plate image.
            RectangleF textArea = RectangleF.Inflate(labelBackground, -padding, -padding);
            DrawTextWithShadow(graphics, plateText, plateFont, textBrush, shadowBrush,
                new RectangleF(textArea.X, textArea.Y, textArea.Width, plateSize.Height), format);
            DrawTextWithShadow(graphics, specifications, specFont, specBrush, shadowBrush,
                new RectangleF(textArea.X, textArea.Y + plateSize.Height + rowGap, textArea.Width, specificationSize.Height), format);
            }
        }
    }

    private static string PlateAcceptanceCaption(AnalysisDetection detection)
    {
        if (IsTrackPending(detection)) return string.Empty;
        string? reason = detection.Metadata?.GetValueOrDefault("RejectionReason") as string;
        object? count = detection.Metadata?.GetValueOrDefault("CharacterCount");
        string source = detection.Metadata?.GetValueOrDefault("RecognitionSource") as string == "OcrFallback"
            ? "  OCR fallback" : string.Empty;
        return source + (reason switch
        {
            "LowDetectionConfidence" => "  Box score low",
            "LowRecognitionConfidence" => "  OCR score low",
            "RecognitionFailed" => "  OCR failed",
            "IncompleteText" => $"  Text incomplete ({count}/8)",
            "InvalidTextFormat" => "  Text format invalid",
            _ => string.Empty
        });
    }

    private static string VehicleColorCaption(AnalysisDetection detection)
    {
        if (detection.Metadata?.GetValueOrDefault("VehicleColorStatus") is not string status) return string.Empty;
        if (status == "Accepted") return $"  Color: {detection.Metadata.GetValueOrDefault("VehicleColor")}";
        if (status == "Sampling")
        {
            string candidate = detection.Metadata.GetValueOrDefault("VehicleColorCandidate")?.ToString() ?? "?";
            return $"  Color: {candidate} (pending, samples:{detection.Metadata.GetValueOrDefault("VehicleColorSamples")}, attempts:{detection.Metadata.GetValueOrDefault("VehicleColorAttempts")})";
        }
        return "  Color: Unknown";
    }

    private static string MotionCaption(AnalysisDetection detection)
    {
        if (detection.Metadata?.ContainsKey("MotionState") != true) return string.Empty;
        string caption = $"  Dir: {detection.Metadata.GetValueOrDefault("MotionDirection")?.ToString() ?? "?"}";
        if (detection.Metadata.GetValueOrDefault("LineCrossing") is string crossing && crossing != "None")
            caption += $" {crossing}";
        return caption;
    }

    private static void DrawTextWithShadow(
        Graphics graphics,
        string text,
        Font font,
        Brush foreground,
        Brush shadow,
        RectangleF layout,
        StringFormat format)
    {
        RectangleF shadowLayout = layout;
        float offset = Math.Max(.5f, font.Size / OverlayFontSize);
        shadowLayout.Offset(offset, offset);
        graphics.DrawString(text, font, shadow, shadowLayout, format);
        graphics.DrawString(text, font, foreground, layout, format);
    }

    private void CleanupPlateOverlays()
    {
        lock (_overlayGate)
        {
            DateTime now = DateTime.UtcNow;
            foreach (AnalysisKind key in _plateOverlay
                .Where(x => !IsOverlayActive(x.Value.UpdatedUtc, now))
                .Select(x => x.Key).ToList())
            {
                if (_plateOverlay.Remove(key, out PlateOverlayInfo? old)) old.Crop?.Dispose();
            }
        }
    }

    private List<RuntimeRoi> GetNamedRois(Size size)
    {
        var result = new List<RuntimeRoi>();
        lock (Settings)
        {
            result.AddRange(Settings.Rois
                .Where(roi => roi.Enabled && roi.Points.Count >= 3)
                .Select(roi =>
                {
                    PointF[] polygon = roi.Points
                        .Select(point => new PointF(
                            (float)Math.Clamp(point.X, 0, 1) * (size.Width - 1),
                            (float)Math.Clamp(point.Y, 0, 1) * (size.Height - 1)))
                        .ToArray();
                    return new RuntimeRoi(
                        string.IsNullOrWhiteSpace(roi.Id) ? roi.Name : roi.Id,
                        string.IsNullOrWhiteSpace(roi.Name) ? "ROI" : roi.Name,
                        polygon,
                        GetPolygonBounds(polygon, size),
                        true,
                        RoiProcessingModes.Normalize(roi.ProcessingMode));
                })
                .Where(roi => roi.Bounds.Width >= 32 && roi.Bounds.Height >= 32));
        }

        return result;
    }

    private List<RuntimeRoi> GetMotionRois(Size size, List<RuntimeRoi> detectionRois)
    {
        double scale = Math.Clamp(Settings.MotionRoiScalePercent, 25, 300) / 100.0;
        if (Math.Abs(scale - 1.0) < 0.001)
        {
            return detectionRois;
        }

        return detectionRois.Select(roi =>
        {
            if (roi.Polygon.Length < 3)
            {
                return roi;
            }

            // Keep the stable centroid-based scaling. It preserves the exact
            // user-drawn polygon topology and avoids self-intersections on
            // concave ROIs.
            float centerX = roi.Polygon.Average(p => p.X);
            float centerY = roi.Polygon.Average(p => p.Y);
            PointF[] scaled = roi.Polygon.Select(p => new PointF(
                Math.Clamp(centerX + (float)((p.X - centerX) * scale), 0, size.Width - 1),
                Math.Clamp(centerY + (float)((p.Y - centerY) * scale), 0, size.Height - 1)))
                .ToArray();

            return roi with { Polygon = scaled, Bounds = GetPolygonBounds(scaled, size) };
        }).ToList();
    }
    private PointF[] GetRoiPolygon(Size size){if(!Settings.RoiEnabled)return [new(0,0),new(size.Width-1,0),new(size.Width-1,size.Height-1),new(0,size.Height-1)];if(Settings.RoiPolygon.Count>=3)return Settings.RoiPolygon.Select(p=>new PointF((float)Math.Clamp(p.X,0,1)*(size.Width-1),(float)Math.Clamp(p.Y,0,1)*(size.Height-1))).ToArray();double l=Math.Clamp(Settings.RoiLeft,0,1),t=Math.Clamp(Settings.RoiTop,0,1),r=Math.Clamp(Settings.RoiRight,l+.01,1),b=Math.Clamp(Settings.RoiBottom,t+.01,1);return[new((float)(size.Width*l),(float)(size.Height*t)),new((float)(size.Width*r),(float)(size.Height*t)),new((float)(size.Width*r),(float)(size.Height*b)),new((float)(size.Width*l),(float)(size.Height*b))];}
    private static Rectangle GetPolygonBounds(PointF[] p,Size s){if(p.Length<3)return Rectangle.Empty;float minX=p.Min(x=>x.X),maxX=p.Max(x=>x.X),minY=p.Min(x=>x.Y),maxY=p.Max(x=>x.Y);int x=Math.Clamp((int)Math.Floor(minX),0,s.Width-1),y=Math.Clamp((int)Math.Floor(minY),0,s.Height-1);int x2=Math.Clamp((int)Math.Ceiling(maxX),x+1,s.Width),y2=Math.Clamp((int)Math.Ceiling(maxY),y+1,s.Height);return new(x,y,Math.Max(1,x2-x),Math.Max(1,y2-y));}
    private static Point[] ToLocalPolygon(PointF[] p,Rectangle b)=>p.Select(x=>new Point(Math.Clamp((int)Math.Round(x.X-b.X),0,Math.Max(0,b.Width-1)),Math.Clamp((int)Math.Round(x.Y-b.Y),0,Math.Max(0,b.Height-1)))).ToArray();
    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        Stop();
        foreach (var h in History) h.Crop.Dispose();
        foreach (var h in AnalysisHistory) h.Crop.Dispose();
        lock (_rawFrameGate)
        {
            _latestRawFrame?.Dispose();
            _latestRawFrame = null;
            _latestRawFrameSequence = 0;
        }
        lock (_overlayGate)
        {
            foreach (var overlay in _plateOverlay.Values) overlay.Crop?.Dispose();
            _plateOverlay.Clear();
            _analysisOverlay.Clear();
            _lastProcessingOverlays = [];
            _lastProcessingOverlaysUpdatedUtc = DateTime.MinValue;
        }
        lock (_analysisHistoryGate) { _analysisHistory.Clear(); }
        _historyCooldown.Clear();
        _pipelineCoordinator.Dispose();
        FrameSource.Dispose();
        lock (_previewFrameGate) _previewFrameReady.Dispose();
        GC.SuppressFinalize(this);
    }
}

internal static class CameraHistoryArchive
{
    private const int MaxEntriesPerCamera = 100;
    private static readonly object Gate = new();
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = false, PropertyNameCaseInsensitive = true };
    private static string FilePath => Path.Combine(AppContext.BaseDirectory, "history-archive.json");

    private sealed class Entry
    {
        public string CameraId { get; set; } = string.Empty;
        public string Kind { get; set; } = string.Empty;
        public string Text { get; set; } = string.Empty;
        public string Label { get; set; } = string.Empty;
        public float Confidence { get; set; }
        public DateTime Timestamp { get; set; }
        public string OwnerKey { get; set; } = string.Empty;
        public int? TrackId { get; set; }
        public int X { get; set; }
        public int Y { get; set; }
        public int Width { get; set; }
        public int Height { get; set; }
        public string? IdentityId { get; set; }
        public float Similarity { get; set; }
        public int PersonNumber { get; set; }
        public bool IsUnknown { get; set; }
        public bool Recognized { get; set; }
        public string CropBase64 { get; set; } = string.Empty;
    }

    public static bool TryAppendPlate(string cameraId, CameraRuntime.HistoryItem item)
    {
        return TryAppend(new Entry
        {
            CameraId = cameraId,
            Kind = "Plate",
            Text = item.Text,
            Label = item.Text,
            Confidence = item.Confidence,
            Timestamp = item.Timestamp,
            OwnerKey = item.OwnerKey,
            CropBase64 = EncodeCrop(item.Crop)
        });
    }

    public static bool TryAppendAnalysis(string cameraId, CameraRuntime.AnalysisHistoryItem item)
    {
        AnalysisDetection detection = item.Detection;
        string? identityId = detection.Metadata?.TryGetValue("IdentityId", out object? identityValue) == true
            ? identityValue as string
            : null;
        return TryAppend(new Entry
        {
            CameraId = cameraId,
            Kind = detection.Kind.ToString(),
            Label = detection.Label,
            Confidence = detection.Confidence,
            Timestamp = item.Timestamp,
            OwnerKey = GetOwnerKey(detection),
            TrackId = detection.TrackId,
            X = detection.Bounds.X,
            Y = detection.Bounds.Y,
            Width = detection.Bounds.Width,
            Height = detection.Bounds.Height,
            IdentityId = identityId,
            Similarity = GetFloat(detection, "Similarity"),
            PersonNumber = GetInt(detection, "PersonNumber"),
            IsUnknown = GetBool(detection, "IsUnknown"),
            Recognized = GetBool(detection, "Recognized"),
            CropBase64 = EncodeCrop(item.Crop)
        });
    }

    public static bool TryAppendFace(string cameraId, CameraRuntime.AnalysisHistoryItem item) => TryAppendAnalysis(cameraId, item);

    public static IReadOnlyList<CameraRuntime.HistoryItem> LoadPlate(string cameraId)
    {
        lock (Gate)
        {
            return ReadEntries()
                .Where(entry => entry.CameraId == cameraId && entry.Kind == "Plate")
                .OrderByDescending(entry => entry.Timestamp)
                .Select(entry => DecodeCrop(entry.CropBase64) is Bitmap crop
                    ? new CameraRuntime.HistoryItem(crop, entry.Text, entry.Confidence, entry.Timestamp, entry.OwnerKey)
                    : null)
                .Where(item => item is not null)
                .Cast<CameraRuntime.HistoryItem>()
                .ToArray();
        }
    }

    public static IReadOnlyList<CameraRuntime.AnalysisHistoryItem> LoadAnalysis(string cameraId, AnalysisKind? kind = null)
    {
        lock (Gate)
        {
            return ReadEntries()
                .Where(entry => entry.CameraId == cameraId && (kind is null || entry.Kind == kind.Value.ToString()))
                .OrderByDescending(entry => entry.Timestamp)
                .Select(entry =>
                {
                    Bitmap? crop = DecodeCrop(entry.CropBase64);
                    if (crop is null) return null;
                    AnalysisKind detectionKind = Enum.TryParse<AnalysisKind>(entry.Kind, true, out AnalysisKind parsed)
                        ? parsed
                        : AnalysisKind.Face;
                    var metadata = new Dictionary<string, object?>
                    {
                        ["IdentityId"] = entry.IdentityId,
                        ["Similarity"] = entry.Similarity,
                        ["PersonNumber"] = entry.PersonNumber,
                        ["IsUnknown"] = entry.IsUnknown,
                        ["Recognized"] = entry.Recognized,
                        ["Accepted"] = true
                    };
                    var detection = new AnalysisDetection(
                        detectionKind,
                        entry.Label,
                        entry.Confidence,
                        new Rectangle(entry.X, entry.Y, entry.Width, entry.Height),
                        entry.TrackId,
                        metadata);
                    return new CameraRuntime.AnalysisHistoryItem(crop, detection, entry.Timestamp);
                })
                .Where(item => item is not null)
                .Cast<CameraRuntime.AnalysisHistoryItem>()
                .ToArray();
        }
    }

    public static IReadOnlyList<CameraRuntime.AnalysisHistoryItem> LoadFace(string cameraId) => LoadAnalysis(cameraId, AnalysisKind.Face);
    public static IReadOnlyList<CameraRuntime.AnalysisHistoryItem> LoadPalm(string cameraId) => LoadAnalysis(cameraId, AnalysisKind.Palm);

    public static void Remove(string cameraId, DateTime? fromUtc, DateTime? toUtc)
    {
        lock (Gate)
        {
            List<Entry> entries = ReadEntries().ToList();
            entries.RemoveAll(entry => entry.CameraId == cameraId &&
                (!fromUtc.HasValue || entry.Timestamp.ToUniversalTime() >= fromUtc.Value) &&
                (!toUtc.HasValue || entry.Timestamp.ToUniversalTime() <= toUtc.Value));
            WriteEntries(entries);
        }
    }

    private static bool TryAppend(Entry entry)
    {
        if (string.IsNullOrWhiteSpace(entry.CropBase64)) return false;
        lock (Gate)
        {
            try
            {
                List<Entry> entries = ReadEntries().ToList();
                entries.Add(entry);
                List<Entry> cameraEntries = entries
                    .Where(item => item.CameraId == entry.CameraId)
                    .OrderByDescending(item => item.Timestamp)
                    .Take(MaxEntriesPerCamera)
                    .ToList();
                entries.RemoveAll(item => item.CameraId == entry.CameraId);
                entries.AddRange(cameraEntries);

                WriteEntries(entries);
                return true;
            }
            catch
            {
                return false;
            }
        }
    }

    private static IReadOnlyList<Entry> ReadEntries()
    {
        try
        {
            if (!File.Exists(FilePath)) return [];
            return JsonSerializer.Deserialize<List<Entry>>(File.ReadAllText(FilePath), JsonOptions) ?? [];
        }
        catch
        {
            return [];
        }
    }

    private static void WriteEntries(IReadOnlyList<Entry> entries)
    {
        string path = FilePath;
        string tempPath = path + ".tmp";
        File.WriteAllText(tempPath, JsonSerializer.Serialize(entries, JsonOptions), Encoding.UTF8);
        File.Move(tempPath, path, true);
    }

    private static string EncodeCrop(Bitmap bitmap)
    {
        try
        {
            using var stream = new MemoryStream();
            bitmap.Save(stream, ImageFormat.Jpeg);
            return Convert.ToBase64String(stream.ToArray());
        }
        catch
        {
            return string.Empty;
        }
    }

    private static Bitmap? DecodeCrop(string value)
    {
        try
        {
            using var stream = new MemoryStream(Convert.FromBase64String(value));
            using var source = new Bitmap(stream);
            return new Bitmap(source);
        }
        catch
        {
            return null;
        }
    }

    private static string GetOwnerKey(AnalysisDetection detection)
    {
        string roi = detection.Metadata?.TryGetValue("RoiName", out object? roiValue) == true &&
            roiValue is string roiName && !string.IsNullOrWhiteSpace(roiName)
            ? roiName
            : "camera-default";
        string processing = detection.Metadata?.TryGetValue("ProcessingItemId", out object? processingValue) == true &&
            processingValue is string processingId && !string.IsNullOrWhiteSpace(processingId)
            ? processingId
            : "camera-default";
        return $"{roi}:{processing}";
    }

    private static float GetFloat(AnalysisDetection detection, string key) =>
        detection.Metadata?.TryGetValue(key, out object? value) == true && value is not null
            ? Convert.ToSingle(value, System.Globalization.CultureInfo.InvariantCulture)
            : 0f;

    private static int GetInt(AnalysisDetection detection, string key) =>
        detection.Metadata?.TryGetValue(key, out object? value) == true && value is not null
            ? Convert.ToInt32(value, System.Globalization.CultureInfo.InvariantCulture)
            : 0;

    private static bool GetBool(AnalysisDetection detection, string key) =>
        detection.Metadata?.TryGetValue(key, out object? value) == true && value is bool flag && flag;
}



