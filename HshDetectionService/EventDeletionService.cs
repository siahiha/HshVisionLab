using System.Text.Json.Serialization;

namespace HshDetectionService;

public sealed record EventDeletionRequest(DateTime? FromUtc = null, DateTime? ToUtc = null, string? RecordKind = null,
    string? Scenario = null, string? ScenarioId = null, string? TriggerId = null, string? TaskId = null,
    string? EventId = null, Guid? OperationId = null);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record RejectedPlateDeletionRequest(string Scope, DateTime? FromUtc = null, DateTime? ToUtc = null,
    Guid? OperationId = null);

public sealed record EventDeletionStatus(string Id, string State, long? TotalCount = null, long ProcessedCount = 0,
    long DeletedCount = 0, string? Error = null, long? MaximumSequence = null)
{
    public bool IsFinished => State is "Completed" or "Cancelled" or "Failed";
}

// Only one worker may own the store's deletion queue. Polling/cancellation use a
// separate short lock and remain responsive while SQLite commits a batch.
public sealed class EventDeletionService(EventStore events, ArtifactStore artifacts) : IHostedService
{
    private sealed class Operation(EventDeletionRequest request, string id, long? maximumSequence)
    {
        public EventDeletionRequest Request { get; } = request;
        public EventDeletionStatus Status { get; set; } = new(id, "Preparing", MaximumSequence: maximumSequence);
        public bool CancelRequested { get; set; }
        public Task Worker { get; set; } = Task.CompletedTask;
    }

    private readonly object _gate = new();
    private readonly Dictionary<string, Operation> _operations = new();
    private Operation? _active;
    private bool _stopping;

    public EventDeletionStatus Start(EventDeletionRequest request)
    {
        if (request.FromUtc > request.ToUtc) throw new ArgumentException("fromUtc must be earlier than or equal to toUtc.");
        if (!string.IsNullOrWhiteSpace(request.RecordKind) && !new[] { "Detection", "Scenario", "Legacy" }.Contains(request.RecordKind, StringComparer.OrdinalIgnoreCase))
            throw new ArgumentException("recordKind must be Detection, Scenario or Legacy.");
        if (request.EventId is not null && string.IsNullOrWhiteSpace(request.EventId)) throw new ArgumentException("eventId cannot be blank.");
        return StartOperation(request, rejectedPlates: false);
    }

    public EventDeletionStatus StartRejected(RejectedPlateDeletionRequest request)
    {
        if (request.Scope == "all")
        {
            if (request.FromUtc.HasValue || request.ToUtc.HasValue)
                throw new ArgumentException("The entire archive scope cannot include dates.");
        }
        else if (request.Scope == "range")
        {
            if (request.FromUtc is not { Kind: not DateTimeKind.Unspecified } from ||
                request.ToUtc is not { Kind: not DateTimeKind.Unspecified } to || from.ToUniversalTime() > to.ToUniversalTime())
                throw new ArgumentException("An ordered range of two timestamps with time zone offsets is required.");
        }
        else throw new ArgumentException("Choose the entire archive or a date range.");
        return StartOperation(new(FromUtc: request.FromUtc?.ToUniversalTime(), ToUtc: request.ToUtc?.ToUniversalTime(),
            OperationId: request.OperationId), rejectedPlates: true);
    }

    private EventDeletionStatus StartOperation(EventDeletionRequest request, bool rejectedPlates)
    {
        string id = (request.OperationId ?? Guid.NewGuid()).ToString("N");
        lock (_gate)
        {
            if (_operations.TryGetValue(id, out var existing))
            {
                if (existing.Request != request || existing.Status.MaximumSequence.HasValue != rejectedPlates)
                    throw new InvalidOperationException("Operation ID already belongs to another deletion.");
                return existing.Status;
            }
            if (_stopping || _active is not null) throw new InvalidOperationException("A history deletion is already running or the service is stopping.");
            // Keep a bounded number of completed results for retries and polling.
            while (_operations.Count >= 32) _operations.Remove(_operations.Keys.First());
            var operation = new Operation(request, id, rejectedPlates ? events.CurrentRejectedPlateSequence() : null);
            _operations.Add(id, operation);
            _active = operation;
            operation.Worker = Task.Run(() => Run(operation));
            return operation.Status;
        }
    }

