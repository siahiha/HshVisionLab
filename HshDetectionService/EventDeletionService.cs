namespace HshDetectionService;

public sealed record EventDeletionRequest(DateTime? FromUtc = null, DateTime? ToUtc = null, string? RecordKind = null,
    string? Scenario = null, string? ScenarioId = null, string? TriggerId = null, string? TaskId = null,
    string? EventId = null, Guid? OperationId = null);

public sealed record EventDeletionStatus(string Id, string State, long? TotalCount = null, long ProcessedCount = 0,
    long DeletedCount = 0, string? Error = null)
{
    public bool IsFinished => State is "Completed" or "Cancelled" or "Failed";
}

// Only one worker may own the store's deletion queue. Polling/cancellation use a
// separate short lock and remain responsive while SQLite commits a batch.
public sealed class EventDeletionService(EventStore events, ArtifactStore artifacts) : IHostedService
{
    private sealed class Operation(EventDeletionRequest request, string id)
    {
        public EventDeletionRequest Request { get; } = request;
        public EventDeletionStatus Status { get; set; } = new(id, "Preparing");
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
        string id = (request.OperationId ?? Guid.NewGuid()).ToString("N");
        lock (_gate)
        {
            if (_operations.TryGetValue(id, out var existing))
            {
                if (existing.Request != request) throw new InvalidOperationException("Operation ID already belongs to another deletion.");
                return existing.Status;
            }
            if (_stopping || _active is not null) throw new InvalidOperationException("A history deletion is already running or the service is stopping.");
            // Keep a bounded number of completed results for retries and polling.
            while (_operations.Count >= 32) _operations.Remove(_operations.Keys.First());
            var operation = new Operation(request, id);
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
        try
        {
            var request = operation.Request;
            if (request.EventId is { } id)
            {
                var item = events.Get(id) ?? throw new KeyNotFoundException("Record no longer exists.");
                request = request with { EventId = item.EventId };
            }
            long total = events.PrepareDeletion(request);
            lock (_gate) operation.Status = operation.Status with { TotalCount = total, State = operation.CancelRequested ? "Cancelling" : "Running" };
            while (true)
            {
                lock (_gate)
                {
                    if (operation.Status.ProcessedCount >= total) break;
                    if (operation.CancelRequested) { state = "Cancelled"; break; }
                }
                var batch = events.DeleteQueuedBatch();
                // Artifacts are cleaned outside the database lock; cancellation
                // is acknowledged only after the committed batch is complete.
                artifacts.DeleteEventArtifacts(batch.EventIds);
                lock (_gate) operation.Status = operation.Status with
                {
                    ProcessedCount = operation.Status.ProcessedCount + batch.ProcessedCount,
                    DeletedCount = operation.Status.DeletedCount + batch.EventIds.Count,
                };
                if (batch.ProcessedCount == 0) throw new InvalidOperationException("Deletion queue did not advance.");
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
            try { events.ClearDeletionQueue(); }
            catch (Exception) { state = "Failed"; error = "Could not clean up the deletion queue."; }
            lock (_gate)
            {
                operation.Status = operation.Status with { State = state, Error = error };
                _active = null;
            }
        }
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
