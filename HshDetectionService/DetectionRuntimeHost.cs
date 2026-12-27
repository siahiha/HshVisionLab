using System.Collections.Concurrent;
using System.Diagnostics;
using System.Diagnostics.Metrics;
using System.Drawing;
using System.Drawing.Imaging;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Channels;
using Emgu.CV;
using Emgu.CV.CvEnum;
using HshDetectionEngin;
using HshDetectionEngin.Face;
using HshDetectionEngin.Identity;
using HshDetectionEngin.Licensing;
using HshDetectionEngin.Palm;
using HshDetectionEngin.Plate;
using Microsoft.AspNetCore.SignalR;

namespace HshDetectionService;

public sealed partial class DetectionRuntimeHost : IAsyncDisposable
{
    private static readonly Meter EventMeter = new("HshDetectionService.Events");
    private static readonly Histogram<double> QueueDuration = EventMeter.CreateHistogram<double>("event.queue.duration", "ms");
    private static readonly Histogram<double> RecordDuration = EventMeter.CreateHistogram<double>("event.record.duration", "ms");
    private static readonly Histogram<double> ArtifactDuration = EventMeter.CreateHistogram<double>("event.artifact.duration", "ms");
    private static readonly Histogram<double> HistorySendDuration = EventMeter.CreateHistogram<double>("event.history.send.duration", "ms");
    private readonly object _gate = new();
    // Camera controls may stop/join worker threads. Keep their lifetime lock
    // separate from the short dictionary lock used by preview callbacks.
    private readonly object _cameraControlGate = new();
    private readonly ServicePaths _paths;
    private readonly ServiceSettingsStore _settingsStore;
    private readonly EventStore _eventStore;
    private readonly ArtifactStore _artifactStore;
    private readonly ILogger<DetectionRuntimeHost> _logger;
    private readonly IHubContext<DetectionHub> _hub;
    private readonly WebRtcGateway _webrtc;
    private readonly Dictionary<string, Camera> _cameras = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, LatestFrameSlot> _latestFrames = new(StringComparer.OrdinalIgnoreCase);
    private Channel<DetectionWork> _eventQueue = CreateEventQueue(8);
    private readonly CancellationTokenSource _shutdown = new();
    private Task? _eventWorker;
    private FaceDatabase? _faceDatabase;
    private IdentityDatabase? _identityDatabase;
    private FaceModule? _faceModule;
    private PalmDatabase? _palmDatabase;
    private PalmModule? _palmModule;
    private ProcessingRegistry? _registry;
    private LicenseValidationResult? _license;
    private AppSettings _settings = new();
    private bool _started;
    private long _droppedEventCount;

    public DetectionRuntimeHost(
        ServicePaths paths,
        ServiceSettingsStore settingsStore,
        EventStore eventStore,
        ArtifactStore artifactStore,
        IHubContext<DetectionHub> hub,
        WebRtcGateway webrtc,
        ILogger<DetectionRuntimeHost> logger)
    {
        _paths = paths;
        _settingsStore = settingsStore;
        _eventStore = eventStore;
        _artifactStore = artifactStore;
        _hub = hub;
        _webrtc = webrtc;
        _logger = logger;
        _previewDemandTimer = new Timer(_ => RefreshPreviewDemand(), null, Timeout.Infinite, Timeout.Infinite);
        _webrtc.ViewerDemandChanged += UpdatePreviewDemand;
    }

    public ServicePaths Paths => _paths;
    public EventStore Events => _eventStore;
    public ArtifactStore Artifacts => _artifactStore;
    public FaceDatabase FaceDatabase => _faceDatabase ?? throw new InvalidOperationException("Identity database is not ready.");
    public IdentityDatabase IdentityDatabase => _identityDatabase ?? throw new InvalidOperationException("Identity database is not ready.");
    public FaceModule FaceModule => _faceModule ?? throw new InvalidOperationException("Face module is not ready.");
    public PalmDatabase PalmDatabase => _palmDatabase ?? throw new InvalidOperationException("Identity database is not ready.");
    public PalmModule PalmModule => _palmModule ?? throw new InvalidOperationException("Palm module is not ready.");
    public LicenseValidationResult License => _license ?? throw new InvalidOperationException("License is not ready.");
    public ProcessingRegistry ProcessingModules => _registry ?? throw new InvalidOperationException("Processing registry is not ready.");
    public bool IsReady { get; private set; }
    public string? ReadinessError { get; private set; }
    public long DroppedEventCount => Interlocked.Read(ref _droppedEventCount);

    public async Task StartAsync(CancellationToken cancellationToken)
    {
        lock (_cameraControlGate)
        {
            if (_started || _shutdown.IsCancellationRequested) return;
            _started = true;

            try
            {
                _paths.EnsureDirectories();
                _settings = _settingsStore.Detection;
                ServiceSettingsDocument service = _settingsStore.Service;
                _servicePreviewFps = Math.Clamp(service.Runtime?.PreviewFps ?? 15, 1, 15);
                _eventQueue = CreateEventQueue(service.Runtime?.MaxEventQueueLength ?? 8);
                _license = LicenseValidator.Load(_paths.LicensePath);
                _identityDatabase = IdentityDatabase.Load(_paths.IdentityDatabasePath, _paths.FaceDatabasePath, _paths.PalmDatabasePath);
                _faceDatabase = FaceDatabase.FromStore(_identityDatabase);
                _faceModule = new FaceModule(_faceDatabase, _license);
                _palmDatabase = PalmDatabase.FromStore(_identityDatabase);
                _palmModule = new PalmModule(_palmDatabase, _license);
                _registry = new ProcessingRegistry();
                _registry.Register(PlateModule.CreateRegistration(_license));
                _registry.Register(_faceModule.CreateRegistration());
                _registry.Register(_palmModule.CreateRegistration());

                _eventWorker = Task.Run(() => ProcessEventQueueAsync(_shutdown.Token), CancellationToken.None);
                _previewDemandTimer.Change(500, 500);
                foreach (CameraSettings cameraSettings in _settings.Cameras.ToArray())
                    AddOrReplaceCamera(cameraSettings, start: service.Runtime?.AutoStartCameras ?? true);

                IsReady = true;
                ReadinessError = null;
                _logger.LogInformation("Detection service runtime started with {CameraCount} cameras. License: {LicenseMessage}", _cameras.Count, _license.Message);
            }
            catch (Exception ex)
            {
                ReadinessError = ex.Message;
                _logger.LogError(ex, "Detection runtime failed to start.");
                throw;
            }
        }

        await Task.CompletedTask;
    }

