namespace HshDetectionEngin;

public sealed record ParkingHistoryEvent(
    long Sequence,
    string Id,
    string CameraId,
    string CameraName,
    string SpotId,
    string SpotName,
    string State,
    DateTime FirstObservedAtUtc,
    DateTime ConfirmedAtUtc,
    string PeriodId,
    bool HasPhoto,
    string TargetType = ParkingTarget.Vehicle);

public sealed record ParkingHistoryPage(IReadOnlyList<ParkingHistoryEvent> Items, long? NextBefore);

public sealed record ParkingPresencePeriod(
    string PeriodId,
    string SpotId,
    string SpotName,
    string TargetType,
    DateTime? ArrivalUtc,
    DateTime? DepartureUtc,
    long? DurationMs,
    long SpotTotalMs);

public sealed record ParkingPresencePage(IReadOnlyList<ParkingPresencePeriod> Items, long Through, long? NextOffset, long TotalMs);

public sealed record ParkingPresenceGroup(string SpotId, string SpotName, long TotalMs);

public sealed record ParkingPresenceGroupPage(IReadOnlyList<ParkingPresenceGroup> Items, long Through, long? NextOffset, long TotalMs);

public enum ParkingMergeMode { None, ShortEmpty, ShortOccupied, Both }

public readonly record struct ParkingPresenceMerge(ParkingMergeMode Mode, int Minutes)
{
    public const int DefaultMinutes = 5;
}
