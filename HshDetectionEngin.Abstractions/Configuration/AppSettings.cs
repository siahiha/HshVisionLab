using System.Text.Json;

namespace HshDetectionEngin;

public sealed class AppSettings
{
    // New multi-camera configuration. Each item is completely independent.
    public List<CameraSettings> Cameras { get; set; } = [];
    public string? SelectedCameraId { get; set; }

    // Legacy single-camera fields are retained so old settings.json files migrate cleanly.
    public string SourceUrl { get; set; } = "rtsp://192.168.1.100:554/stream";
    public string ModelFile { get; set; } = "best.onnx";
    public bool PlateEnabled { get; set; } = true;
    public string FaceModelFile { get; set; } = "face_yunet_2023mar.onnx";
    public bool FaceEnabled { get; set; }
    public int FaceInputSize { get; set; } = 320;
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
    public int DetectionOverlayHoldMs { get; set; } = 2500;
    public bool MotionGateEnabled { get; set; } = true;
    public int MotionFps { get; set; } = 8;
    public double MotionThreshold { get; set; } = 20;
    public double MotionChangedPercent { get; set; } = 0.7;
    public double MotionRoiScalePercent { get; set; } = 85;
    public int MotionHoldMs { get; set; } = 1200;
    public int ActiveDetectionFps { get; set; } = 8;
    public int IdleDetectionFps { get; set; } = 0;
    public double RoiLeft { get; set; } = 0;
    public double RoiTop { get; set; } = 0;
    public double RoiRight { get; set; } = 1;
    public double RoiBottom { get; set; } = 1;
    public bool RoiEnabled { get; set; } = true;
    public List<RoiPoint> RoiPolygon { get; set; } = [];
    public List<NamedRoi> Rois { get; set; } = [];
    public int TrackMaxMisses { get; set; } = 6;
    public string PlatePreprocessing { get; set; } = "Standard";

    private static string FilePath => Path.Combine(AppContext.BaseDirectory, "settings.json");
    private static readonly JsonSerializerOptions JsonOpts = new() { WriteIndented = true };