    public EventDeletionStatus? Get(string id) { lock (_gate) return _operations.GetValueOrDefault(id)?.Status; }

    public EventDeletionStatus? Cancel(string id)
    {
        lock (_gate)
        {
            if (!_operations.TryGetValue(id, out var operation)) return null;
            if (!operation.Status.IsFinished)
            {
                operation.CancelRequested = true;
                operation.Status = operation.Status with { State = "Cancelling" };
            }
            return operation.Status;
        }
    }

    public async Task<EventDeletionStatus> Wait(string id, CancellationToken cancellationToken)
    {
        Task worker;
        lock (_gate) worker = _operations[id].Worker;
        using var registration = cancellationToken.Register(() => Cancel(id));
        await worker.WaitAsync(cancellationToken);
        return Get(id)!;
    }

    private async Task Run(Operation operation)
    {
        string state = "Completed";
        string? error = null;
        long? maximumSequence = operation.Status.MaximumSequence;
        try
        {
            var request = operation.Request;
            if (request.EventId is { } id)
            {
                var item = events.Get(id) ?? throw new KeyNotFoundException("Record no longer exists.");
                request = request with { EventId = item.EventId };
            }
            long total = maximumSequence is long maximum ? events.CountRejectedPlatesForDeletion(request, maximum) : events.PrepareDeletion(request);
            lock (_gate) operation.Status = operation.Status with { TotalCount = total, State = operation.CancelRequested ? "Cancelling" : "Running" };
            while (true)
            {
                lock (_gate)
                {
                    if (operation.Status.ProcessedCount >= total) break;
                    if (operation.CancelRequested) { state = "Cancelled"; break; }
                }
                if (maximumSequence is long cutoff)
                {
                    if (DeleteRejectedBatch(operation, cutoff) == 0)
                    {
                        // Single-record deletions can finish between archive batches.
                        lock (_gate) operation.Status = operation.Status with { ProcessedCount = total };
                        break;
                    }
                }
                else
                {
                    var batch = events.DeleteQueuedBatchWithArtifacts();
                    foreach (var record in batch.Records) artifacts.DeleteArtifacts(record);
                    Advance(operation, batch.ProcessedCount, batch.Records.Count);
                    if (batch.ProcessedCount == 0) throw new InvalidOperationException("Deletion queue did not advance.");
                }
                await Task.Delay(1);
            }
        }
        catch (Exception)
        {
            state = "Failed";
            error = "History deletion failed. Completed batches remain deleted.";
        }
        finally
        {
            try { if (!maximumSequence.HasValue) events.ClearDeletionQueue(); }
            catch (Exception) { state = "Failed"; error = "Could not clean up the deletion queue."; }
            lock (_gate)
            {
                operation.Status = operation.Status with { State = state, Error = error };
                _active = null;
            }
        }
    }

    private int DeleteRejectedBatch(Operation operation, long maximumSequence)
    {
        lock (artifacts.RejectedPlateImageGate)
        {
            var records = events.ReadRejectedDeletionBatch(operation.Request, maximumSequence);
            int cleaned = 0;
            try
            {
                foreach (var record in records)
                {
                    artifacts.DeleteArtifacts(record, rejectedPlate: true);
                    cleaned++;
                }
            }
            finally
            {
                // A locked image leaves its row available for a later retry. Commit
                // and report any successful prefix even if a subsequent file failed.
                if (cleaned > 0) Advance(operation, cleaned, events.DeleteRejectedPlateRows(records.Take(cleaned)));
            }
            return cleaned;
        }
    }

    private void Advance(Operation operation, long processed, int deleted)
    {
        lock (_gate) operation.Status = operation.Status with
        {
            ProcessedCount = operation.Status.ProcessedCount + processed,
            DeletedCount = operation.Status.DeletedCount + deleted,
        };
    }

    public Task StartAsync(CancellationToken cancellationToken) => Task.CompletedTask;
    public async Task StopAsync(CancellationToken cancellationToken)
    {
        Task worker;
        lock (_gate)
        {
            _stopping = true;
            if (_active is { } active) { active.CancelRequested = true; worker = active.Worker; }
            else worker = Task.CompletedTask;
        }
        await worker.WaitAsync(cancellationToken);
    }
}