    public async Task StopAsync(CancellationToken cancellationToken)
    {
        lock (_cameraControlGate)
        {
            if (_shutdown.IsCancellationRequested) return;
            IsReady = false;
            _webrtc.ViewerDemandChanged -= UpdatePreviewDemand;
            _previewDemandTimer.Change(Timeout.Infinite, Timeout.Infinite);
            _shutdown.Cancel();
            _eventQueue.Writer.TryComplete();

            Camera[] cameras;
            lock (_gate)
            {
                cameras = _cameras.Values.ToArray();
                _cameras.Clear();
            }
            foreach (Camera camera in cameras)
            {
                ClearPreviewDemand(camera.Settings.Id);
                DetachCamera(camera);
                try { camera.Stop(); }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, "Failed to stop camera {CameraId}.", camera.Settings.Id);
                }
                camera.Dispose();
            }

            foreach ((string _, LatestFrameSlot slot) in _latestFrames) slot.Dispose();
            _latestFrames.Clear();
            _snapshotDemandUntil.Clear();
        }
        if (_eventWorker is not null)
        {
            // The drained worker still owns accepted frames and writes to the store.
            await _eventWorker;
        }
        _identityDatabase?.Dispose();
        _eventStore.Dispose();
        _previewDemandTimer.Dispose();
        try { await MediaMtxRuntime.Shared.StopAsync().WaitAsync(TimeSpan.FromSeconds(5), cancellationToken); } catch { }
    }

    public IReadOnlyList<CameraStatusDto> GetCameraStatuses()
    {
        lock (_gate)
        {
            return _settings.Cameras.Select(settings =>
            {
                if (!_cameras.TryGetValue(settings.Id, out Camera? camera))
                {
                    int roiCount = settings.Rois.Count(roi => roi.Enabled);
                    int taskCount = settings.Rois
                        .Where(roi => roi.Enabled)
                        .SelectMany(roi => roi.Processing ?? [])
                        .Count(item => item.Enabled);
                    return new CameraStatusDto(settings.Id, settings.Name, settings.Enabled, false, 0, 0, 0, 0, 0,
                        settings.Enabled ? "Stopped" : "Disabled", roiCount, taskCount, 0,
                        settings.Enabled ? "NotConfigured" : "Disabled", settings.Enabled && MediaMtxRuntime.SupportsSource(settings.SourceUrl));
                }

                return new CameraStatusDto(
                    camera.Settings.Id,
                    camera.Settings.Name,
                    camera.Settings.Enabled,
                    camera.IsRunning,
                    camera.ProcessingFps,
                    camera.LastInferenceMs,
                    camera.DroppedFrames,
                    camera.LastFrameSize.Width,
                    camera.LastFrameSize.Height,
                    camera.IsRunning ? "Running" : "Stopped",
                    camera.ConfiguredRoiCount,
                    camera.ConfiguredTaskCount,
                    camera.ActivePipelineCount,
                    camera.ActivePipelineCount > 0
                        ? "Ready"
                        : camera.ConfiguredTaskCount > 0 ? "Unavailable" : "NotConfigured",
                    camera.Settings.Enabled && MediaMtxRuntime.SupportsSource(camera.Settings.SourceUrl));
            }).ToArray();
        }
    }

    public bool TryGetCamera(string cameraId, out Camera? camera)
    {
        lock (_gate) return _cameras.TryGetValue(cameraId, out camera);
    }

    public bool StartCamera(string cameraId)
    {
        lock (_cameraControlGate)
        {
            if (_shutdown.IsCancellationRequested || !TryGetCamera(cameraId, out Camera? camera) || camera is null)
                return false;
            if (!camera.Settings.Enabled) return false;
            UpdatePreviewDemand(cameraId);
            camera.Start();
            return true;
        }
    }

    public bool StopCamera(string cameraId)
    {
        lock (_cameraControlGate)
        {
            if (_shutdown.IsCancellationRequested) return false;
            Camera? camera;
            lock (_gate)
                if (!_cameras.Remove(cameraId, out camera)) return false;
            try
            {
                ClearPreviewDemand(cameraId);
                camera.Stop();
            }
            finally
            {
                // Preserve access to the stopped runtime, while preventing
                // offers and frame handoffs during its transition to stopped.
                lock (_gate) _cameras[cameraId] = camera;
            }
            return true;
        }
    }

    public bool RemoveCamera(string cameraId)
    {
        lock (_cameraControlGate)
        {
            if (_shutdown.IsCancellationRequested) return false;
            Camera? camera;
            lock (_gate)
            {
                if (!_cameras.Remove(cameraId, out camera)) return false;
                _settings.Cameras.RemoveAll(item => item.Id.Equals(cameraId, StringComparison.OrdinalIgnoreCase));
            }

            ClearPreviewDemand(cameraId);
            DetachCamera(camera);
            camera.Dispose();
            return true;
        }
    }

    public void AddOrReplaceCamera(CameraSettings settings, bool start)
    {
        ArgumentNullException.ThrowIfNull(settings);
        lock (_cameraControlGate)
        {
            if (_shutdown.IsCancellationRequested) return;
            settings.EnsureProcessingDefaults();
            if (string.IsNullOrWhiteSpace(settings.Id)) settings.Id = Guid.NewGuid().ToString("N");

            Camera? previous;
            lock (_gate) _cameras.Remove(settings.Id, out previous);
            ClearPreviewDemand(settings.Id);
            if (previous is not null)
            {
                DetachCamera(previous);
                try { previous.Stop(); } catch { }
                previous.Dispose();
            }

            lock (_gate)
            {
                _settings.Cameras.RemoveAll(item => item.Id.Equals(settings.Id, StringComparison.OrdinalIgnoreCase));
                _settings.Cameras.Add(settings);
            }
            if (settings.Enabled)
            {
                Camera camera = CreateCamera(settings);
                lock (_gate) _cameras[settings.Id] = camera;
                if (start) camera.Start();
            }
        }
    }

    public void ApplyDetectionSettings(AppSettings settings, bool startCameras)
    {
        ArgumentNullException.ThrowIfNull(settings);
        lock (_cameraControlGate)
        {
            if (_shutdown.IsCancellationRequested) return;
            _servicePreviewFps = Math.Clamp(_settingsStore.Service.Runtime?.PreviewFps ?? 15, 1, 15);
            settings.Cameras ??= [];
            foreach (CameraSettings camera in settings.Cameras) camera.EnsureProcessingDefaults();


            Camera[] previous;
            lock (_gate)
            {
                previous = _cameras.Values.ToArray();
                _cameras.Clear();
            }
            foreach (Camera camera in previous)
            {
                ClearPreviewDemand(camera.Settings.Id);
                DetachCamera(camera);
                try { camera.Stop(); } catch { }
                camera.Dispose();
            }
            lock (_gate) _settings = settings;
            foreach (string cameraId in _latestFrames.Keys.ToArray())
            {
                if (settings.Cameras.Any(camera => camera.Enabled && camera.Id.Equals(cameraId, StringComparison.OrdinalIgnoreCase)))
                    continue;
                if (_latestFrames.TryRemove(cameraId, out LatestFrameSlot? removed)) removed.Dispose();
            }
            foreach (CameraSettings cameraSettings in settings.Cameras.ToArray())
                AddOrReplaceCamera(cameraSettings, startCameras);
        }
    }

    public Bitmap? GetLatestFrame(string cameraId)
    {
        if (!TryGetCamera(cameraId, out Camera? camera) || camera is null || !camera.Settings.Enabled)
            return null;
        RequestSnapshotPreview(cameraId);
        if (!_latestFrames.TryGetValue(cameraId, out LatestFrameSlot? slot)) return null;
        return slot.TryClone(out _);
    }

    public bool TryGetLatestFrame(string cameraId, out Bitmap? frame, out long sequence)
    {
        if (!TryGetCamera(cameraId, out Camera? camera) || camera is null || !camera.Settings.Enabled)
        {
            frame = null;
            sequence = 0;
            return false;
        }
        RequestSnapshotPreview(cameraId);
        if (!_latestFrames.TryGetValue(cameraId, out LatestFrameSlot? slot))
        {
            frame = null;
            sequence = 0;
            return false;
        }
        frame = slot.TryClone(out sequence);
        return frame is not null;
    }

    public async Task<FaceSample> EnrollFaceSampleAsync(string personId, string? personName, byte[] image, string fileName, CancellationToken cancellationToken)
    {
        if (image.Length == 0) throw new InvalidDataException("Face image is empty.");
        CameraProcessingSettings processing = FindFaceProcessingSettings();
        using FacePipeline pipeline = FaceModule.CreatePipeline(processing, maxFpsOverride: 0, requireRecognition: true)
            ?? throw new InvalidOperationException("Face detection or recognition model is unavailable.");

        string temporaryPath = Path.Combine(Paths.MediaDirectory, $"enroll-{Guid.NewGuid():N}{Path.GetExtension(fileName)}");
        await File.WriteAllBytesAsync(temporaryPath, image, cancellationToken);
        try
        {
            using Mat source = CvInvoke.Imread(temporaryPath, ImreadModes.AnyColor);
            FaceEnrollment enrollment = pipeline.CreateEnrollment(source);
            FaceIdentity? person = FaceDatabase.Identities.FirstOrDefault(item => item.Id == personId);
            if (person is null && string.IsNullOrWhiteSpace(personName))
                throw new InvalidOperationException("A person id or name is required.");
            return FaceDatabase.RegisterSample(
                person?.Name ?? personName!, enrollment.Embedding, enrollment.FaceImage,
                Path.GetFileName(fileName), personId: person?.Id ?? personId,
                detectionConfidence: enrollment.DetectionConfidence);
        }
        finally
        {
            try { File.Delete(temporaryPath); } catch { }
        }
    }

    public async Task<PalmSample> EnrollPalmSampleAsync(string? personId, string? personName, byte[] image, string fileName, CancellationToken cancellationToken)
    {
        if (image.Length == 0) throw new InvalidDataException("Palm image is empty.");
        CameraProcessingSettings processing = FindPalmProcessingSettings();
        using PalmPipeline pipeline = PalmModule.CreatePipeline(processing, maxFpsOverride: 0, requireRecognition: true)
            ?? throw new InvalidOperationException("Palm detection or recognition model is unavailable.");

        string temporaryPath = Path.Combine(Paths.MediaDirectory, $"palm-enroll-{Guid.NewGuid():N}{Path.GetExtension(fileName)}");
        await File.WriteAllBytesAsync(temporaryPath, image, cancellationToken);
        try
        {
            using Mat source = CvInvoke.Imread(temporaryPath, ImreadModes.AnyColor);
            PalmEnrollment enrollment = pipeline.CreateEnrollment(source);
            PalmIdentity? person = string.IsNullOrWhiteSpace(personId) ? null : PalmDatabase.Identities.FirstOrDefault(item => item.Id == personId);
            if (person is null && string.IsNullOrWhiteSpace(personName))
                throw new InvalidOperationException("A palm owner id or name is required.");
            return PalmDatabase.RegisterSample(person?.Name ?? personName!, enrollment.Embedding, enrollment.PalmImage,
                Path.GetFileName(fileName), personId: person?.Id, detectionConfidence: enrollment.DetectionConfidence);
        }
        finally
        {
            try { File.Delete(temporaryPath); } catch { }
        }
    }

    private CameraProcessingSettings FindFaceProcessingSettings()
    {
        CameraProcessingSettings? item = _settings.Cameras
            .SelectMany(camera => camera.Rois.SelectMany(roi => roi.Processing))
            .FirstOrDefault(item => item.Enabled && item.Kind == ProcessingType.Face);
        return item ?? throw new InvalidOperationException("At least one enabled Face processing task is required for enrollment.");
    }

    private CameraProcessingSettings FindPalmProcessingSettings()
    {
        CameraProcessingSettings? item = _settings.Cameras
            .SelectMany(camera => camera.Rois.SelectMany(roi => roi.Processing))
            .FirstOrDefault(item => item.Enabled && item.Kind == ProcessingType.Palm);
        return item ?? throw new InvalidOperationException("At least one enabled Palm processing task is required for enrollment.");
    }

    private Camera CreateCamera(CameraSettings settings)
    {
        Camera camera = new(settings, processingRegistry: ProcessingModules, license: License);
        camera.ConfigurePreview(Size.Empty, enabled: false, maxFps: _servicePreviewFps);
        camera.FrameReady += Camera_FrameReady;
        camera.FrameResultsReady += Camera_FrameResultsReady;
        camera.RejectedPlateResultsReady += Camera_RejectedPlateResultsReady;
        camera.StatusChanged += Camera_StatusChanged;
        return camera;
    }

    private void DetachCamera(Camera camera)
    {
        camera.FrameReady -= Camera_FrameReady;
        camera.FrameResultsReady -= Camera_FrameResultsReady;
        camera.RejectedPlateResultsReady -= Camera_RejectedPlateResultsReady;
        camera.StatusChanged -= Camera_StatusChanged;
    }

    private void Camera_FrameReady(CameraRuntime camera, Bitmap frame)
    {
        bool retained = false;
        try
        {
            string cameraId = camera.Settings.Id;
            // The CameraRuntime preview worker is the display path for the
            // service WebRTC viewer. It already consumes the newest raw frame
            // independently of inference and applies the time-bounded overlay
            // snapshot before this event reaches the gateway.
            // Fence the bounded handoff against replacing a runtime under the
            // same id. Encoding and sending run outside this host lock.
            lock (_gate)
            {
                if (!_cameras.TryGetValue(cameraId, out Camera? current) || !ReferenceEquals(current, camera))
                    return;
                CameraRuntime.PreviewFrameTiming timing = camera.PreviewTiming;
                if (_webrtc.HasViewers(cameraId))
                    _webrtc.PushFrame(cameraId, frame, timing.Sequence, timing.ReceivedTimestamp);
                if (HasSnapshotDemand(cameraId))
                    retained = StoreSnapshot(cameraId, frame, timing.Sequence);
            }
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Failed to store latest frame for {CameraId}.", camera.Settings.Id);
        }
        finally
        {
            // The snapshot store may take ownership; the gateway only borrows
            // this bitmap and copies once into its bounded pending slot.
            if (!retained) frame.Dispose();
        }
    }

    private void Camera_FrameResultsReady(
        CameraRuntime camera,
        IReadOnlyList<AnalysisDetection> detections,
        Mat frame,
        DateTime observedAt,
        long sequence)
    {
        AnalysisDetection[] accepted = detections.Where(detection =>
            (detection.Kind == AnalysisKind.Plate || detection.Kind == AnalysisKind.Face || detection.Kind == AnalysisKind.Palm) && IsAccepted(detection)).ToArray();
        if (accepted.Length == 0) return;
        EnqueueDetections(camera, accepted, frame.ToBitmap(), observedAt, sequence);
    }

    private void Camera_RejectedPlateResultsReady(
        CameraRuntime camera,
        IReadOnlyList<AnalysisDetection> detections,
        Mat sourceFrame,
        DateTime observedAtUtc,
        long frameSequence)
    {
        var recording = _settingsStore.RejectedPlateRecording;
        if (!recording.Enabled) return;
        var eligible = detections.Where(item => item.Confidence >= recording.MinimumBoxConfidence).ToArray();
        if (eligible.Length > 0)
            EnqueueDetections(camera, eligible, sourceFrame.ToBitmap(), observedAtUtc, frameSequence);
    }

    private void EnqueueDetections(
        CameraRuntime camera,
        IReadOnlyList<AnalysisDetection> detections,
        Bitmap raw,
        DateTime timestamp,
        long frameSequence)
    {
        var current = new List<PendingComponent>(detections.Count);
        try
        {
            foreach (AnalysisDetection detection in detections)
            {
                Rectangle bounds = Rectangle.Intersect(detection.Bounds, new Rectangle(Point.Empty, raw.Size));
                if (bounds.Width <= 0 || bounds.Height <= 0) continue;
                // One shared owned frame per inference batch, never one full-frame
                // allocation per component. Association retains persisted IDs only.
                current.Add(new PendingComponent(detection,
                    bounds, raw,
                    frameSequence, timestamp));
            }
            if (current.Count == 0)
            {
                raw.Dispose();
                return;
            }
            var work = new DetectionWork(camera.Settings.Id, current, "Independent", camera.TrackingSessionId);
            if (!_eventQueue.Writer.TryWrite(work))
            {
                // Backpressure inference rather than dropping observations or
                // accumulating full-resolution frames. Capture still owns newest frame.
                try { _eventQueue.Writer.WriteAsync(work, _shutdown.Token).AsTask().GetAwaiter().GetResult(); }
                catch (OperationCanceledException)
                {
                    Interlocked.Increment(ref _droppedEventCount);
                    work.Dispose();
                }
                catch (ChannelClosedException)
                {
                    Interlocked.Increment(ref _droppedEventCount);
                    work.Dispose();
                }
            }
        }
        catch
        {
            raw.Dispose();
            throw;
        }
    }

    private static Channel<DetectionWork> CreateEventQueue(int configuredCapacity) =>
        Channel.CreateBounded<DetectionWork>(new BoundedChannelOptions(Math.Clamp(configuredCapacity, 1, 8))
        {
            SingleReader = true,
            SingleWriter = false,
            FullMode = BoundedChannelFullMode.Wait,
            AllowSynchronousContinuations = false
        });

    private void Camera_StatusChanged(CameraRuntime camera, string message, bool isError)
    {
        if (isError) _logger.LogWarning("Camera {CameraId}: {Message}", camera.Settings.Id, message);
        else _logger.LogInformation("Camera {CameraId}: {Message}", camera.Settings.Id, message);
    }

    private async Task ProcessEventQueueAsync(CancellationToken cancellationToken)
    {
        Task previousImages = Task.CompletedTask;
        await foreach (DetectionWork work in _eventQueue.Reader.ReadAllAsync())
        {
            QueueDuration.Record(Stopwatch.GetElapsedTime(work.EnqueuedAt).TotalMilliseconds);
            var batch = new EventBatch(work, _settingsStore.Service);
            try { await PersistRecordsAsync(batch, cancellationToken); }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to persist detection event for camera {CameraId}.", work.CameraId);
            }
            if (batch.Images.Count == 0 && batch.Scenarios.Count == 0)
            {
                work.Dispose();
                continue;
            }
            // Only one image writer owns a frame outside the capture queue. The
            // next batch can commit and reach the panel while this one encodes.
            await previousImages;
            previousImages = Task.Run(() => CompleteArtifactsAsync(batch, cancellationToken));
        }
        await previousImages;
    }

    private async Task PersistRecordsAsync(EventBatch batch, CancellationToken cancellationToken)
    {
        DetectionWork work = batch.Work;
        ServiceSettingsDocument service = batch.Settings;
        var observations = new List<DetectionEventEnvelope>();
        foreach (PendingComponent component in work.Components)
        {
            bool rejectedPlate = component.Detection.Kind == AnalysisKind.Plate && !IsAccepted(component.Detection);
            if (rejectedPlate)
            {
                // The recording switch or confidence floor may have changed since capture.
                var recording = _settingsStore.RejectedPlateRecording;
                if (!recording.Enabled || !CameraRuntime.IsRejectedPlateForHistory(component.Detection, recording.MinimumBoxConfidence))
                    continue;
            }
            string eventId = Guid.NewGuid().ToString("N");
            DetectionEventEnvelope observation = BuildEvent(work, [component], eventId, service);
            observation.RecordKind = rejectedPlate ? "RejectedPlate" : "Detection";
            if (rejectedPlate)
            {
                observation.EventType = "PlateRejected";
                observation.Scenario = string.Empty;
            }
            // Metadata is committed first so an artifact failure cannot erase the
            // diagnosis. Images remain owned solely by this observation.
            int cooldownSeconds = GetMetadataInt(component.Detection, "HistoryEventCooldownSeconds");
            if (component.Detection.Metadata?.ContainsKey("HistoryEventCooldownSeconds") != true)
                cooldownSeconds = GetMetadataInt(component.Detection, "FaceEventCooldownSeconds");
            long recordStart = Stopwatch.GetTimestamp();
            var write = rejectedPlate
                ? _eventStore.AppendRejectedPlate(observation, cooldownSeconds)
                : _eventStore.AppendObservation(observation, cooldownSeconds);
            RecordDuration.Record(Stopwatch.GetElapsedTime(recordStart).TotalMilliseconds);
            observation = write.Record;
            if (!rejectedPlate) observations.Add(observation);
            if (!write.Created) continue;
            batch.Images.Add((component, observation));
            await DeliverAsync(observation, rejectedPlate ? EventAudience.RejectedPlate : EventAudience.History, service.Triggers, cancellationToken);
        }

        if (observations.Count == 0) return;
        int window = service.HistorySubscription.Profiles.Count == 0 ? 0 :
            service.HistorySubscription.Profiles.Max(profile => Math.Clamp(profile.WindowMs, 0, 10_000));
        IReadOnlyList<DetectionEventEnvelope> recent = service.HistorySubscription.Profiles.Count == 0 ? [] :
            _eventStore.ReadObservations(work.CameraId, work.Timestamp.AddMilliseconds(-window));
        foreach (ClientSubscriptionProfile profile in service.HistorySubscription.Profiles)
            foreach (DetectionEventEnvelope anchor in observations)
            {
                DetectionEventEnvelope? scenario = ScenarioEngine.Complete(profile, anchor, recent, service.Association.RequireSameRoi);
                if (scenario is null || _eventStore.HasCompletion(scenario)) continue;
                string historyKey = ScenarioEngine.CooldownKey(scenario);
                var previousScenario = profile.CooldownSeconds > 0 ?
                    _eventStore.FindRecentHistoryRecord(historyKey, scenario.OccurredAtUtc.AddSeconds(-profile.CooldownSeconds)) : null;
                if (previousScenario is not null)
                {
                    _eventStore.TouchSighting(previousScenario, scenario.OccurredAtUtc, DetectionRepeatPolicy.FrameNumber(anchor), scenario.Source["processingSessionId"]?.ToString());
                    continue;
                }
                scenario.Source["notificationSuppressed"] = false;
                var matchingKeys = new JsonObject();
                var suppressedKeys = new JsonObject();
                foreach (TriggerDefinition trigger in service.Triggers)
                {
                    if (!TriggerTestEvaluator.Evaluate(trigger, scenario).Matched) continue;
                    string key = ScenarioEngine.TriggerKey(trigger, scenario);
                    if (trigger.CooldownSeconds > 0 && _eventStore.HasRecentTriggerEvent(trigger.Id, key, scenario.OccurredAtUtc.AddSeconds(-trigger.CooldownSeconds)))
                        suppressedKeys[trigger.Id] = key;
                    else matchingKeys[trigger.Id] = key;
                }
                scenario.Trigger = new JsonObject
                {
                    ["matched"] = matchingKeys.Count > 0,
                    ["cooldownApplied"] = suppressedKeys.Count > 0,
                    ["matchingTriggerIds"] = new JsonArray(matchingKeys.Select(pair => JsonValue.Create(pair.Key)).ToArray()),
                    ["suppressedTriggerIds"] = new JsonArray(suppressedKeys.Select(pair => JsonValue.Create(pair.Key)).ToArray()),
                    ["matchingTriggerKeys"] = matchingKeys,
                    ["suppressedTriggerKeys"] = suppressedKeys
                };
                long recordStart = Stopwatch.GetTimestamp();
                DetectionEventEnvelope stored = _eventStore.Append(scenario, historyKey, service.Invocations, awaitArtifacts: true);
                batch.Scenarios.Add(stored);
                _eventStore.TouchSighting(stored, scenario.OccurredAtUtc, DetectionRepeatPolicy.FrameNumber(anchor), scenario.Source["processingSessionId"]?.ToString());
                RecordDuration.Record(Stopwatch.GetElapsedTime(recordStart).TotalMilliseconds);
                await DeliverAsync(stored, EventAudience.History, service.Triggers, cancellationToken);
            }
    }

    private async Task CompleteArtifactsAsync(EventBatch batch, CancellationToken cancellationToken)
    {
        try
        {
            foreach (var (component, observation) in batch.Images)
            {
                long start = Stopwatch.GetTimestamp();
                try
                {
                    bool rejectedPlate = observation.RecordKind == "RejectedPlate";
                    if (rejectedPlate)
                    {
                        lock (_artifactStore.RejectedPlateImageGate)
                        {
                            if (!_eventStore.ExistsRejectedPlate(observation.EventId)) continue;
                            if (!SaveAndAttachImages(component, observation, batch.Settings.Retention.ArtifactDays, rejectedPlate))
                                continue;
                        }
                    }
                    else if (!SaveAndAttachImages(component, observation, batch.Settings.Retention.ArtifactDays, rejectedPlate))
                        continue;
                }
                catch (Exception)
                {
                    _logger.LogWarning("Failed to attach images to observation {Sequence}.", observation.Sequence);
                    continue;
                }
                finally { ArtifactDuration.Record(Stopwatch.GetElapsedTime(start).TotalMilliseconds); }
                var audience = observation.RecordKind == "RejectedPlate" ? EventAudience.RejectedPlate : EventAudience.Artifacts;
                await DeliverAsync(observation, audience, batch.Settings.Triggers, cancellationToken);
            }
            foreach (var stored in batch.Scenarios)
            {
                try
                {
                    var ready = _eventStore.Get(stored.EventId);
                    if (ready is null) continue;
                    await DeliverAsync(ready, EventAudience.Artifacts, batch.Settings.Triggers, cancellationToken);
                    await DeliverAsync(ready, EventAudience.Notifications, batch.Settings.Triggers, cancellationToken);
                }
                catch (Exception)
                {
                    _logger.LogWarning("Failed to read saved scenario {Sequence} for delivery.", stored.Sequence);
                }
                // Also release jobs on shutdown or a timeout before the hub
                // could enter its replay gate.
                finally { _eventStore.MarkArtifactsComplete(stored.Sequence); }
            }
        }
        finally { batch.Work.Dispose(); }
    }

    private bool SaveAndAttachImages(PendingComponent component, DetectionEventEnvelope observation, int retentionDays, bool rejectedPlate)
    {
        SaveObservationImages(component, observation, retentionDays);
        bool attached = rejectedPlate ? _eventStore.UpdateRejectedPlateArtifacts(observation) : _eventStore.UpdateObservationArtifacts(observation);
        if (!attached)
            _artifactStore.DeleteObservationArtifacts(observation.EventId, observation.OccurredAtUtc, rejectedPlate);
        return attached;
    }

    private void SaveObservationImages(PendingComponent component, DetectionEventEnvelope observation, int retentionDays)
    {
        DateTime retention = DateTime.UtcNow.AddDays(Math.Max(1, retentionDays));
        void Save(string type, Bitmap image)
        {
            var artifact = _artifactStore.SaveBitmap(observation.EventId, type, image, component.SourceFrameSequence,
                retention, observation.OccurredAtUtc, rejectedPlate: observation.RecordKind == "RejectedPlate");
            artifact.DetectionId = observation.Sequence;
            observation.Artifacts.Add(artifact);
        }
        try
        {
            Save("FullFrameRaw", component.FullFrame);
            string cropType = component.Detection.Kind switch { AnalysisKind.Face => "DetectionCrop", AnalysisKind.Palm => "PalmCrop", _ => "PlateCrop" };
            using var crop = component.FullFrame.Clone(component.Bounds, PixelFormat.Format24bppRgb);
            Save(cropType, crop);
            if (TryGetMetadataBytes(component.Detection, "AlignedFaceJpeg", out byte[]? alignedFace) && alignedFace is not null)
            {
                using var stream = new MemoryStream(alignedFace, false);
                using var aligned = new Bitmap(stream);
                Save("FaceAlignedCrop", aligned);
            }
        }
        catch (Exception)
        {
            _logger.LogWarning("Some images are unavailable for observation {Sequence}.", observation.Sequence);
        }
    }

    private async Task DeliverAsync(DetectionEventEnvelope record, EventAudience audience, IReadOnlyList<TriggerDefinition> triggers, CancellationToken cancellationToken)
    {
        if (cancellationToken.IsCancellationRequested) return;
        using var delivery = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        delivery.CancelAfter(TimeSpan.FromSeconds(2));
        long start = Stopwatch.GetTimestamp();
        try
        {
            await DetectionHub.PublishAsync(_hub, record, delivery.Token, triggers, audience,
                        releaseForReplay: audience == EventAudience.Notifications ? _eventStore : null);
        }
        catch (Exception)
        {
            _logger.LogWarning("Live delivery deferred for record {Sequence}; saved data remains available.", record.Sequence);
        }
        finally
        {
            if (audience == EventAudience.History)
                HistorySendDuration.Record(Stopwatch.GetElapsedTime(start).TotalMilliseconds);
        }
    }

    private DetectionEventEnvelope BuildEvent(
        DetectionWork work,
        IReadOnlyList<PendingComponent> components,
        string eventId,
        ServiceSettingsDocument service)
    {
        CameraSettings camera = _settings.Cameras.FirstOrDefault(item => item.Id.Equals(work.CameraId, StringComparison.OrdinalIgnoreCase)) ?? new CameraSettings { Id = work.CameraId };
        PendingComponent primary = components[0];
        string taskId = GetMetadataString(primary.Detection, "ProcessingItemId") ?? string.Empty;
        string taskName = GetMetadataString(primary.Detection, "ProcessingItemName") ?? string.Empty;
        string roiName = GetMetadataString(primary.Detection, "RoiName") ?? string.Empty;
        string roiId = GetMetadataString(primary.Detection, "RoiId") ?? string.Empty;
        bool hasPlate = components.Any(item => item.Detection.Kind == AnalysisKind.Plate);
        bool hasFace = components.Any(item => item.Detection.Kind == AnalysisKind.Face);
        bool hasPalm = components.Any(item => item.Detection.Kind == AnalysisKind.Palm);

        var envelope = new DetectionEventEnvelope
        {
            EventId = eventId,
            PayloadVersion = 2,
            EventType = hasPlate && hasFace && hasPalm
                ? "PlateFacePalmMatched"
                : hasPlate && hasFace
                    ? "PlateFaceMatched"
                    : hasPlate && hasPalm
                        ? "PlatePalmMatched"
                : hasFace
                    ? (IsUnknown(primary.Detection) ? "FaceUnknown" : "FaceRecognized")
                    : hasPalm
                        ? (IsUnknown(primary.Detection) ? "PalmUnknown" : "PalmRecognized")
                        : "PlateDetected",
            Scenario = hasPlate && hasFace && hasPalm
                ? "PlateFacePalmAssociation"
                : hasPlate && hasFace
                    ? "PlateFaceAssociation"
                    : hasPlate && hasPalm
                        ? "PlatePalmAssociation"
                        : hasFace ? "FaceRecognition" : hasPalm ? "PalmRecognition" : "PlateOnly",
            OccurredAtUtc = components.Min(item => item.Timestamp),
            ReceivedAtUtc = DateTime.UtcNow,
            Source = new JsonObject
            {
                ["serviceNodeId"] = service.ServiceNodeId,
                ["cameraId"] = camera.Id,
                ["cameraName"] = camera.Name,
                ["cameraCode"] = camera.CameraCode,
                ["taskId"] = taskId,
                ["taskName"] = taskName,
                ["taskIds"] = new JsonArray(components.Select(item => GetMetadataString(item.Detection, "ProcessingItemId")).Where(value => !string.IsNullOrWhiteSpace(value)).Distinct(StringComparer.OrdinalIgnoreCase).Select(value => JsonValue.Create(value)).ToArray()),
                ["roiId"] = roiId,
                ["roiName"] = roiName,
                ["roiIds"] = new JsonArray(components.Select(item => GetMetadataString(item.Detection, "RoiId")).Where(value => !string.IsNullOrWhiteSpace(value)).Distinct(StringComparer.OrdinalIgnoreCase).Select(value => JsonValue.Create(value)).ToArray()),
                ["sourceFrameSequence"] = primary.SourceFrameSequence,
                ["processingSessionId"] = work.ProcessingSessionId,
                ["sourceFrameSequences"] = new JsonArray(components.Select(item => JsonValue.Create(item.SourceFrameSequence)).Distinct().ToArray()),
                ["associationType"] = components.Count > 1 ? work.AssociationType : "Standalone",
                ["associationAgeMs"] = (int)Math.Max(0, Math.Round((components.Max(item => item.Timestamp) - components.Min(item => item.Timestamp)).TotalMilliseconds)),
                ["frameWidth"] = primary.FullFrame.Width,
                ["frameHeight"] = primary.FullFrame.Height
            },
            Trigger = new JsonObject { ["matched"] = false }
        };

        foreach (PendingComponent component in components)
        {
            string key = component.Detection.Kind switch
            {
                AnalysisKind.Face => "face",
                AnalysisKind.Palm => "palm",
                _ => "plate"
            };
            envelope.Components[key] = BuildDetectionComponent(component.Detection, component.FullFrame.Size);
            envelope.Components[key]["roiId"] = GetMetadataString(component.Detection, "RoiId") ?? "";
            envelope.Components[key]["processingTaskId"] = GetMetadataString(component.Detection, "ProcessingItemId") ?? "";
            envelope.Components[key]["trackingSessionId"] = work.ProcessingSessionId;
        }

        return envelope;
    }

    private static JsonObject BuildDetectionComponent(AnalysisDetection detection, Size frameSize)
    {
        JsonObject component = new()
        {
            ["componentId"] = Guid.NewGuid().ToString("N"),
            ["kind"] = detection.Kind.ToString(),
            ["status"] = IsAccepted(detection) ? "Accepted" : "Rejected",
            ["label"] = detection.Label,
            ["confidence"] = detection.Confidence,
            ["threshold"] = GetMetadataFloat(detection, "OverlayThreshold"),
            ["trackId"] = detection.TrackId,
            ["bounds"] = BoundsJson(detection.Bounds, frameSize)
        };
        if (GetMetadataString(detection, "IdentityId") is string repeatIdentity && !string.IsNullOrWhiteSpace(repeatIdentity))
            component["repeatIdentity"] = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(repeatIdentity)));

        if (detection.Kind == AnalysisKind.Face)
        {
            PopulateFaceComponent(component, detection);
        }
        else if (detection.Kind == AnalysisKind.Plate)
        {
            PopulatePlateComponent(component, detection);
        }
        else if (detection.Kind == AnalysisKind.Palm)
        {
            PopulatePalmComponent(component, detection);
        }

        return component;
    }

    private static void PopulateFaceComponent(JsonObject component, AnalysisDetection detection)
    {
        string? identityId = GetMetadataString(detection, "IdentityId");
        float similarity = GetMetadataFloat(detection, "Similarity");
        bool recognized = GetMetadataBool(detection, "Recognized");
        bool unknown = string.IsNullOrWhiteSpace(identityId) || detection.Label.StartsWith("Unknown", StringComparison.OrdinalIgnoreCase);
        component["label"] = !recognized ? "Face" : unknown ? "Unknown" : detection.Label;
        component["recognitionStatus"] = !recognized ? "NotAttempted" : unknown ? "Unknown" : "Matched";
        component["recognition"] = new JsonObject
        {
            ["personId"] = unknown || !recognized ? null : identityId,
            ["name"] = unknown || !recognized ? null : detection.Label,
            ["personNumber"] = unknown || !recognized ? 0 : GetMetadataInt(detection, "PersonNumber"),
            ["isUnknown"] = GetMetadataBool(detection, "IsUnknown") || unknown,
            ["similarity"] = recognized && !unknown ? similarity : null,
            ["minimumSimilarity"] = GetMetadataFloat(detection, "FaceRecordConfidence"),
            ["matchedSampleId"] = unknown || !recognized ? null : GetMetadataString(detection, "MatchedSampleId")
        };
    }

    private static void PopulatePlateComponent(JsonObject component, AnalysisDetection detection)
    {
        string? rejectionReason = GetMetadataString(detection, "RejectionReason");
        component["plateText"] = GetMetadataString(detection, "PlateText") ?? (rejectionReason is null ? detection.Label : "");
        if (rejectionReason is not null) component["rejectionReason"] = rejectionReason;
        component["plateConfidence"] = detection.Confidence;
        component["plateThreshold"] = GetMetadataFloat(detection, "Threshold");
        bool usesLatinAlphabet = GetMetadataString(detection, "PlateAlphabet") == "latin_plate";
        component["isValidIranianPlate"] = !usesLatinAlphabet && GetMetadataBool(detection, "Accepted");
        if (usesLatinAlphabet) component["plateAlphabet"] = "latin_plate";
        component["recognitionConfidence"] = GetMetadataFloat(detection, "RecognitionConfidence");
        component["recognitionModel"] = GetMetadataString(detection, "RecognitionModel");
        component["recognitionSource"] = GetMetadataString(detection, "RecognitionSource");
        component["ocrFallbackReason"] = GetMetadataString(detection, "OcrFallbackReason");
        component["vehicleColor"] = new JsonObject
        {
            ["color"] = GetMetadataString(detection, "VehicleColor"),
            ["status"] = GetMetadataString(detection, "VehicleColorStatus"),
            ["score"] = GetMetadataFloat(detection, "VehicleColorScore"),
            ["model"] = GetMetadataString(detection, "VehicleColorModel"),
            ["vehicleDetectorModel"] = GetMetadataString(detection, "VehicleColorVehicleDetectorModel"),
            ["vehicleDetectionScore"] = GetMetadataFloat(detection, "VehicleDetectionScore"),
            ["reason"] = GetMetadataString(detection, "VehicleColorReason"),
            ["cached"] = GetMetadataBool(detection, "VehicleColorCached"),
            ["sampledAt"] = GetMetadataNode(detection, "VehicleColorSampledAt"),
            ["bounds"] = GetMetadataNode(detection, "VehicleColorSampleBounds")
        };
        component["hasCharacterDetails"] = GetMetadataBool(detection, "HasCharacterDetails");
        component["characters"] = GetMetadataNode(detection, "Characters") ?? new JsonArray();
    }

    private static void PopulatePalmComponent(JsonObject component, AnalysisDetection detection)
    {
        string? identityId = GetMetadataString(detection, "IdentityId");
        float similarity = GetMetadataFloat(detection, "Similarity");
        bool recognized = GetMetadataBool(detection, "Recognized");
        bool unknown = string.IsNullOrWhiteSpace(identityId) || detection.Label.StartsWith("Unknown", StringComparison.OrdinalIgnoreCase);
        component["label"] = !recognized ? "Palm" : unknown ? "Unknown" : detection.Label;
        component["recognitionStatus"] = !recognized ? "NotAttempted" : unknown ? "Unknown" : "Matched";
        component["recognition"] = new JsonObject
        {
            ["personId"] = unknown || !recognized ? null : identityId,
            ["name"] = unknown || !recognized ? null : detection.Label,
            ["personNumber"] = unknown || !recognized ? 0 : GetMetadataInt(detection, "PersonNumber"),
            ["isUnknown"] = unknown,
            ["similarity"] = recognized && !unknown ? similarity : null,
            ["minimumSimilarity"] = GetMetadataFloat(detection, "PalmRecognitionThreshold"),
            ["matchedSampleId"] = unknown || !recognized ? null : GetMetadataString(detection, "MatchedSampleId")
        };
    }

    private static bool IsAccepted(AnalysisDetection detection)
    {
        // An explicit module decision is authoritative. In particular, an
        // invalid OCR plate may still have high detector confidence and belongs
        // in the independent rejected history.
        if (detection.Metadata?.TryGetValue("Accepted", out object? acceptedValue) == true &&
            acceptedValue is bool accepted)
            return accepted;

        return detection.Confidence >= GetMetadataFloat(detection, "OverlayThreshold");
    }

    private static bool IsUnknown(AnalysisDetection? detection) => detection is null || detection.Label.StartsWith("Unknown", StringComparison.OrdinalIgnoreCase);

    private static string? GetMetadataString(AnalysisDetection? detection, string key) => detection?.Metadata?.TryGetValue(key, out object? value) == true ? value?.ToString() : null;

    private static bool GetMetadataBool(AnalysisDetection? detection, string key) => detection?.Metadata?.TryGetValue(key, out object? value) == true && value is bool flag && flag;

    private static float GetMetadataFloat(AnalysisDetection? detection, string key) => detection?.Metadata?.TryGetValue(key, out object? value) == true ? Convert.ToSingle(value, System.Globalization.CultureInfo.InvariantCulture) : 0;

    private static int GetMetadataInt(AnalysisDetection? detection, string key) => detection?.Metadata?.TryGetValue(key, out object? value) == true ? Convert.ToInt32(value, System.Globalization.CultureInfo.InvariantCulture) : 0;

    private static bool TryGetMetadataBytes(AnalysisDetection? detection, string key, out byte[]? bytes)
    {
        bytes = detection?.Metadata?.TryGetValue(key, out object? value) == true ? value as byte[] : null;
        return bytes is { Length: > 0 };
    }

    private static JsonNode? GetMetadataNode(AnalysisDetection detection, string key)
    {
        if (detection.Metadata?.TryGetValue(key, out object? value) != true || value is null)
            return null;
        return JsonSerializer.SerializeToNode(value, ServiceJson.Options);
    }

    private static JsonObject BoundsJson(Rectangle bounds, Size frameSize)
    {
        float width = Math.Max(1, frameSize.Width);
        float height = Math.Max(1, frameSize.Height);
        return new JsonObject
        {
            ["x"] = bounds.X,
            ["y"] = bounds.Y,
            ["width"] = bounds.Width,
            ["height"] = bounds.Height,
            ["xNormalized"] = bounds.X / width,
            ["yNormalized"] = bounds.Y / height,
            ["widthNormalized"] = bounds.Width / width,
            ["heightNormalized"] = bounds.Height / height
        };
    }

    public ValueTask DisposeAsync() => new(StopAsync(CancellationToken.None));

    private sealed class PendingComponent
    {
        public PendingComponent(
            AnalysisDetection detection,
            Rectangle bounds,
            Bitmap fullFrame,
            long sourceFrameSequence,
            DateTime timestamp)
        {
            Detection = detection;
            Bounds = bounds;
            FullFrame = fullFrame;
            SourceFrameSequence = sourceFrameSequence;
            Timestamp = timestamp;
        }

        public AnalysisDetection Detection { get; }
        public Rectangle Bounds { get; }
        public Bitmap FullFrame { get; }
        public long SourceFrameSequence { get; }
        public DateTime Timestamp { get; }
    }

    private sealed record EventBatch(DetectionWork Work, ServiceSettingsDocument Settings)
    {
        public List<(PendingComponent Component, DetectionEventEnvelope Observation)> Images { get; } = [];
        public List<DetectionEventEnvelope> Scenarios { get; } = [];
    }

    private sealed class DetectionWork : IDisposable
    {
        public DetectionWork(string cameraId, IReadOnlyList<PendingComponent> components, string associationType, string processingSessionId)
        {
            CameraId = cameraId;
            Components = components;
            AssociationType = associationType;
            ProcessingSessionId = processingSessionId;
            Timestamp = components.Min(item => item.Timestamp);
        }

        public string CameraId { get; }
        public long EnqueuedAt { get; } = Stopwatch.GetTimestamp();
        public IReadOnlyList<PendingComponent> Components { get; }
        public string AssociationType { get; }
        public string ProcessingSessionId { get; }
        public DateTime Timestamp { get; }

        public void Dispose()
        {
            if (Components.Count > 0) Components[0].FullFrame.Dispose();
        }
    }

    private sealed class LatestFrameSlot : IDisposable
    {
        private readonly object _gate = new();
        private Bitmap? _frame;
        private long _sequence;

        public LatestFrameSlot(Bitmap frame, long sequence)
        {
            _frame = frame;
            _sequence = sequence;
        }

        public long Sequence { get { lock (_gate) return _sequence; } }

        public bool TryReplace(Bitmap frame, long sequence)
        {
            Bitmap? old;
            lock (_gate)
            {
                if (_frame is null) return false;
                old = _frame;
                _frame = frame;
                _sequence = sequence;
            }
            old.Dispose();
            return true;
        }

        public Bitmap? TryClone(out long sequence)
        {
            lock (_gate)
            {
                sequence = _sequence;
                return _frame is null ? null : new Bitmap(_frame);
            }
        }

        public void Dispose()
        {
            Bitmap? old;
            lock (_gate)
            {
                old = _frame;
                _frame = null;
            }
            old?.Dispose();
        }
    }
}
