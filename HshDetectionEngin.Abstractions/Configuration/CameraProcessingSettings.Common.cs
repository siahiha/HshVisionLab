namespace HshDetectionEngin;

public sealed partial class CameraProcessingSettings
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Type { get; set; } = "Plate";
    public string Name { get; set; } = "Plate detection";
    public bool Enabled { get; set; } = true;
    [System.Text.Json.Serialization.JsonIgnore]
    public ProcessingType Kind => ProcessingType.Parse(Type);

    /// <summary>Settings common to every processing module.</summary>
    public int MaxFps { get; set; } = 8;
    public int Threads { get; set; } = 1;
    public string ExecutionMode { get; set; } = "Inline";
    public string RecognitionDefinitionId { get; set; } = string.Empty;
    public MotionDirectionSettings MotionDirection { get; set; } = new();
    public VehicleColorSettings VehicleColor { get; set; } = new();

    public override string ToString() => $"{Name} {(Enabled ? "[Enabled]" : "[Disabled]")}";

    public CameraProcessingSettings Clone() => new()
    {
        Id = Guid.NewGuid().ToString("N"),
        Type = Type,
        Name = Name,
        Enabled = Enabled,
        MaxFps = MaxFps,
        Threads = Threads,
        ExecutionMode = ExecutionMode,
        RecognitionDefinitionId = RecognitionDefinitionId,
        MotionDirection = MotionDirection?.Clone() ?? new(),
        VehicleColor = VehicleColor?.Clone() ?? new(),
        Options = Options?.DeepClone()?.AsObject() ?? []
    };
}