    public static AppSettings Load()
    {
        try
        {
            if (File.Exists(FilePath))
            {
                string json = File.ReadAllText(FilePath);
                var loaded = JsonSerializer.Deserialize<AppSettings>(json, JsonOpts) ?? new AppSettings();
                loaded.Cameras ??= [];
                using var document = JsonDocument.Parse(json);
                MigrateLegacyThreadSetting(document.RootElement, loaded);
                if (document.RootElement.TryGetProperty("Cameras", out JsonElement camerasElement) && camerasElement.ValueKind == JsonValueKind.Array)
                {
                    JsonElement[] cameraJson = camerasElement.EnumerateArray().ToArray();
                    for (int index = 0; index < loaded.Cameras.Count && index < cameraJson.Length; index++)
                    {
                        if (!cameraJson[index].TryGetProperty("ProcessingSchemaVersion", out _))
                        {
                            loaded.Cameras[index].ProcessingSchemaVersion = 0;
                        }
                    }
                }
                if (loaded.Cameras.Count == 0)
                {
                    var legacy = new CameraSettings
                    {
                        Name = "Camera 1",
                        SourceUrl = loaded.SourceUrl,
                        ModelFile = loaded.ModelFile,
                        PlateEnabled = loaded.PlateEnabled,
                        FaceModelFile = loaded.FaceModelFile,
                        FaceEnabled = loaded.FaceEnabled,
                        FaceInputSize = loaded.FaceInputSize,
                        FaceConfidence = loaded.FaceConfidence,
                        FaceMatchIou = loaded.FaceMatchIou,
                        FaceTrackMaxMisses = loaded.FaceTrackMaxMisses,
                        FaceRecordConfidence = loaded.FaceRecordConfidence,
                        FacePreprocessing = loaded.FacePreprocessing,
                        FaceMaxFps = loaded.FaceMaxFps,
                        FaceNmsThreshold = loaded.FaceNmsThreshold,
                        FaceTopK = loaded.FaceTopK,
                        FaceUnknownMatchThreshold = loaded.FaceUnknownMatchThreshold,
                        FaceEventCooldownSeconds = loaded.FaceEventCooldownSeconds,
                        FaceRecognitionEnabled = loaded.FaceRecognitionEnabled,
                        FaceRecognitionModelFile = loaded.FaceRecognitionModelFile,
                        FaceRecognitionThreshold = loaded.FaceRecognitionThreshold,
                        Transport = loaded.Transport,
                        ReconnectDelaySec = loaded.ReconnectDelaySec,
                        Confidence = loaded.Confidence,
                        NmsIoU = loaded.NmsIoU,
                        MaxFps = loaded.MaxFps,
                        InputSize = loaded.InputSize,
                        Threads = loaded.Threads,
                        DrawBoxes = loaded.DrawBoxes,
                        DetectionOverlayHoldMs = loaded.DetectionOverlayHoldMs,
                        MotionGateEnabled = loaded.MotionGateEnabled,
                        MotionFps = loaded.MotionFps,
                        MotionThreshold = loaded.MotionThreshold,
                        MotionChangedPercent = loaded.MotionChangedPercent,
                        MotionRoiScalePercent = loaded.MotionRoiScalePercent,
                        MotionHoldMs = loaded.MotionHoldMs,
                        ActiveDetectionFps = loaded.ActiveDetectionFps,
                        IdleDetectionFps = loaded.IdleDetectionFps,
                        RoiLeft = loaded.RoiLeft,
                        RoiTop = loaded.RoiTop,
                        RoiRight = loaded.RoiRight,
                        RoiBottom = loaded.RoiBottom,
                        RoiEnabled = loaded.RoiEnabled,
                        RoiPolygon = loaded.RoiPolygon ?? [],
                        Rois = loaded.Rois ?? [],
                        TrackMaxMisses = loaded.TrackMaxMisses,
                        PlatePreprocessing = loaded.PlatePreprocessing,
                        ProcessingSchemaVersion = 0
                    };
                    legacy.EnsureProcessingDefaults();
                    loaded.Cameras.Add(legacy);
                    loaded.SelectedCameraId = legacy.Id;
                }
                else
                {
                    foreach (var c in loaded.Cameras)
                    {
                        c.Id = string.IsNullOrWhiteSpace(c.Id) ? Guid.NewGuid().ToString("N") : c.Id;
                        c.FaceModelFile ??= "face_yunet_2023mar.onnx";
                        c.FaceInputSize = c.FaceInputSize <= 0 ? 640 : c.FaceInputSize;
                        c.FaceConfidence = c.FaceConfidence <= 0 ? 0.8f : c.FaceConfidence;
                        c.FaceRecordConfidence = c.FaceRecordConfidence <= 0 ? 0.8f : c.FaceRecordConfidence;
                        c.FaceRecognitionModelFile ??= "face_recognition_sface_2021dec.onnx";
                        c.FaceRecognitionThreshold = c.FaceRecognitionThreshold <= 0 ? 0.40f : c.FaceRecognitionThreshold;
                        c.FaceMatchIou = c.FaceMatchIou <= 0 ? 0.25f : c.FaceMatchIou;
                        c.FaceTrackMaxMisses = c.FaceTrackMaxMisses <= 0 ? 10 : c.FaceTrackMaxMisses;
                        c.FacePreprocessing ??= "None";
                        c.FaceMaxFps = c.FaceMaxFps <= 0 ? 8 : c.FaceMaxFps;
                        c.FaceNmsThreshold = c.FaceNmsThreshold <= 0 ? 0.3f : c.FaceNmsThreshold;
                        c.FaceTopK = c.FaceTopK <= 0 ? 5000 : c.FaceTopK;
                        c.FaceUnknownMatchThreshold = c.FaceUnknownMatchThreshold <= 0 ? 0.35f : c.FaceUnknownMatchThreshold;
                        c.FaceEventCooldownSeconds = c.FaceEventCooldownSeconds <= 0 ? 60 : c.FaceEventCooldownSeconds;
                        c.Rois ??= [];
                        c.RoiPolygon ??= [];
                        c.EnsureProcessingDefaults();
                    }
                    loaded.SelectedCameraId ??= loaded.Cameras[0].Id;
                }
                return loaded;
            }
        }
        catch { }

        return new AppSettings();
    }

    private static void MigrateLegacyThreadSetting(JsonElement root, AppSettings settings)
    {
        if (root.ValueKind != JsonValueKind.Object) return;

        if (root.TryGetProperty("FaceThreads", out JsonElement legacyRootThreads) &&
            !root.TryGetProperty("Threads", out _) && legacyRootThreads.TryGetInt32(out int rootThreads))
        {
            settings.Threads = rootThreads;
        }

        if (!root.TryGetProperty("Cameras", out JsonElement cameras) || cameras.ValueKind != JsonValueKind.Array)
            return;

        for (int i = 0; i < settings.Cameras.Count && i < cameras.GetArrayLength(); i++)
        {
            JsonElement camera = cameras[i];
            if (camera.ValueKind != JsonValueKind.Object || camera.TryGetProperty("Threads", out _))
                continue;
            if (camera.TryGetProperty("FaceThreads", out JsonElement legacyThreads) && legacyThreads.TryGetInt32(out int threads))
                settings.Cameras[i].Threads = threads;
        }
    }

    public void Save()
    {
        try { File.WriteAllText(FilePath, JsonSerializer.Serialize(this, JsonOpts)); }
        catch { }
    }
}
