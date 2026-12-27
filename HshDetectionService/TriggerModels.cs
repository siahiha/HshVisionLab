namespace HshDetectionService;

public sealed class TriggerDefinition
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Name { get; set; } = "Trigger";
    public bool Enabled { get; set; } = true;
    public List<string> CameraIds { get; set; } = [];
    public List<string> TaskIds { get; set; } = [];
    public List<string> Kinds { get; set; } = [];
    public List<string> ScenarioIds { get; set; } = [];
    public bool IncludeFace { get; set; } = true;
    public bool IncludePlate { get; set; } = true;
    public bool IncludePalm { get; set; } = true;
    public bool IncludeArtifacts { get; set; } = true;
    public string? LabelEquals { get; set; }
    public string? IdentityId { get; set; }
    public string? PlateTextEquals { get; set; }
    public float? MinimumConfidence { get; set; }
    public int CooldownSeconds { get; set; } = 0;
    public List<TriggerActionDefinition> Actions { get; set; } = [];
}

public sealed class TriggerActionDefinition
{
    public string Type { get; set; } = "LiveEvent";
    public string? Target { get; set; }
    public bool Enabled { get; set; } = true;
}
