namespace HshDetectionEngin;

/// <summary>Simple adapter for registering a pipeline factory without adding boilerplate.</summary>
public sealed class ProcessingModuleRegistration : IProcessingModule
{
    private readonly Func<ProcessingCreationContext, CameraProcessingSettings, IEnumerable<IProcessingPipeline>> _factory;
    private readonly Func<CameraProcessingSettings, IReadOnlyDictionary<string, object?>>? _metadataFactory;
    private readonly Func<RecognitionDefinition, IRecognitionProcessor>? _recognizerFactory;

    public ProcessingType Type { get; }
    public string DisplayName { get; }
    public AnalysisKind Kind { get; }
    public Type? OptionsType { get; }
    public string EditorKey { get; }
    public string? AvailabilityMessage { get; }

    public ProcessingModuleRegistration(
        ProcessingType type,
        string displayName,
        AnalysisKind kind,
        Func<ProcessingCreationContext, CameraProcessingSettings, IEnumerable<IProcessingPipeline>> factory,
        Type? optionsType = null,
        string editorKey = "options",
        Func<CameraProcessingSettings, IReadOnlyDictionary<string, object?>>? metadataFactory = null,
        string? availabilityMessage = null,
        Func<RecognitionDefinition, IRecognitionProcessor>? recognizerFactory = null)
    {
        if (string.IsNullOrWhiteSpace(type.Value))
            throw new ArgumentException("A processing module type is required.", nameof(type));
        if (string.IsNullOrWhiteSpace(displayName))
            throw new ArgumentException("A processing module display name is required.", nameof(displayName));

        Type = type;
        DisplayName = displayName.Trim();
        Kind = kind;
        OptionsType = optionsType;
        EditorKey = string.IsNullOrWhiteSpace(editorKey) ? "options" : editorKey.Trim();
        AvailabilityMessage = availabilityMessage;
        _factory = factory ?? throw new ArgumentNullException(nameof(factory));
        _metadataFactory = metadataFactory;
        _recognizerFactory = recognizerFactory;
    }

    public IEnumerable<IProcessingPipeline> CreatePipelines(
        ProcessingCreationContext context,
        CameraProcessingSettings settings) =>
        _factory(context, settings) ?? Array.Empty<IProcessingPipeline>();

    public IReadOnlyDictionary<string, object?> GetDetectionMetadata(CameraProcessingSettings settings) =>
        _metadataFactory?.Invoke(settings) ?? new Dictionary<string, object?>(StringComparer.Ordinal);

    public IRecognitionProcessor CreateRecognizer(RecognitionDefinition definition) =>
        _recognizerFactory?.Invoke(definition) ?? throw new NotSupportedException($"{DisplayName} does not support tracked recognition.");
}
