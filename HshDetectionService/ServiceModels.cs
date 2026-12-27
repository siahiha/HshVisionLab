namespace HshDetectionService;

public sealed class ServiceSettingsDocument
{
    public int SchemaVersion { get; set; } = 3;
    public long Revision { get; set; }
    public string ServiceNodeId { get; set; } = Guid.NewGuid().ToString("N");
    public ServiceHttpSettings Http { get; set; } = new();
    public ServiceSecuritySettings Security { get; set; } = new();
    public ServiceRuntimeSettings Runtime { get; set; } = new();
    public ServiceAssociationSettings Association { get; set; } = new();
    public ServiceRetentionSettings Retention { get; set; } = new();
    public DatabaseMaintenanceSettings DatabaseMaintenance { get; set; } = new();
    /// <summary>
    /// Scenario definitions. All accepted detections are persisted independently;
    /// these profiles only decide when a referenced scenario event is complete.
    /// </summary>
    public ClientSubscription HistorySubscription { get; set; } = new();
    public List<TriggerDefinition> Triggers { get; set; } = [];
    public List<InvocationDefinition> Invocations { get; set; } = [];
}

public sealed class ServiceHttpSettings
{
    public string[] ListenUrls { get; set; } = ["http://127.0.0.1:5080"];
    public string[] CorsOrigins { get; set; } = ["http://127.0.0.1:5173", "http://localhost:5173", "http://127.0.0.1:5081", "http://localhost:5081"];
}

public sealed class ServiceSecuritySettings
{
    public string ApiKey { get; set; } = Guid.NewGuid().ToString("N");
    public bool AllowLoopbackWithoutApiKey { get; set; } = true;
}

public sealed class ServiceRuntimeSettings
{
    public const float DefaultRejectedPlateMinimumBoxConfidence = 0.80f;
    private float _rejectedPlateMinimumBoxConfidence = DefaultRejectedPlateMinimumBoxConfidence;

    public bool AutoStartCameras { get; set; } = true;
    public bool RecordRejectedPlates { get; set; } = true;
    public float RejectedPlateMinimumBoxConfidence
    {
        get => _rejectedPlateMinimumBoxConfidence;
        set => _rejectedPlateMinimumBoxConfidence = float.IsFinite(value)
            ? Math.Clamp(value, 0f, 1f)
            : DefaultRejectedPlateMinimumBoxConfidence;
    }

    public int PreviewFps { get; set; } = 15;
    public int MaxEventQueueLength { get; set; } = 8;
}

public sealed class ServiceAssociationSettings
{
    /// <summary>Upper bound for temporal Plate/Face/Palm correlation.</summary>
    public int MaxWindowMs { get; set; } = 1500;
    public bool RequireSameRoi { get; set; } = true;
}

public sealed class ServiceRetentionSettings
{
    public int EventDays { get; set; } = 30;
    public int ArtifactDays { get; set; } = 7;
    public int WebhookRetryDays { get; set; } = 3;
}

public sealed record ServiceOperationResult(bool Accepted, string Message, long Revision, string? OperationId = null);
