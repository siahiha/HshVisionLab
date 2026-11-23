using Microsoft.Data.Sqlite;

namespace HshDetectionService;

// Keep history reads and bulk deletion on the same stored identities. Current
// trigger definitions must not retroactively change which history matched them.
public sealed record EventHistoryFilter(string? ScenarioId = null, string? TriggerId = null, string? TaskId = null)
{
    internal string Bind(SqliteCommand command)
    {
        var predicates = new List<string>();
        if (!string.IsNullOrWhiteSpace(ScenarioId))
        {
            predicates.Add("RecordKind = 'Scenario' AND json_extract(PayloadJson, '$.scenarioId') = $historyScenarioId COLLATE NOCASE");
            command.Parameters.AddWithValue("$historyScenarioId", ScenarioId);
        }
        if (!string.IsNullOrWhiteSpace(TriggerId))
        {
            // A cooldown suppresses a notification, not its recorded match.
            predicates.Add("""
                RecordKind = 'Scenario' AND (
                    EXISTS (SELECT 1 FROM json_each(PayloadJson, '$.trigger.matchingTriggerIds') WHERE value = $historyTriggerId COLLATE NOCASE)
                    OR EXISTS (SELECT 1 FROM json_each(PayloadJson, '$.trigger.suppressedTriggerIds') WHERE value = $historyTriggerId COLLATE NOCASE)
                    OR EXISTS (SELECT 1 FROM json_each(PayloadJson, '$.trigger.matchingTriggerKeys') WHERE key = $historyTriggerId COLLATE NOCASE)
                    OR EXISTS (SELECT 1 FROM json_each(PayloadJson, '$.trigger.suppressedTriggerKeys') WHERE key = $historyTriggerId COLLATE NOCASE))
                """);
            command.Parameters.AddWithValue("$historyTriggerId", TriggerId);
        }
        if (!string.IsNullOrWhiteSpace(TaskId))
        {
            predicates.Add("""
                RecordKind = 'Detection' AND (
                    json_extract(PayloadJson, '$.source.taskId') = $historyTaskId COLLATE NOCASE
                    OR EXISTS (SELECT 1 FROM json_each(PayloadJson, '$.source.taskIds') WHERE value = $historyTaskId COLLATE NOCASE))
                """);
            command.Parameters.AddWithValue("$historyTaskId", TaskId);
        }
        return predicates.Count == 0 ? "" : " AND " + string.Join(" AND ", predicates.Select(predicate => $"({predicate})"));
    }
}
