namespace HshDetectionService;

internal interface IInvocationJobStore
{
    DetectionEventEnvelope? Get(string eventId);
    void ResetRunningInvocationJobs();
    IReadOnlyList<InvocationJobRecord> ReadPendingInvocationJobs(DateTime utcNow, int limit = 50);
    string? GetInvocationJobStatus(long eventSequence, string invocationId);
    void MarkInvocationJob(long jobId, string status, int attemptCount, DateTime? nextAttemptUtc, string? lastError);
    void AddInvocationLog(InvocationLogRecord log);
}

internal interface IArtifactPathResolver
{
    string Resolve(EventArtifactDescriptor artifact, bool rejectedPlate = false);
}

internal interface ISqlInvocationExecutor
{
    Task<InvocationExecutionResult> ExecuteSqlAsync(
        InvocationDefinition definition,
        DetectionEventEnvelope envelope,
        Func<InvocationDefinition, DetectionEventEnvelope, Dictionary<string, object?>> resolveParameters,
        CancellationToken cancellationToken);
}

internal sealed record InvocationExecutionResult(bool Success, int? ResponseStatusCode, string? ResponseBody, string? Error, string? RequestPayload);
