using System.Text.Json.Serialization;

namespace HshDetectionService;

public sealed record EventDeletionRequest(
    DateTime? FromUtc = null,
    DateTime? ToUtc = null,
    string? RecordKind = null,
    string? Scenario = null,
    string? ScenarioId = null,
    string? TriggerId = null,
    string? TaskId = null,
    string? EventId = null,
    Guid? OperationId = null);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record RejectedPlateDeletionRequest(string Scope, DateTime? FromUtc = null, DateTime? ToUtc = null,
    Guid? OperationId = null);

public sealed record EventDeletionStatus(
    string Id,
    string State,
    long? TotalCount = null,
    long ProcessedCount = 0,
    long DeletedCount = 0,
    string? Error = null,
    long? MaximumSequence = null)
{
    public bool IsFinished => State is "Completed" or "Cancelled" or "Failed";
}
