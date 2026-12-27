namespace HshDetectionEngin;

public sealed record ParkingDiscoveryOptions(string Label = "A", int StartNumber = 1, int DurationSeconds = 10)
{
    public void Validate()
    {
        if (string.IsNullOrWhiteSpace(Label) || Label.Trim().Length > 32 || Label.Any(char.IsControl) ||
            StartNumber is < 1 or > 1_000_000_000 || DurationSeconds is < 5 or > 30)
            throw new ParkingSettingsException("invalid_discovery_options");
    }
}

public sealed record ParkingDiscoveryRequest(ParkingCamera Camera, ParkingDiscoveryOptions Options);

public sealed record ParkingDiscoveryUpdate(int ElapsedMilliseconds, int DurationMilliseconds, int Samples,
    string Phase, ParkingDiscoveryResult? Preview);

public sealed record ParkingDiscoveryResult(ParkingSpot[] Spots, int Added, int Updated, int NeedsReview,
    int Samples, ParkingSample? Sample)
{
    public ParkingBox[] ReviewBoxes { get; init; } = [];
}
