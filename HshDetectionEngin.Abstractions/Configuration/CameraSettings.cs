using System.Text.Json;
using System.Text.Json.Nodes;

namespace HshDetectionEngin;

/// <summary>All settings that belong to one camera. Every camera owns an independent instance.</summary>
public class CameraSettings
{
    public const int ProcessingSchemaVersionCurrent = 3;

    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Name { get; set; } = "Camera 1";
    /// <summary>When false, this camera is kept in configuration but has no runtime, capture, processing, or stream.</summary>
    public bool Enabled { get; set; } = true;
    /// <summary>Optional stable code used by external integrations.</summary>
    public string CameraCode { get; set; } = string.Empty;
    public string SourceUrl { get; set; } = "rtsp://192.168.1.100:554/stream";
    public string ModelFile { get; set; } = "best.onnx";
    public bool PlateEnabled { get; set; } = true;
    public List<CameraProcessingSettings> Processing { get; set; } = [];
    public List<RecognitionDefinition> RecognitionDefinitions { get; set; } = [];
    public TrackingCompletionSettings TrackingCompletion { get; set; } = new();
    public string FaceModelFile { get; set; } = "face_yunet_2023mar.onnx";
    public bool FaceEnabled { get; set; }
    public int FaceInputSize { get; set; } = 640;
    public float FaceConfidence { get; set; } = 0.8f;
    public float FaceRecordConfidence { get; set; } = 0.8f;
    public bool FaceRecognitionEnabled { get; set; } = true;
    public string FaceRecognitionModelFile { get; set; } = "face_recognition_sface_2021dec.onnx";
    public float FaceRecognitionThreshold { get; set; } = 0.40f;
    public float FaceMatchIou { get; set; } = 0.25f;
    public int FaceTrackMaxMisses { get; set; } = 10;
    public string FacePreprocessing { get; set; } = "None";
    public int FaceMaxFps { get; set; } = 8;
    public float FaceNmsThreshold { get; set; } = 0.3f;
    public int FaceTopK { get; set; } = 5000;
    public float FaceUnknownMatchThreshold { get; set; } = 0.35f;
    public int FaceEventCooldownSeconds { get; set; } = 60;
    public string Transport { get; set; } = "TCP";
    public int ReconnectDelaySec { get; set; } = 3;
    public float Confidence { get; set; } = 0.35f;
    public float NmsIoU { get; set; } = 0.45f;
    public int MaxFps { get; set; } = 8;
    public int InputSize { get; set; } = 416;
    public int Threads { get; set; } = 1;
    public bool DrawBoxes { get; set; } = true;
    /// <summary>How long the latest detection overlay remains visible, in milliseconds.</summary>
    public int DetectionOverlayHoldMs { get; set; } = 2500;
    public bool MotionGateEnabled { get; set; } = true;
    public int MotionFps { get; set; } = 8;
    public double MotionThreshold { get; set; } = 20;
    public double MotionChangedPercent { get; set; } = 0.7;
    /// <summary>Motion polygon scale relative to the detection ROI. 100 = same size.</summary>
    public double MotionRoiScalePercent { get; set; } = 85;
    public int MotionHoldMs { get; set; } = 1200;
    public int ActiveDetectionFps { get; set; } = 8;
    public int IdleDetectionFps { get; set; } = 0;
    public double RoiLeft { get; set; } = 0.0;
    public double RoiTop { get; set; } = 0.0;
    public double RoiRight { get; set; } = 1.0;
    public double RoiBottom { get; set; } = 1.0;
    public bool RoiEnabled { get; set; } = true;
    public List<RoiPoint> RoiPolygon { get; set; } = [];
    public List<NamedRoi> Rois { get; set; } = [];
    public int TrackMaxMisses { get; set; } = 6;
    public string PlatePreprocessing { get; set; } = "Standard";
    public int ProcessingSchemaVersion { get; set; } = ProcessingSchemaVersionCurrent;

    public CameraSettings Clone()
    {
        var json = JsonSerializer.Serialize(this, JsonOpts);
        return JsonSerializer.Deserialize<CameraSettings>(json, JsonOpts) ?? new CameraSettings();
    }

