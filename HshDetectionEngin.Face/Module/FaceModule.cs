using HshDetectionEngin.Licensing;

namespace HshDetectionEngin.Face;

public sealed class FaceModule
{
    private readonly IFaceIdentityStore? _database;
    private readonly LicenseValidationResult? _license;

    public const string Id = "face";
    public string DisplayName => "Face Detection, Tracking and Recognition";
    public string ProtectedModelDirectory => Path.Combine("Models", "Face");

    public FaceModule() { }

    public FaceModule(FaceDatabase database, LicenseValidationResult license)
        : this((IFaceIdentityStore)database, license)
    {
    }

    internal FaceModule(IFaceIdentityStore database, LicenseValidationResult license)
    {
        _database = database ?? throw new ArgumentNullException(nameof(database));
        _license = license ?? throw new ArgumentNullException(nameof(license));
    }

    public ProcessingModuleRegistration CreateRegistration()
    {
        if (_database is null || _license is null)
            throw new InvalidOperationException("FaceModule requires a database and license before registration.");

        return new ProcessingModuleRegistration(
            ProcessingType.Face,
            "Face detection",
            AnalysisKind.Face,
            (_, item) =>
            {
                FacePipeline? pipeline = CreatePipeline(item);
                return pipeline is null ? Array.Empty<IProcessingPipeline>() : [pipeline];
            },
            typeof(FaceProcessingOptions),
            "face",
            item =>
            {
                FaceProcessingOptions options = item.GetOptions<FaceProcessingOptions>();
                return new Dictionary<string, object?>(StringComparer.Ordinal)
                {
                    ["OverlayThreshold"] = options.Confidence,
                    ["FaceRecordConfidence"] = options.RecordConfidence,
                    ["FaceEventCooldownSeconds"] = options.EventCooldownSeconds
                };
            },
            availabilityMessage: _license.Allows(LicensedFeature.Face) ? null : _license.Message,
            recognizerFactory: definition =>
            {
                LicenseValidator.Require(_license, LicensedFeature.Face);
                return new FaceCompletionRecognizer(definition, _database);
            });
    }

    public FacePipeline? CreatePipeline(
        CameraProcessingSettings item,
        int? maxFpsOverride = null,
        bool requireRecognition = false)
    {
        if (_database is null || _license is null || !_license.Allows(LicensedFeature.Face))
            return null;

        FaceProcessingOptions options = item.GetOptions<FaceProcessingOptions>();
        string? modelPath = FaceModelPaths.Find(options.ModelFile);
        if (modelPath is null) return null;

        string? recognitionPath = FaceModelPaths.Find(options.RecognitionModelFile);
        if (requireRecognition && (!options.RecognitionEnabled || recognitionPath is null))
            return null;
        if (!options.RecognitionEnabled || recognitionPath is null || item.ExecutionMode == "TrackAndQueue")
            recognitionPath = string.Empty;

        // YuNet packages currently shipped with this module declare a fixed
        // 640x640 tensor. Older settings used 320 as an intermediate resize,
        // which reduced small-face detail before the image was enlarged back
        // to 640. Always honor the model's declared input at runtime.
        int modelInputSize = FaceModelInspector.TryGetSquareInputSize(options.ModelFile) ?? 640;

        return new FacePipeline(
            modelPath,
            options.Confidence,
            new FacePipelineOptions
            {
                InputWidth = modelInputSize,
                InputHeight = modelInputSize,
                ConfidenceThreshold = options.Confidence,
                MatchIouThreshold = options.MatchIou,
                MaxMisses = options.TrackMaxMisses,
                Preprocessing = FacePreprocessor.Parse(options.Preprocessing),
                MaxFps = maxFpsOverride ?? item.MaxFps,
                Threads = item.Threads,
                NmsThreshold = options.NmsThreshold,
                TopK = options.TopK,
                UnknownMatchThreshold = options.UnknownMatchThreshold,
                TrackOnly = item.ExecutionMode == "TrackAndQueue"
            },
            recognitionPath,
            _database,
            options.RecognitionThreshold,
            _license);
    }

    public FacePipeline CreatePipeline(
        string modelPath,
        float confidence = 0.8f,
        string? recognitionModelPath = null,
        FaceDatabase? database = null,
        float recognitionThreshold = 0.40f,
        LicenseValidationResult? license = null)
        => new(modelPath, confidence, recognitionModelPath: recognitionModelPath,
            database: database, recognitionThreshold: recognitionThreshold, license: license);
}
