namespace HshDetectionService;

internal interface IScenarioHistory
{
    IReadOnlyList<DetectionEventEnvelope> ReadObservations(string cameraId, DateTime sinceUtc);
    bool HasCompletion(DetectionEventEnvelope envelope);
    DetectionEventEnvelope? FindRecentHistoryRecord(string key, DateTime sinceUtc);
    bool HasRecentTriggerEvent(string triggerId, string triggerKey, DateTime sinceUtc);

    DetectionEventEnvelope Append(
        DetectionEventEnvelope envelope,
        string? historyKey,
        IReadOnlyList<InvocationDefinition>? invocations,
        bool awaitArtifacts);

    void TouchSighting(DetectionEventEnvelope record, DateTime observedAtUtc, long frameSequence, string? sessionId);
}