    public void EnsureProcessingDefaults()
    {
        RecognitionDefinitions ??= [];
        EnsureTrackingSampleDefaults();
        CameraCode = CameraCode?.Trim() ?? string.Empty;
        Processing ??= [];
        Rois ??= [];
        RoiPolygon ??= [];
        NormalizeProcessingItems(Processing);
        NormalizeRois();

        bool needsSchemaMigration = ProcessingSchemaVersion < ProcessingSchemaVersionCurrent;
        EnsureLegacyRoi();
        MoveCameraProcessingToRois();
        if (needsSchemaMigration)
            MigrateLegacyRoiProcessing();

        ProcessingSchemaVersion = ProcessingSchemaVersionCurrent;
        UpdateProcessingFlags();
    }

    private void EnsureTrackingSampleDefaults()
    {
        TrackingCompletion ??= new();
        TrackingCompletion.SampleTypes ??= [];
        foreach (AnalysisKind kind in new[] { AnalysisKind.Face, AnalysisKind.Plate })
        {
            if (!TrackingCompletion.SampleTypes.Any(type => type.Kind == kind))
            {
                TrackingCompletion.SampleTypes.Add(new SampleBufferSettings
                {
                    Kind = kind,
                    Capacity = kind == AnalysisKind.Face ? 32 : 64
                });
            }
        }
    }

    private void NormalizeRois()
    {
        // ROI names are the configuration key used by older clients and are
        // still exposed in event metadata. Normalize them here so an empty or
        // duplicated name can never disconnect a web ROI from its pipeline.
        var usedRoiNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (int roiIndex = 0; roiIndex < Rois.Count; roiIndex++)
        {
            NamedRoi roi = Rois[roiIndex];
            roi.Id = string.IsNullOrWhiteSpace(roi.Id) ? Guid.NewGuid().ToString("N") : roi.Id;
            string requestedName = string.IsNullOrWhiteSpace(roi.Name) ? $"ROI {roiIndex + 1}" : roi.Name.Trim();
            string normalizedName = requestedName;
            int suffix = 2;
            while (!usedRoiNames.Add(normalizedName))
                normalizedName = $"{requestedName} ({suffix++})";
            roi.Name = normalizedName;
            roi.ProcessingMode = RoiProcessingModes.Normalize(roi.ProcessingMode);
            roi.Processing ??= [];
            NormalizeProcessingItems(roi.Processing);
        }
    }

    private void EnsureLegacyRoi()
    {
        bool hasLegacyProcessing = Processing.Count > 0;

        // Older files stored the detection polygon directly on CameraSettings.
        // Materialize it before migrating camera-level processing so the legacy
        // processing items can be attached to the same named ROI. If an old
        // processing list has no polygon, preserve its behavior with the old
        // rectangle/full-frame bounds instead of dropping the list.
        if (Rois.Count == 0 && (hasLegacyProcessing || RoiPolygon.Count >= 3))
        {
            List<RoiPoint> points = RoiPolygon
                .Where(point => point is not null)
                .Select(point => new RoiPoint(Math.Clamp(point.X, 0, 1), Math.Clamp(point.Y, 0, 1)))
                .ToList();
            if (points.Count < 3 && hasLegacyProcessing)
            {
                double left = Math.Clamp(RoiLeft, 0, 0.98);
                double top = Math.Clamp(RoiTop, 0, 0.98);
                double right = Math.Clamp(RoiRight, left + 0.01, 1);
                double bottom = Math.Clamp(RoiBottom, top + 0.01, 1);
                points =
                [
                    new RoiPoint(left, top),
                    new RoiPoint(right, top),
                    new RoiPoint(right, bottom),
                    new RoiPoint(left, bottom)
                ];
            }

            if (points.Count >= 3)
            {
                Rois.Add(new NamedRoi
                {
                    Name = "ROI 1",
                    Enabled = RoiEnabled,
                    Points = points
                });
            }
        }
    }

    private void MoveCameraProcessingToRois()
    {
        // Processing is now ROI-only. Migrate any old camera-level list to the
        // existing ROIs, then remove it so a camera without an ROI never runs
        // inference on the full frame.
        if (Processing.Count > 0)
        {
            CameraProcessingSettings[] legacyProcessing = Processing
                .Where(item => item is not null)
                .Select(CloneProcessingItem)
                .ToArray();

            if (Rois.Count > 0 && legacyProcessing.Length > 0)
            {
                foreach (NamedRoi roi in Rois)
                {
                    roi.Processing ??= [];
                    foreach (CameraProcessingSettings item in legacyProcessing)
                    {
                        if (!roi.Processing.Any(existing => existing.Id == item.Id))
                        {
                            roi.Processing.Add(item.Clone());
                        }
                    }
                }

                // Only clear the old list after every item has a destination.
                Processing.Clear();
            }
        }
    }

