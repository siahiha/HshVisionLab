namespace HshDetectionService;

public class ClientSubscriptionFilter
{
    /// <summary>All, Plate, Palm, KnownFace, or KnownPalm.</summary>
    public string Mode { get; set; } = "All";
    public List<string> CameraIds { get; set; } = [];
    public List<string> RoiIds { get; set; } = [];
    public bool FaceRequired { get; set; }
    public bool PlateRequired { get; set; }
    public bool PalmRequired { get; set; }
    public bool IncludeFace { get; set; } = true;
    public bool IncludePlate { get; set; } = true;
    public bool IncludePalm { get; set; } = true;
    public bool IncludeUnknownFace { get; set; } = true;
    public bool IncludeUnknownPalm { get; set; } = true;
    public bool IncludeArtifacts { get; set; } = true;
    public int WindowMs { get; set; } = 1500;
    public int CooldownSeconds { get; set; }

    public void NormalizeFields()
    {
        Mode ??= "All";
        Mode = Mode.Trim();
        if (!Mode.Equals("All", StringComparison.OrdinalIgnoreCase) &&
            !Mode.Equals("Plate", StringComparison.OrdinalIgnoreCase) &&
            !Mode.Equals("Palm", StringComparison.OrdinalIgnoreCase) &&
            !Mode.Equals("KnownFace", StringComparison.OrdinalIgnoreCase) &&
            !Mode.Equals("KnownPalm", StringComparison.OrdinalIgnoreCase))
            Mode = "All";
        CameraIds ??= [];
        RoiIds ??= [];
        WindowMs = Math.Clamp(WindowMs, 0, 10_000);
        CooldownSeconds = Math.Clamp(CooldownSeconds, 0, 3600);
    }
}

/// <summary>
/// Shared filter shape used in two deliberately separate places: the service's
/// application-owned history profiles and a per-connection SignalR delivery
/// subscription. It never changes camera inference settings.
/// </summary>
public sealed class ClientSubscription : ClientSubscriptionFilter
{
    public List<string> TriggerIds { get; set; } = [];
    /// <summary>
    /// Optional per-camera policies. When present, an event is delivered when
    /// it matches at least one profile. The legacy fields above remain for
    /// backwards compatibility with older clients.
    /// </summary>
    public List<ClientSubscriptionProfile> Profiles { get; set; } = [];

    public ClientSubscription Normalize()
    {
        NormalizeFields();
        TriggerIds ??= [];
        Profiles ??= [];
        foreach (ClientSubscriptionProfile profile in Profiles) profile.Normalize();
        return this;
    }
}

public sealed class ClientSubscriptionProfile : ClientSubscriptionFilter
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Name { get; set; } = "Subscription";

    public ClientSubscriptionProfile Normalize()
    {
        Id = string.IsNullOrWhiteSpace(Id) ? Guid.NewGuid().ToString("N") : Id.Trim();
        Name = string.IsNullOrWhiteSpace(Name) ? "Subscription" : Name.Trim();
        NormalizeFields();
        return this;
    }
}
