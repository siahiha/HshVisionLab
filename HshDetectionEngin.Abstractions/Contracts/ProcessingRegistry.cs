namespace HshDetectionEngin;

/// <summary>
/// Central registry for processing capabilities. IDs are stable configuration
/// values; display names are only for the UI.
/// </summary>
public sealed class ProcessingRegistry
{
    private readonly Dictionary<ProcessingType, IProcessingModule> _modules = new();
    private readonly Dictionary<ProcessingType, ProcessingModuleDescriptor> _descriptors = new();

    public IReadOnlyCollection<IProcessingModule> Modules => _modules.Values.ToArray();
    public IReadOnlyCollection<ProcessingModuleDescriptor> Descriptors => _descriptors.Values.ToArray();

    public void Register(IProcessingModule module)
    {
        ArgumentNullException.ThrowIfNull(module);
        _modules[module.Type] = module;
        _descriptors[module.Type] = new ProcessingModuleDescriptor(
            module.Type,
            module.DisplayName,
            module.Kind,
            module.OptionsType,
            module.EditorKey);
    }

    public void RegisterDescriptor(ProcessingModuleDescriptor descriptor)
    {
        ArgumentNullException.ThrowIfNull(descriptor);
        if (string.IsNullOrWhiteSpace(descriptor.Type.Value))
            throw new ArgumentException("A processing module type is required.", nameof(descriptor));
        if (string.IsNullOrWhiteSpace(descriptor.DisplayName))
            throw new ArgumentException("A processing module display name is required.", nameof(descriptor));
        _descriptors[descriptor.Type] = descriptor;
    }

    public bool Remove(ProcessingType type)
    {
        if (string.IsNullOrWhiteSpace(type.Value)) return false;
        _descriptors.Remove(type);
        return _modules.Remove(type);
    }

    public bool TryGet(ProcessingType type, out IProcessingModule? module) =>
        _modules.TryGetValue(type, out module);
}
