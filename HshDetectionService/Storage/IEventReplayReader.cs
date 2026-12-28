namespace HshDetectionService;

internal interface IEventReplayReader
{
    long? OldestSequence();
    long CurrentSequence(bool readyForNotifications = false);

    IReadOnlyList<DetectionEventEnvelope> ReadAfter(
        long afterSequence,
        int limit,
        long? maximumSequence = null,
        bool scenariosOnly = false,
        string? recordKind = null,
        EventHistoryFilter? filter = null);
}
