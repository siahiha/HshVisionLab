namespace HshDetectionEngin;

public static class ParkingTarget
{
    public const string Vehicle = "vehicle";
    public const string Person = "person";
}

public sealed record ParkingCamera
{
    public const int DefaultOccupiedConfirmations = 3;
    public const int DefaultEmptyConfirmations = 2;
    public const int DefaultAmbiguityTimeoutSeconds = 30;

    public string Id { get; init; } = "";
    public string Name { get; init; } = "";
    public string CameraCode { get; init; } = "";
    public bool Enabled { get; init; } = true;
    public int ReconnectDelaySec { get; init; } = 3;
    public string TargetType { get; init; } = ParkingTarget.Vehicle;
    public string SourceKind { get; init; } = "shared";
    public string? SharedCameraId { get; init; }
    public string? SourceUrl { get; init; }
    public string Transport { get; init; } = "tcp";
    public string Model { get; init; } = "yolox_nano.onnx";
    public int InputSize { get; init; }
    public float Confidence { get; init; } = .30f;
    public bool ShowVehicleBoxes { get; init; } = true;
    public int IntervalSeconds { get; init; } = 5;
    public int OccupiedConfirmations { get; init; } = DefaultOccupiedConfirmations;
    public int EmptyConfirmations { get; init; } = DefaultEmptyConfirmations;
    public int AmbiguityTimeoutSeconds { get; init; } = DefaultAmbiguityTimeoutSeconds;
    public ParkingSpot[] Spots { get; init; } = [];
    public long Revision { get; init; }

    // Sources may contain camera passwords or access tokens.
    public override string ToString() => Name;
}

public sealed record ParkingSupportPoint(string Id, double X, double Y);

public sealed record ParkingSpot(string Id, string Name, double X, double Y)
{
    public const int MaximumSupportPoints = 8;
    // Null also identifies a legacy edit that does not know about support points.
    public ParkingSupportPoint[]? SupportPoints { get; init; }
}

public sealed record ParkingBox(double X, double Y, double Width, double Height, int ClassId, float Confidence)
{
    public bool Contains(ParkingSpot spot) =>
        spot.X >= X && spot.X <= X + Width && spot.Y >= Y && spot.Y <= Y + Height;
}

public sealed record ParkingSpotState(string Id, string State)
{
    // An expired ambiguous observation must not be replaced by a saved checkpoint.
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public bool AmbiguityExpired { get; init; }

    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public DateTime? SavedAtUtc { get; init; }
}

public sealed record ParkingHistoryObservation(
    string CameraId,
    string CameraName,
    string SpotId,
    string SpotName,
    string State,
    DateTime FirstObservedAtUtc,
    DateTime ConfirmedAtUtc,
    byte[]? VehicleJpeg,
    string TargetType = ParkingTarget.Vehicle);

public sealed record ParkingSample(
    DateTime? CapturedAtUtc,
    DateTime? LastSuccessUtc,
    string Status,
    IReadOnlyList<ParkingBox> Boxes,
    IReadOnlyList<ParkingSpotState> Spots,
    byte[]? Jpeg)
{
    public long FrameId { get; init; }

    public static ParkingSample FromCheckpoints(ParkingCamera camera, IReadOnlyDictionary<string, ParkingSpotState>? saved)
    {
        var spots = camera.Spots.Select(s => saved?.GetValueOrDefault(s.Id) ?? new ParkingSpotState(s.Id, "unknown")).ToArray();
        string status = !camera.Enabled ? "disabled" : spots.Any(s => s.SavedAtUtc.HasValue) ? "restored" : "unknown";
        return new(null, null, status, [], spots, null);
    }

    public ParkingSample WithPendingCheckpoints(ParkingSample? previous)
    {
        if (previous is null || !previous.Spots.Any(s => s.SavedAtUtc.HasValue)) return this;
        var saved = previous.Spots.Where(s => s.SavedAtUtc.HasValue).ToDictionary(s => s.Id, StringComparer.Ordinal);
        var spots = Spots.Select(s => !s.AmbiguityExpired && saved.TryGetValue(s.Id, out var value) &&
            (s.State == "unknown" || (s.SavedAtUtc ?? CapturedAtUtc) < value.SavedAtUtc) ? value : s).ToArray();
        return this with { Spots = spots };
    }
}