    private void MigrateLegacyRoiProcessing()
    {
        CameraProcessingSettings[] legacyDefaults = [];
        if (PlateEnabled)
            legacyDefaults = [CreateProcessingItem(ProcessingType.Plate)];
        if (FaceEnabled)
            legacyDefaults = [.. legacyDefaults, CreateProcessingItem(ProcessingType.Face)];

        foreach (NamedRoi roi in Rois)
        {
            roi.Processing ??= [];
            if (roi.Processing.Count == 0 && legacyDefaults.Length > 0)
            {
                roi.Processing = legacyDefaults.Select(item => item.Clone()).ToList();
            }

            for (int index = 0; index < roi.Processing.Count; index++)
            {
                roi.Processing[index] = CloneProcessingItem(roi.Processing[index]);
            }
        }
    }

    private void UpdateProcessingFlags()
    {
        foreach (NamedRoi roi in Rois)
        {
            roi.Processing ??= [];
        }

        bool anyPlate = Processing.Concat(Rois.SelectMany(roi => roi.Processing))
            .Any(item => item.Enabled && item.Kind == ProcessingType.Plate);
        bool anyFace = Processing.Concat(Rois.SelectMany(roi => roi.Processing))
            .Any(item => item.Enabled && item.Kind == ProcessingType.Face);
        PlateEnabled = anyPlate;
        FaceEnabled = anyFace;
    }

    private void NormalizeProcessingItems(List<CameraProcessingSettings> items)
    {
        foreach (CameraProcessingSettings item in items.Where(item => item is not null))
        {
            item.Options ??= [];
            item.Type = NormalizeProcessingType(item.Type);
            item.Name = string.IsNullOrWhiteSpace(item.Name)
                ? item.Kind == ProcessingType.Face ? "Face detection"
                    : item.Kind == ProcessingType.Palm ? "Palm detection and recognition"
                    : "Plate detection"
                : item.Name.Trim();
            item.MaxFps = Math.Clamp(
                item.MaxFps <= 0 ? item.Kind == ProcessingType.Face ? FaceMaxFps : MaxFps : item.MaxFps,
                1,
                60);
            item.Threads = Math.Clamp(item.Threads <= 0 ? Threads : item.Threads, 1, 8);
            item.MigrateLegacyOptions();
        }
    }

    private static string NormalizeProcessingType(string? value)
    {
        ProcessingType parsed = ProcessingType.Parse(value);
        if (parsed == ProcessingType.Face) return ProcessingType.Face.Value;
        if (parsed == ProcessingType.Palm) return ProcessingType.Palm.Value;
        if (parsed == ProcessingType.Plate || string.IsNullOrWhiteSpace(parsed.Value))
            return ProcessingType.Plate.Value;
        return parsed.Value;
    }

    private static CameraProcessingSettings CloneProcessingItem(CameraProcessingSettings item)
    {
        // A legacy processing item already contains the user's model and
        // thresholds. Migration must preserve those values; camera settings
        // are used only when a brand-new item is created below.
        return item.Clone();
    }

    public CameraProcessingSettings CreateProcessingItem(ProcessingType type, string? name = null)
    {
        ProcessingType normalizedType = string.IsNullOrWhiteSpace(type.Value) ? ProcessingType.Plate : type;
        bool face = normalizedType == ProcessingType.Face;
        bool palm = normalizedType == ProcessingType.Palm;
        return new CameraProcessingSettings
        {
            Type = normalizedType.Value,
            Name = name ?? (face ? "Face detection" : palm ? "Palm detection and recognition" : normalizedType.Value),
            Enabled = true,
            MaxFps = face ? FaceMaxFps : MaxFps,
            Threads = Threads,
            Options = face
                ? CreateFaceProcessingOptions()
                : palm
                    ? CreatePalmProcessingOptions()
                : normalizedType == ProcessingType.Plate
                    ? CreatePlateProcessingOptions()
                    : []
        };
    }

