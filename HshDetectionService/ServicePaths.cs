namespace HshDetectionService;

public sealed class ServicePaths
{
    public ServicePaths(string? root = null)
    {
        // Keep all service-owned state beside the service executable.  Using
        // AppContext.BaseDirectory also makes the path independent of the
        // Windows service working directory (which may be System32 or another
        // location when the service is started by SCM).
        Root = Path.GetFullPath(root ?? AppContext.BaseDirectory);

        ConfigDirectory = Path.Combine(Root, "config");
        DatabaseDirectory = Path.Combine(Root, "database");
        BackupDirectory = Path.Combine(DatabaseDirectory, "backups");
        ModelDirectory = Path.Combine(Root, "models");
        LicenseDirectory = Path.Combine(Root, "license");
        MediaDirectory = Path.Combine(Root, "media");
        ArtifactDirectory = Path.Combine(MediaDirectory, "event-artifacts");
        RejectedPlateArtifactDirectory = Path.Combine(MediaDirectory, "rejected-plate-artifacts");
        LogDirectory = Path.Combine(Root, "logs");
    }

    public string Root { get; }
    public string ConfigDirectory { get; }
    public string DatabaseDirectory { get; }
    public string BackupDirectory { get; }
    public string ModelDirectory { get; }
    public string LicenseDirectory { get; }
    public string MediaDirectory { get; }
    public string ArtifactDirectory { get; }
    public string RejectedPlateArtifactDirectory { get; }
    public string LogDirectory { get; }
    public string DetectionSettingsPath => Path.Combine(ConfigDirectory, "settings.json");
    public string ParkingSettingsPath => Path.Combine(ConfigDirectory, "parking.json");
    public string ServiceSettingsPath => Path.Combine(ConfigDirectory, "service-settings.json");
    public string FaceDatabasePath => Path.Combine(DatabaseDirectory, "face-database.db");
    public string PalmDatabasePath => Path.Combine(DatabaseDirectory, "palm-database.db");
    public string IdentityDatabasePath => Path.Combine(DatabaseDirectory, "identity-database.db");
    public string EventDatabasePath => Path.Combine(DatabaseDirectory, "events.db");
    public string LicensePath => Path.Combine(LicenseDirectory, "license.hshlic");

    public void EnsureDirectories()
    {
        foreach (string path in new[]
        {
            Root, ConfigDirectory, DatabaseDirectory, BackupDirectory, ModelDirectory,
            LicenseDirectory, MediaDirectory, ArtifactDirectory, RejectedPlateArtifactDirectory, LogDirectory
        })
            Directory.CreateDirectory(path);
    }
}
