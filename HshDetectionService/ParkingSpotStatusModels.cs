using System.Text.Json.Serialization;

namespace HshDetectionService;

public enum SpotStateFilter
{
    All = 0,
    Occupied = 1,
    Empty = 2
}

public enum SpotState
{
    Occupied = 1,
    Empty = 2,
    Unknown = 3
}

public sealed record ParkingSpotStatusRequest
{
    public string[]? CameraIds { get; init; }
    public SpotStateFilter State { get; init; } = SpotStateFilter.All;
}

public sealed record ParkingSpotStatusItem(
    string CameraId,
    string CameraName,
    string SpotId,
    string SpotName,
    SpotState State,
    string Status,
    DateTime? CapturedAtUtc,
    DateTime? LastSuccessUtc)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public DateTime? SavedAtUtc { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool AmbiguityExpired { get; init; }
}

public sealed record ParkingSpotStatusResponse(IReadOnlyList<ParkingSpotStatusItem> Items);