    private JsonObject CreatePlateProcessingOptions() =>
        JsonSerializer.SerializeToNode(new PlateProcessingOptions
        {
            ModelFile = ModelFile,
            InputSize = InputSize,
            Preprocessing = PlatePreprocessing,
            Confidence = Confidence,
            NmsIoU = NmsIoU,
            TrackMaxMisses = TrackMaxMisses
        }, JsonOpts)?.AsObject() ?? [];

    private JsonObject CreateFaceProcessingOptions() =>
        JsonSerializer.SerializeToNode(new FaceProcessingOptions
        {
            ModelFile = FaceModelFile,
            InputSize = FaceInputSize,
            Preprocessing = FacePreprocessing,
            Confidence = FaceConfidence,
            RecordConfidence = FaceRecordConfidence,
            RecognitionEnabled = FaceRecognitionEnabled,
            RecognitionModelFile = FaceRecognitionModelFile,
            RecognitionThreshold = FaceRecognitionThreshold,
            MatchIou = FaceMatchIou,
            TrackMaxMisses = FaceTrackMaxMisses,
            NmsThreshold = FaceNmsThreshold,
            TopK = FaceTopK,
            UnknownMatchThreshold = FaceUnknownMatchThreshold,
            EventCooldownSeconds = FaceEventCooldownSeconds
        }, JsonOpts)?.AsObject() ?? [];

    private JsonObject CreatePalmProcessingOptions() =>
        JsonSerializer.SerializeToNode(new PalmProcessingOptions(), JsonOpts)?.AsObject() ?? [];

    public CameraSettings CreateEffectiveSettings(CameraProcessingSettings item)
    {
        CameraSettings effective = Clone();
        effective.MaxFps = item.MaxFps;
        effective.Threads = item.Threads;
        if (item.Kind == ProcessingType.Face)
        {
            FaceProcessingOptions face = item.GetOptions<FaceProcessingOptions>();
            effective.FaceModelFile = face.ModelFile;
            effective.FaceInputSize = face.InputSize;
            effective.FacePreprocessing = face.Preprocessing;
            effective.FaceConfidence = face.Confidence;
            effective.FaceRecordConfidence = face.RecordConfidence;
            effective.FaceRecognitionEnabled = face.RecognitionEnabled;
            effective.FaceRecognitionModelFile = face.RecognitionModelFile;
            effective.FaceRecognitionThreshold = face.RecognitionThreshold;
            effective.FaceMatchIou = face.MatchIou;
            effective.FaceTrackMaxMisses = face.TrackMaxMisses;
            effective.FaceNmsThreshold = face.NmsThreshold;
            effective.FaceTopK = face.TopK;
            effective.FaceUnknownMatchThreshold = face.UnknownMatchThreshold;
            effective.FaceEventCooldownSeconds = face.EventCooldownSeconds;
        }
        else
        {
            PlateProcessingOptions plate = item.GetOptions<PlateProcessingOptions>();
            effective.ModelFile = plate.ModelFile;
            effective.InputSize = plate.InputSize;
            effective.PlatePreprocessing = plate.Preprocessing;
            effective.Confidence = plate.Confidence;
            effective.NmsIoU = plate.NmsIoU;
            effective.TrackMaxMisses = plate.TrackMaxMisses;
        }
        return effective;
    }

    public List<CameraProcessingSettings> CreateRoiProcessingDefaults()
    {
        return Processing
            .Select(item => item.Clone())
            .ToList();
    }

    public IReadOnlyList<CameraProcessingSettings> GetProcessingForTarget(string targetName)
    {
        return Rois.FirstOrDefault(roi => roi.Name.Equals(targetName, StringComparison.OrdinalIgnoreCase))?.Processing ?? [];
    }

    public bool IsProcessingEnabledForRoi(string roiName, ProcessingType type)
    {
        if (Rois.Count == 0)
        {
            return Processing.Any(item => item.Enabled &&
                item.Kind == type);
        }

        NamedRoi? roi = Rois.FirstOrDefault(item =>
            item.Name.Equals(roiName, StringComparison.OrdinalIgnoreCase));
        return roi is not null && roi.Processing.Any(item => item.Enabled &&
            item.Kind == type);
    }

    private static readonly JsonSerializerOptions JsonOpts = new() { WriteIndented = true };
}
