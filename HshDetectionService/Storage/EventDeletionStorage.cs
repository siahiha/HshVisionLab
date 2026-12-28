namespace HshDetectionService;

internal interface IEventDeletionStore
{
    DetectionEventEnvelope? Get(string eventId);
    long PrepareDeletion(EventDeletionRequest request);
    (IReadOnlyList<DeletedEvent> Records, long ProcessedCount) DeleteQueuedBatchWithArtifacts();
    void ClearDeletionQueue();

    long CurrentRejectedPlateSequence();
    long CountRejectedPlatesForDeletion(EventDeletionRequest request, long maximumSequence);
    IReadOnlyList<DeletedEvent> ReadRejectedDeletionBatch(EventDeletionRequest request, long maximumSequence);
    int DeleteRejectedPlateRows(IEnumerable<DeletedEvent> records);
}

internal interface IEventArtifactCleanup
{
    object RejectedPlateImageGate { get; }
    void DeleteArtifacts(DeletedEvent record, bool rejectedPlate = false);
}

internal sealed class EventDeletionStoreAdapter(EventStore events) : IEventDeletionStore
{
    public DetectionEventEnvelope? Get(string eventId) => events.Get(eventId);
    public long PrepareDeletion(EventDeletionRequest request) => events.PrepareDeletion(request);
    public (IReadOnlyList<DeletedEvent> Records, long ProcessedCount) DeleteQueuedBatchWithArtifacts() =>
        events.DeleteQueuedBatchWithArtifacts();
    public void ClearDeletionQueue() => events.ClearDeletionQueue();

    public long CurrentRejectedPlateSequence() => events.CurrentRejectedPlateSequence();
    public long CountRejectedPlatesForDeletion(EventDeletionRequest request, long maximumSequence) =>
        events.CountRejectedPlatesForDeletion(request, maximumSequence);
    public IReadOnlyList<DeletedEvent> ReadRejectedDeletionBatch(EventDeletionRequest request, long maximumSequence) =>
        events.ReadRejectedDeletionBatch(request, maximumSequence);
    public int DeleteRejectedPlateRows(IEnumerable<DeletedEvent> records) => events.DeleteRejectedPlateRows(records);
}

internal sealed class EventArtifactCleanupAdapter(ArtifactStore artifacts) : IEventArtifactCleanup
{
    // Deletion and image publication must synchronize on the very same store gate.
    public object RejectedPlateImageGate => artifacts.RejectedPlateImageGate;
    public void DeleteArtifacts(DeletedEvent record, bool rejectedPlate = false) =>
        artifacts.DeleteArtifacts(record, rejectedPlate);
}
