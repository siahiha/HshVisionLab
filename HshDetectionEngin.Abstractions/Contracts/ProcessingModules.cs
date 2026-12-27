namespace HshDetectionEngin;

/// <summary>
/// Context supplied when a processing module creates a pipeline instance.
/// It contains only camera/ROI information that is common to all modules.
/// Module-specific services are captured by the registration delegate.
/// </summary>
public sealed class ProcessingCreationContext
{
    public required CameraSettings Camera { get; init; }
    public required string TargetName { get; init; }
}

public sealed record ProcessingModuleDescriptor(
    ProcessingType Type,
    string DisplayName,
    AnalysisKind Kind,
    Type? OptionsType = null,
    string EditorKey = "options");

/// <summary>
/// Describes and creates one kind of processing pipeline.
/// The host registers modules once; the runtime does not need to know concrete
/// pipeline types such as Plate or Face.
/// </summary>
public interface IProcessingModule
{
    ProcessingType Type { get; }
    string DisplayName { get; }
    AnalysisKind Kind { get; }
    Type? OptionsType => null;
    string EditorKey => "options";
    string? AvailabilityMessage => null;

    IRecognitionProcessor CreateRecognizer(RecognitionDefinition definition) =>
        throw new NotSupportedException($"{DisplayName} does not support tracked recognition.");

    /// <summary>
    /// Metadata copied to each detection produced by this module. The runtime
    /// computes it once while creating the pipeline binding, not per frame.
    /// </summary>
    IReadOnlyDictionary<string, object?> GetDetectionMetadata(CameraProcessingSettings settings) =>
        new Dictionary<string, object?>(StringComparer.Ordinal);

    IEnumerable<IProcessingPipeline> CreatePipelines(
        ProcessingCreationContext context,
        CameraProcessingSettings settings);
}
