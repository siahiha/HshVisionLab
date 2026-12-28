using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Data.Sqlite;

namespace HshDetectionService;

internal sealed record DeletedEvent(string EventId, DateTime OccurredAtUtc, string? ArtifactPath);

public sealed record EventDeletionBatch(IReadOnlyList<string> EventIds, long LastSequence);

public sealed partial class EventStore : IDisposable, IEventReplayReader, IScenarioHistory, IInvocationJobStore
{
    private readonly object _gate = new();
    private readonly SqliteConnection _connection;
    // The ordered image worker completes these scenarios before webhooks or
    // external replay can consume them. History can read their committed rows.
    private readonly SortedSet<long> _scenariosAwaitingArtifacts = [];
    private long NotificationCutoff => _scenariosAwaitingArtifacts.Count > 0 ? _scenariosAwaitingArtifacts.Min : long.MaxValue;
    private bool _disposed;

    public EventStore(ServicePaths paths)
    {
        DatabasePath = paths.EventDatabasePath;
        Directory.CreateDirectory(Path.GetDirectoryName(DatabasePath)!);
        _connection = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = DatabasePath,
            Mode = SqliteOpenMode.ReadWriteCreate,
            Cache = SqliteCacheMode.Shared
        }.ToString());
        _connection.Open();
        using SqliteCommand pragma = _connection.CreateCommand();
        // Set this before creating the first table; preserve existing databases.
        pragma.CommandText = "SELECT COUNT(*) FROM sqlite_schema WHERE type='table';";
        bool emptyDatabase = Convert.ToInt64(pragma.ExecuteScalar()) == 0;
        pragma.CommandText = (emptyDatabase ? "PRAGMA auto_vacuum=INCREMENTAL;" : "") +
            "PRAGMA journal_mode=WAL; PRAGMA busy_timeout=5000; PRAGMA foreign_keys=ON;";
        pragma.ExecuteNonQuery();
        EnsureSchema();
        EnsureRejectedPlateSchema();
    }

    public string DatabasePath { get; }

    public DetectionEventEnvelope Append(DetectionEventEnvelope envelope, string? historyKey = null, IReadOnlyList<InvocationDefinition>? invocations = null, bool awaitArtifacts = false)
    {
        lock (_gate)
        {
            ThrowIfDisposed();
            using SqliteTransaction transaction = _connection.BeginTransaction();

            using SqliteCommand insert = _connection.CreateCommand();
            long sequence = InsertEventRow(insert, transaction, envelope);
            envelope.Sequence = sequence;

            using SqliteCommand update = _connection.CreateCommand();
            WriteEventPayload(update, transaction, envelope, sequence);
            WriteEventHistory(transaction, envelope, sequence, historyKey);
            WriteScenarioCompletion(transaction, envelope, sequence, invocations);

            transaction.Commit();
            if (awaitArtifacts && envelope.RecordKind == "Scenario")
                _scenariosAwaitingArtifacts.Add(sequence);
            return envelope;
        }
    }

    private static long InsertEventRow(
        SqliteCommand insert, SqliteTransaction transaction, DetectionEventEnvelope envelope)
    {
        insert.Transaction = transaction;
        insert.CommandText = "INSERT INTO DetectionEvents(EventId, EventType, Scenario, OccurredAtUtc, PayloadJson, RecordKind, CameraId) VALUES ($id, $type, $scenario, $occurred, $payload, $kind, $camera); SELECT last_insert_rowid();";
        Add(insert, "$kind", envelope.RecordKind);
        Add(insert, "$camera", envelope.Source["cameraId"]?.ToString() ?? "");
        Add(insert, "$id", envelope.EventId);
        Add(insert, "$type", envelope.EventType);
        Add(insert, "$scenario", envelope.Scenario);
        Add(insert, "$occurred", envelope.OccurredAtUtc.ToUniversalTime().ToString("O"));
        Add(insert, "$payload", "{}");
        return Convert.ToInt64(insert.ExecuteScalar(), System.Globalization.CultureInfo.InvariantCulture);
    }

    private void WriteEventPayload(
        SqliteCommand update, SqliteTransaction transaction, DetectionEventEnvelope envelope, long sequence)
    {
        update.Transaction = transaction;
        update.CommandText = "UPDATE DetectionEvents SET PayloadJson = $payload WHERE Sequence = $sequence;";
        // Scenario storage owns references only. Components and images are
        // hydrated from the original observations for API compatibility.
        DetectionEventEnvelope payload = envelope;
        if (envelope.RecordKind == "Scenario")
        {
            payload = JsonSerializer.Deserialize<DetectionEventEnvelope>(JsonSerializer.Serialize(envelope, ServiceJson.Options), ServiceJson.Options)!;
            payload.Components.Clear();
            payload.Artifacts.Clear();
            foreach ((string kind, long detectionId) in envelope.DetectionIds)
            {
                using SqliteCommand reference = _connection.CreateCommand();
                reference.Transaction = transaction;
                reference.CommandText = "INSERT INTO ScenarioDetections(EventSequence, ComponentKind, DetectionSequence) SELECT $event, $kind, Sequence FROM DetectionEvents WHERE Sequence = $detection AND RecordKind = 'Detection';";
                Add(reference, "$event", sequence);
                Add(reference, "$kind", kind);
                Add(reference, "$detection", detectionId);
                if (reference.ExecuteNonQuery() != 1)
                    throw new InvalidDataException("Scenario observation reference is unavailable.");
            }
        }
        Add(update, "$payload", JsonSerializer.Serialize(payload, ServiceJson.Options));
        Add(update, "$sequence", sequence);
        update.ExecuteNonQuery();
    }

    private void WriteEventHistory(
        SqliteTransaction transaction, DetectionEventEnvelope envelope, long sequence, string? historyKey)
    {
        if (!string.IsNullOrWhiteSpace(historyKey))
        {
            using SqliteCommand detectionHistory = _connection.CreateCommand();
            detectionHistory.Transaction = transaction;
            detectionHistory.CommandText = "INSERT INTO DetectionHistory(EventSequence, HistoryKey, OccurredAtUtc) VALUES ($sequence, $key, $occurred);";
            Add(detectionHistory, "$sequence", sequence);
            Add(detectionHistory, "$key", historyKey);
            Add(detectionHistory, "$occurred", envelope.OccurredAtUtc.ToUniversalTime().ToString("O"));
            detectionHistory.ExecuteNonQuery();
        }

        if (envelope.Trigger["matchingTriggerKeys"] is JsonObject triggerKeys)
        {
            foreach ((string triggerId, JsonNode? keyNode) in triggerKeys)
            {
                if (keyNode?.GetValue<string>() is not string triggerKey) continue;
                using SqliteCommand history = _connection.CreateCommand();
                history.Transaction = transaction;
                history.CommandText = "INSERT INTO TriggerHistory(EventSequence, TriggerId, TriggerKey, OccurredAtUtc) VALUES ($sequence, $triggerId, $triggerKey, $occurred);";
                Add(history, "$sequence", sequence);
                Add(history, "$triggerId", triggerId);
                Add(history, "$triggerKey", ScenarioEngine.NormalizeTriggerKey(triggerKey));
                Add(history, "$occurred", envelope.OccurredAtUtc.ToUniversalTime().ToString("O"));
                history.ExecuteNonQuery();
            }
        }
    }

    private void WriteScenarioCompletion(
        SqliteTransaction transaction, DetectionEventEnvelope envelope, long sequence, IReadOnlyList<InvocationDefinition>? invocations)
    {
        if (envelope.RecordKind == "Scenario")
        {
            using SqliteCommand completion = _connection.CreateCommand();
            completion.Transaction = transaction;
            completion.CommandText = "INSERT INTO ScenarioCompletions(CompletionKey, EventSequence) VALUES ($key, $sequence);";
            Add(completion, "$key", ScenarioEngine.CompletionKey(envelope));
            Add(completion, "$sequence", sequence);
            completion.ExecuteNonQuery();
        }
        if (invocations is not null && envelope.RecordKind == "Scenario")
        {
            foreach (InvocationDefinition invocation in invocations.Where(item => item.Enabled))
            {
                using SqliteCommand job = _connection.CreateCommand();
                job.Transaction = transaction;
                job.CommandText = "INSERT OR IGNORE INTO InvocationJobs(EventSequence, EventId, InvocationId, Status, AttemptCount, CreatedAtUtc) VALUES ($sequence, $eventId, $invocationId, 'Pending', 0, $created);";
                Add(job, "$sequence", sequence);
                Add(job, "$eventId", envelope.EventId);
                Add(job, "$invocationId", invocation.Id);
                Add(job, "$created", DateTime.UtcNow.ToString("O", System.Globalization.CultureInfo.InvariantCulture));
                job.ExecuteNonQuery();
            }
        }
    }

    public IReadOnlyList<InvocationJobRecord> ReadPendingInvocationJobs(DateTime utcNow, int limit = 50)
    {
        lock (_gate)
        {
            ThrowIfDisposed();
            limit = Math.Clamp(limit, 1, 500);
            using SqliteCommand command = _connection.CreateCommand();
            command.CommandText = "SELECT JobId, EventSequence, EventId, InvocationId, Status, AttemptCount, NextAttemptUtc, LastError, CreatedAtUtc, UpdatedAtUtc FROM InvocationJobs WHERE Status = 'Pending' AND (NextAttemptUtc IS NULL OR NextAttemptUtc <= $now) AND EventSequence < $pending ORDER BY JobId LIMIT $limit;";
            Add(command, "$pending", NotificationCutoff);
            Add(command, "$now", utcNow.ToString("O", System.Globalization.CultureInfo.InvariantCulture));
            Add(command, "$limit", limit);
            using SqliteDataReader reader = command.ExecuteReader();
            var result = new List<InvocationJobRecord>();
            while (reader.Read()) result.Add(ReadJob(reader));
            return result;
        }
    }

    public InvocationJobRecord? GetInvocationJob(long jobId)
    {
        lock (_gate)
        {
            ThrowIfDisposed();
            using SqliteCommand command = _connection.CreateCommand();
            command.CommandText = "SELECT JobId, EventSequence, EventId, InvocationId, Status, AttemptCount, NextAttemptUtc, LastError, CreatedAtUtc, UpdatedAtUtc FROM InvocationJobs WHERE JobId = $id;";
            Add(command, "$id", jobId);
            using SqliteDataReader reader = command.ExecuteReader();
            return reader.Read() ? ReadJob(reader) : null;
        }
    }

    public void MarkInvocationJob(long jobId, string status, int attemptCount, DateTime? nextAttemptUtc, string? lastError)
    {
        lock (_gate)
        {
            ThrowIfDisposed();
            using SqliteCommand command = _connection.CreateCommand();
            command.CommandText = "UPDATE InvocationJobs SET Status = $status, AttemptCount = $attempt, NextAttemptUtc = $next, LastError = $error, UpdatedAtUtc = $updated WHERE JobId = $id;";
            Add(command, "$status", status);
            Add(command, "$attempt", attemptCount);
            Add(command, "$next", nextAttemptUtc?.ToUniversalTime().ToString("O", System.Globalization.CultureInfo.InvariantCulture) ?? (object)DBNull.Value);
            Add(command, "$error", lastError ?? (object)DBNull.Value);
            Add(command, "$updated", DateTime.UtcNow.ToString("O", System.Globalization.CultureInfo.InvariantCulture));
            Add(command, "$id", jobId);
            command.ExecuteNonQuery();
        }
    }

    public void ResetRunningInvocationJobs()
    {
        lock (_gate)
        {
            ThrowIfDisposed();
            using SqliteCommand command = _connection.CreateCommand();
            command.CommandText = "UPDATE InvocationJobs SET Status = 'Pending', NextAttemptUtc = NULL, UpdatedAtUtc = $updated WHERE Status = 'Running';";
            Add(command, "$updated", DateTime.UtcNow.ToString("O", System.Globalization.CultureInfo.InvariantCulture));
            command.ExecuteNonQuery();
        }
    }

    public void AddInvocationLog(InvocationLogRecord log)
    {
        lock (_gate)
        {
            ThrowIfDisposed();
            using SqliteCommand command = _connection.CreateCommand();
            command.CommandText = "INSERT INTO InvocationLogs(JobId, EventSequence, EventId, InvocationId, InvocationName, StepOrder, Status, Attempt, StartedAtUtc, CompletedAtUtc, Method, Target, RequestPayload, ResponseStatusCode, ResponseBody, Error) VALUES ($job, $sequence, $eventId, $invocationId, $name, $step, $status, $attempt, $started, $completed, $method, $target, $payload, $code, $body, $error);";
            Add(command, "$job", log.JobId);
            Add(command, "$sequence", log.EventSequence);
            Add(command, "$eventId", log.EventId);
            Add(command, "$invocationId", log.InvocationId);
            Add(command, "$name", log.InvocationName);
            Add(command, "$step", log.StepOrder);
            Add(command, "$status", log.Status);
            Add(command, "$attempt", log.Attempt);
            Add(command, "$started", log.StartedAtUtc.ToUniversalTime().ToString("O"));
            Add(command, "$completed", log.CompletedAtUtc?.ToUniversalTime().ToString("O") ?? (object)DBNull.Value);
            Add(command, "$method", log.Method);
            Add(command, "$target", log.Target);
            Add(command, "$payload", log.RequestPayload ?? (object)DBNull.Value);
            Add(command, "$code", log.ResponseStatusCode ?? (object)DBNull.Value);
            Add(command, "$body", log.ResponseBody ?? (object)DBNull.Value);
            Add(command, "$error", log.Error ?? (object)DBNull.Value);
            command.ExecuteNonQuery();
        }
    }

    public IReadOnlyList<InvocationLogRecord> ReadInvocationLogs(int limit = 200, string? invocationId = null, string? status = null)
    {
        lock (_gate)
        {
            ThrowIfDisposed();
            limit = Math.Clamp(limit, 1, 1000);
            var predicates = new List<string>();
            if (!string.IsNullOrWhiteSpace(invocationId))
                predicates.Add("l.InvocationId = $invocationId");
            if (!string.IsNullOrWhiteSpace(status)) predicates.Add("l.Status = $status");
            string where = predicates.Count == 0 ? string.Empty : " WHERE " + string.Join(" AND ", predicates);
            using SqliteCommand command = _connection.CreateCommand();
            command.CommandText = $"SELECT l.LogId, l.JobId, l.EventSequence, l.EventId, l.InvocationId, l.InvocationName, l.StepOrder, l.Status, l.Attempt, l.StartedAtUtc, l.CompletedAtUtc, l.Method, l.Target, l.RequestPayload, l.ResponseStatusCode, l.ResponseBody, l.Error, e.OccurredAtUtc FROM InvocationLogs l LEFT JOIN DetectionEvents e ON e.Sequence = l.EventSequence{where} ORDER BY l.LogId DESC LIMIT $limit;";
            if (!string.IsNullOrWhiteSpace(invocationId)) Add(command, "$invocationId", invocationId!);
            if (!string.IsNullOrWhiteSpace(status)) Add(command, "$status", status!);
            Add(command, "$limit", limit);
            using SqliteDataReader reader = command.ExecuteReader();
            var result = new List<InvocationLogRecord>();
            while (reader.Read()) result.Add(ReadLog(reader));
            return result;
        }
    }

    public string? GetInvocationJobStatus(long eventSequence, string invocationId)
    {
        lock (_gate)
        {
            ThrowIfDisposed();
            using SqliteCommand command = _connection.CreateCommand();
            command.CommandText = "SELECT Status FROM InvocationJobs WHERE EventSequence = $sequence AND InvocationId = $invocationId LIMIT 1;";
            Add(command, "$sequence", eventSequence);
            Add(command, "$invocationId", invocationId);
            return command.ExecuteScalar() as string;
        }
    }

    private static InvocationJobRecord ReadJob(SqliteDataReader reader) => new(
        reader.GetInt64(0), reader.GetInt64(1), reader.GetString(2), reader.GetString(3), reader.GetString(4), reader.GetInt32(5),
        ParseDate(reader.IsDBNull(6) ? null : reader.GetString(6)), reader.IsDBNull(7) ? null : reader.GetString(7),
        ParseDate(reader.GetString(8)) ?? DateTime.UtcNow, ParseDate(reader.IsDBNull(9) ? null : reader.GetString(9)));

    private static InvocationLogRecord ReadLog(SqliteDataReader reader) => new(
        reader.GetInt64(0), reader.GetInt64(1), reader.GetInt64(2), reader.GetString(3), reader.GetString(4), reader.GetString(5),
        reader.GetInt32(6), reader.GetString(7), reader.GetInt32(8), ParseDate(reader.GetString(9)) ?? DateTime.UtcNow,
        ParseDate(reader.IsDBNull(10) ? null : reader.GetString(10)), reader.GetString(11), reader.GetString(12),
        reader.IsDBNull(13) ? null : reader.GetString(13), reader.IsDBNull(14) ? null : reader.GetInt32(14),
        reader.IsDBNull(15) ? null : reader.GetString(15), reader.IsDBNull(16) ? null : reader.GetString(16),
        ParseDate(reader.IsDBNull(17) ? null : reader.GetString(17)));

    private static DateTime? ParseDate(string? value) => DateTime.TryParse(value, null, System.Globalization.DateTimeStyles.RoundtripKind, out DateTime parsed) ? parsed : null;

    public IReadOnlyList<DetectionEventEnvelope> ReadAfter(
        long afterSequence,
        int limit,
        long? maximumSequence = null,
        bool scenariosOnly = false,
        string? recordKind = null,
        EventHistoryFilter? filter = null)
    {
        lock (_gate)
        {
            ThrowIfDisposed();
            limit = Math.Clamp(limit, 1, 2000);
            using SqliteCommand command = _connection.CreateCommand();
            recordKind = scenariosOnly ? "Scenario" : NormalizeRecordKind(recordKind);
            string kindFilter = recordKind is null ? "" : " AND RecordKind = $kind";
            command.CommandText = $"SELECT Sequence, PayloadJson FROM DetectionEvents WHERE Sequence > $after{kindFilter}{filter?.Bind(command)}{(maximumSequence is null ? "" : " AND Sequence <= $maximum")} ORDER BY Sequence LIMIT $limit;";
            Add(command, "$after", afterSequence);
            Add(command, "$limit", limit);
            if (recordKind is not null) Add(command, "$kind", recordKind);
            if (maximumSequence is not null) Add(command, "$maximum", maximumSequence.Value);
            return ReadEventPage(command);
        }
    }

    public DetectionEventEnvelope? Get(string eventId)
    {
        lock (_gate)
        {
            using SqliteCommand command = _connection.CreateCommand();
            command.CommandText = "SELECT Sequence, PayloadJson FROM DetectionEvents WHERE EventId = $id OR Sequence = $sequence;";
            Add(command, "$id", eventId);
            Add(command, "$sequence", long.TryParse(eventId, out long recordId) ? recordId : -1);
            using SqliteDataReader reader = command.ExecuteReader();
            if (!reader.Read()) return null;
            DetectionEventEnvelope? item = JsonSerializer.Deserialize<DetectionEventEnvelope>(reader.GetString(1), ServiceJson.Options);
            if (item is not null) item.Sequence = reader.GetInt64(0);
            reader.Close();
            if (item is not null) Hydrate(item);
            return item;
        }
    }

    public DetectionEventEnvelope? ReadLatest()
    {
        lock (_gate)
        {
            ThrowIfDisposed();
            using SqliteCommand command = _connection.CreateCommand();
            command.CommandText = "SELECT Sequence, PayloadJson FROM DetectionEvents ORDER BY Sequence DESC LIMIT 1;";
            using SqliteDataReader reader = command.ExecuteReader();
            if (!reader.Read()) return null;
            DetectionEventEnvelope? item = JsonSerializer.Deserialize<DetectionEventEnvelope>(reader.GetString(1), ServiceJson.Options);
            if (item is not null) item.Sequence = reader.GetInt64(0);
            reader.Close();
            if (item is not null) Hydrate(item);
            return item;
        }
    }

    public DetectionEventEnvelope? ReadLatestScenario()
    {
        lock (_gate)
        {
            using var command = _connection.CreateCommand();
            command.CommandText = "SELECT EventId FROM DetectionEvents WHERE RecordKind = 'Scenario' AND Sequence < $pending ORDER BY Sequence DESC LIMIT 1;";
            Add(command, "$pending", NotificationCutoff);
            return command.ExecuteScalar() is string id ? Get(id) : null;
        }
    }

    public IReadOnlyList<DetectionEventEnvelope> ReadLatest(int limit, string? recordKind = null, EventHistoryFilter? filter = null) => ReadLatestBefore(null, limit, recordKind, filter);

    public IReadOnlyList<DetectionEventEnvelope> ReadLatestBefore(long? beforeSequence, int limit, string? recordKind = null, EventHistoryFilter? filter = null)
    {
        lock (_gate)
        {
            ThrowIfDisposed();
            limit = Math.Clamp(limit, 1, 2000);
            using SqliteCommand command = _connection.CreateCommand();
            recordKind = NormalizeRecordKind(recordKind);
            var predicates = new List<string>();
            if (beforeSequence is not null) predicates.Add("Sequence < $before");
            if (recordKind is not null) predicates.Add("RecordKind = $kind");
            string where = predicates.Count == 0 ? "1 = 1" : string.Join(" AND ", predicates);
            command.CommandText = $"SELECT Sequence, PayloadJson FROM DetectionEvents WHERE {where}{filter?.Bind(command)} ORDER BY Sequence DESC LIMIT $limit;";
            Add(command, "$limit", limit);
            if (beforeSequence is not null) Add(command, "$before", beforeSequence.Value);
            if (recordKind is not null) Add(command, "$kind", recordKind);
            return ReadEventPage(command);
        }
    }

    private IReadOnlyList<DetectionEventEnvelope> ReadEventPage(SqliteCommand command)
    {
        using SqliteDataReader reader = command.ExecuteReader();
        var result = new List<DetectionEventEnvelope>();
        while (reader.Read())
        {
            DetectionEventEnvelope? item = JsonSerializer.Deserialize<DetectionEventEnvelope>(reader.GetString(1), ServiceJson.Options);
            if (item is null) continue;
            item.Sequence = reader.GetInt64(0);
            result.Add(item);
        }

        reader.Close();
        foreach (var item in result)
            Hydrate(item);
        return result;
    }

    // Canonical values retain case-insensitive API filters while using the
    // binary RecordKind/Sequence index rather than scanning and hydrating history.
    private static string? NormalizeRecordKind(string? recordKind) =>
        string.IsNullOrWhiteSpace(recordKind) ? null :
        new[] { "Detection", "Scenario", "Legacy" }.FirstOrDefault(kind => kind.Equals(recordKind, StringComparison.OrdinalIgnoreCase)) ?? recordKind;

    public bool HasRecentTriggerEvent(string triggerId, string triggerKey, DateTime sinceUtc)
    {
        lock (_gate)
        {
            ThrowIfDisposed();
            using SqliteCommand command = _connection.CreateCommand();
            command.CommandText = "SELECT EXISTS(SELECT 1 FROM TriggerHistory WHERE TriggerId = $triggerId AND TriggerKey = $triggerKey AND OccurredAtUtc > $since LIMIT 1);";
            Add(command, "$triggerId", triggerId);
            Add(command, "$triggerKey", ScenarioEngine.NormalizeTriggerKey(triggerKey));
            Add(command, "$since", sinceUtc.ToUniversalTime().ToString("O", System.Globalization.CultureInfo.InvariantCulture));
            return Convert.ToInt32(command.ExecuteScalar(), System.Globalization.CultureInfo.InvariantCulture) != 0;
        }
    }

    public bool HasCompletion(DetectionEventEnvelope envelope)
    {
        lock (_gate)
        {
            using var command = _connection.CreateCommand();
            command.CommandText = "SELECT EXISTS(SELECT 1 FROM ScenarioCompletions WHERE CompletionKey = $key);";
            Add(command, "$key", ScenarioEngine.CompletionKey(envelope));
            return Convert.ToInt32(command.ExecuteScalar()) != 0;
        }
    }

    public (DetectionEventEnvelope Record, bool Created) AppendObservation(DetectionEventEnvelope observation, int cooldownSeconds)
    {
        lock (_gate)
        {
            string? key = DetectionRepeatPolicy.Key(observation);
            int cooldown = Math.Clamp(cooldownSeconds, 0, 3600);
            DetectionEventEnvelope? previous = key is not null && cooldown > 0
                ? FindRecentHistoryRecord(key, observation.OccurredAtUtc.AddSeconds(-cooldown)) : null;
            var record = previous ?? Append(observation, key);
            TouchSighting(record, observation.OccurredAtUtc,
                DetectionRepeatPolicy.FrameNumber(observation),
                observation.Source["processingSessionId"]?.ToString());
            return (record, previous is null);
        }
    }

    public DetectionEventEnvelope? FindRecentHistoryRecord(string key, DateTime sinceUtc)
    {
        lock (_gate)
        {
            using var command = _connection.CreateCommand();
            command.CommandText = "SELECT e.EventId FROM DetectionHistory h JOIN DetectionEvents e ON e.Sequence = h.EventSequence WHERE h.HistoryKey = $key AND h.OccurredAtUtc > $since ORDER BY h.OccurredAtUtc DESC LIMIT 1;";
            Add(command, "$key", key);
            Add(command, "$since", sinceUtc.ToUniversalTime().ToString("O"));
            return command.ExecuteScalar() is string id ? Get(id) : null;
        }
    }

    public void TouchSighting(DetectionEventEnvelope record, DateTime observedAtUtc, long frameSequence, string? sessionId = null)
    {
        lock (_gate)
        {
            using var command = _connection.CreateCommand();
            command.CommandText = """
                INSERT INTO RecordSightings(RecordSequence, CameraId, LastSeenAtUtc, LastFrameSequence, SightingCount, LastSessionId)
                VALUES ($sequence, $camera, $seen, $frame, 1, $session)
                ON CONFLICT(RecordSequence) DO UPDATE SET
                  LastFrameSequence = CASE WHEN excluded.LastSeenAtUtc >= LastSeenAtUtc THEN excluded.LastFrameSequence ELSE LastFrameSequence END,
                  LastSessionId = CASE WHEN excluded.LastSeenAtUtc >= LastSeenAtUtc THEN excluded.LastSessionId ELSE LastSessionId END,
                  LastSeenAtUtc = MAX(LastSeenAtUtc, excluded.LastSeenAtUtc), SightingCount = SightingCount + 1;
                SELECT LastSeenAtUtc, LastFrameSequence, SightingCount, LastSessionId FROM RecordSightings WHERE RecordSequence = $sequence;
                """;
            Add(command, "$sequence", record.Sequence);
            Add(command, "$camera", record.Source["cameraId"]?.ToString() ?? "");
            Add(command, "$seen", observedAtUtc.ToUniversalTime().ToString("O"));
            Add(command, "$frame", frameSequence);
            Add(command, "$session", sessionId ?? record.Source["processingSessionId"]?.ToString() ?? "");
            using var reader = command.ExecuteReader();
            if (reader.Read())
                ApplySighting(record, reader.GetString(0), reader.GetInt64(1), reader.GetInt64(2), reader.GetString(3));
        }
    }

    private static void ApplySighting(DetectionEventEnvelope record, string seenAt, long frame, long count, string session)
    {
        record.Source["lastSeenAtUtc"] = seenAt;
        record.Source["lastSeenFrameSequence"] = frame;
        record.Source["sightingCount"] = count;
        record.Source["lastSeenSessionId"] = session;
    }

    public bool UpdateObservationArtifacts(DetectionEventEnvelope observation)
    {
        lock (_gate)
        {
            using var command = _connection.CreateCommand();
            command.CommandText = "UPDATE DetectionEvents SET PayloadJson = $payload WHERE Sequence = $sequence AND RecordKind = 'Detection';";
            Add(command, "$payload", JsonSerializer.Serialize(observation, ServiceJson.Options));
            Add(command, "$sequence", observation.Sequence);
            return command.ExecuteNonQuery() == 1;
        }
    }

    public IReadOnlyList<DetectionEventEnvelope> ReadObservations(string cameraId, DateTime sinceUtc)
    {
        lock (_gate)
        {
            using var command = _connection.CreateCommand();
            command.CommandText = """
                SELECT d.Sequence, d.PayloadJson, s.LastSeenAtUtc, s.LastFrameSequence, s.SightingCount, s.LastSessionId
                FROM RecordSightings s JOIN DetectionEvents d ON d.Sequence = s.RecordSequence
                WHERE s.CameraId = $camera AND s.LastSeenAtUtc >= $since AND d.RecordKind = 'Detection'
                UNION ALL
                SELECT d.Sequence, d.PayloadJson, NULL, NULL, NULL, NULL FROM DetectionEvents d
                WHERE d.RecordKind = 'Detection' AND d.CameraId = $camera AND d.OccurredAtUtc >= $since
                  AND NOT EXISTS(SELECT 1 FROM RecordSightings s WHERE s.RecordSequence = d.Sequence)
                ORDER BY 1 DESC LIMIT 1025;
                """;
            Add(command, "$camera", cameraId);
            Add(command, "$since", sinceUtc.ToUniversalTime().ToString("O"));
            using var reader = command.ExecuteReader();
            var result = new List<DetectionEventEnvelope>();
            while (reader.Read())
            {
                var item = JsonSerializer.Deserialize<DetectionEventEnvelope>(reader.GetString(1), ServiceJson.Options)!;
                item.Sequence = reader.GetInt64(0);
                if (!reader.IsDBNull(2))
                    ApplySighting(item, reader.GetString(2), reader.GetInt64(3), reader.GetInt64(4), reader.GetString(5));
                result.Add(item);
            }
            // Fail closed on ambiguous overload instead of correlating a truncated set.
            return result.Count > 1024 ? [] : result;
        }
    }

    private void Hydrate(DetectionEventEnvelope envelope)
    {
        using (var sightings = _connection.CreateCommand())
        {
            sightings.CommandText = "SELECT LastSeenAtUtc, LastFrameSequence, SightingCount, LastSessionId FROM RecordSightings WHERE RecordSequence = $sequence;";
            Add(sightings, "$sequence", envelope.Sequence);
            using var sightingReader = sightings.ExecuteReader();
            if (sightingReader.Read())
                ApplySighting(envelope, sightingReader.GetString(0), sightingReader.GetInt64(1), sightingReader.GetInt64(2), sightingReader.GetString(3));
        }
        if (envelope.RecordKind != "Scenario") return;
        using var command = _connection.CreateCommand();
        command.CommandText = "SELECT r.ComponentKind, r.DetectionSequence, d.PayloadJson FROM ScenarioDetections r JOIN DetectionEvents d ON d.Sequence = r.DetectionSequence WHERE r.EventSequence = $sequence;";
        Add(command, "$sequence", envelope.Sequence);
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            string kind = reader.GetString(0);
            var observation = JsonSerializer.Deserialize<DetectionEventEnvelope>(reader.GetString(2), ServiceJson.Options)!;
            envelope.DetectionIds[kind] = reader.GetInt64(1);
            if (observation.Components.TryGetValue(kind, out var component))
                envelope.Components[kind] = component;
            if (envelope.Source["includeArtifacts"]?.GetValue<bool>() != false)
                envelope.Artifacts.AddRange(observation.Artifacts);
        }
    }

    public bool HasRecentDetectionEvent(string historyKey, DateTime sinceUtc)
    {
        lock (_gate)
        {
            ThrowIfDisposed();
            using SqliteCommand command = _connection.CreateCommand();
            command.CommandText = "SELECT EXISTS(SELECT 1 FROM DetectionHistory WHERE HistoryKey = $key AND OccurredAtUtc >= $since LIMIT 1);";
            Add(command, "$key", historyKey);
            Add(command, "$since", sinceUtc.ToUniversalTime().ToString("O", System.Globalization.CultureInfo.InvariantCulture));
            return Convert.ToInt32(command.ExecuteScalar(), System.Globalization.CultureInfo.InvariantCulture) != 0;
        }
    }

    public IReadOnlyList<string> Delete(
        DateTime? fromUtc,
        DateTime? toUtc,
        string? recordKind = null,
        string? scenario = null,
        EventHistoryFilter? filter = null)
        => DeleteRecords(fromUtc, toUtc, recordKind, scenario, null, filter).Records.Select(record => record.EventId).ToArray();

    public EventDeletionBatch DeleteBatch(
        DateTime? fromUtc,
        DateTime? toUtc,
        string? recordKind,
        string? scenario,
        EventHistoryFilter? filter,
        long afterSequence,
        long maximumSequence,
        int limit = 200)
    {
        if (limit is < 1 or > 1000) throw new ArgumentOutOfRangeException(nameof(limit));
        var (records, cursor) = DeleteRecords(fromUtc, toUtc, recordKind, scenario, null, filter, afterSequence, maximumSequence, limit);
        return new(records.Select(record => record.EventId).ToArray(), cursor);
    }

    public IReadOnlyList<string> DeleteEvent(string eventId) => DeleteEventWithArtifacts(eventId).Select(record => record.EventId).ToArray();

    internal IReadOnlyList<DeletedEvent> DeleteEventWithArtifacts(string eventId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(eventId);
        return DeleteRecords(null, null, null, null, eventId).Records;
    }

    // One deletion worker owns this SQLite queue. It snapshots IDs, not payloads,
    // so live arrivals cannot extend the operation and managed memory stays bounded.
    public long PrepareDeletion(EventDeletionRequest request)
    {
        lock (_gate)
        {
            ThrowIfDisposed();
            using var command = _connection.CreateCommand();
            var predicates = new List<string>();
            if (request.FromUtc is { } from)
            {
                predicates.Add("OccurredAtUtc >= $from");
                Add(command, "$from", from.ToUniversalTime().ToString("O"));
            }
            if (request.ToUtc is { } to)
            {
                predicates.Add("OccurredAtUtc <= $to");
                Add(command, "$to", to.ToUniversalTime().ToString("O"));
            }
            if (NormalizeRecordKind(request.RecordKind) is { } kind)
            {
                predicates.Add("RecordKind = $kind");
                Add(command, "$kind", kind);
            }
            if (!string.IsNullOrWhiteSpace(request.Scenario))
            {
                predicates.Add("Scenario = $scenario COLLATE NOCASE");
                Add(command, "$scenario", request.Scenario);
            }
            if (request.EventId is { } id)
            {
                predicates.Add("EventId = $id");
                Add(command, "$id", id);
            }
            var filterSql = new EventHistoryFilter(request.ScenarioId, request.TriggerId, request.TaskId).Bind(command);
            command.CommandText = $"""
                CREATE TEMP TABLE IF NOT EXISTS HistoryDeletionQueue(Sequence INTEGER PRIMARY KEY, OccurredAtUtc TEXT NOT NULL);
                CREATE INDEX IF NOT EXISTS temp.IX_HistoryDeletionQueue_Oldest ON HistoryDeletionQueue(OccurredAtUtc, Sequence);
                DELETE FROM HistoryDeletionQueue;
                INSERT INTO HistoryDeletionQueue SELECT Sequence, OccurredAtUtc FROM DetectionEvents
                    WHERE {string.Join(" AND ", predicates.Prepend("1=1"))}{filterSql};
                SELECT COUNT(*) FROM HistoryDeletionQueue;
                """;
            return Convert.ToInt64(command.ExecuteScalar());
        }
    }

    public (IReadOnlyList<string> EventIds, long ProcessedCount) DeleteQueuedBatch(int limit = 200)
    {
        var (records, processed) = DeleteQueuedBatchWithArtifacts(limit);
        return (records.Select(record => record.EventId).ToArray(), processed);
    }

    internal (IReadOnlyList<DeletedEvent> Records, long ProcessedCount) DeleteQueuedBatchWithArtifacts(int limit = 200)
    {
        if (limit is < 1 or > 1000) throw new ArgumentOutOfRangeException(nameof(limit));
        lock (_gate)
        {
            ThrowIfDisposed();
            using var transaction = _connection.BeginTransaction();
            using var select = _connection.CreateCommand();
            select.Transaction = transaction;
            Add(select, "$limit", limit);
            select.CommandText = """
                CREATE TEMP TABLE IF NOT EXISTS RecordsToDelete(Sequence INTEGER PRIMARY KEY);
                DELETE FROM RecordsToDelete;
                INSERT INTO RecordsToDelete SELECT Sequence FROM HistoryDeletionQueue ORDER BY OccurredAtUtc, Sequence LIMIT $limit;
                """;
            select.ExecuteNonQuery();
            var records = CollectDeletionRecords(transaction);
            using var delete = _connection.CreateCommand();
            delete.Transaction = transaction;
            delete.CommandText = """
                DELETE FROM ScenarioDetections WHERE EventSequence IN (SELECT Sequence FROM RecordsToDelete);
                DELETE FROM DetectionEvents WHERE Sequence IN (SELECT Sequence FROM RecordsToDelete);
                DELETE FROM HistoryDeletionQueue WHERE Sequence IN (SELECT Sequence FROM RecordsToDelete);
                SELECT changes();
                """;
            long processed = Convert.ToInt64(delete.ExecuteScalar());
            transaction.Commit();
            return (records, processed);
        }
    }

    public void ClearDeletionQueue()
    {
        lock (_gate)
        {
            using var command = _connection.CreateCommand();
            command.CommandText = "DROP TABLE IF EXISTS temp.HistoryDeletionQueue;";
            command.ExecuteNonQuery();
        }
    }

    private (List<DeletedEvent> Records, long LastSequence) DeleteRecords(
        DateTime? fromUtc,
        DateTime? toUtc,
        string? recordKind,
        string? scenario,
        string? eventId,
        EventHistoryFilter? filter = null,
        long afterSequence = 0,
        long maximumSequence = long.MaxValue,
        int limit = int.MaxValue)
    {
        recordKind = NormalizeRecordKind(recordKind);
        if (recordKind is not null && recordKind is not ("Detection" or "Scenario" or "Legacy"))
            throw new ArgumentException("Unsupported record kind.", nameof(recordKind));
        if (fromUtc is not null && toUtc is not null && fromUtc.Value.ToUniversalTime() > toUtc.Value.ToUniversalTime())
            throw new ArgumentException("The deletion range is reversed.", nameof(fromUtc));
        lock (_gate)
        {
            ThrowIfDisposed();
            using var transaction = _connection.BeginTransaction();
            using var select = _connection.CreateCommand();
            select.Transaction = transaction;
            // Include dependent scenario records even if they lie outside the
            // requested range. No surviving event may contain a dangling reference.
            // Avoid optional-parameter OR predicates: they force SQLite to scan
            // payload rows instead of seeking the record-kind/sequence index.
            var predicates = new List<string> { "Sequence > $after", "Sequence <= $maximum" };
            Add(select, "$after", afterSequence);
            Add(select, "$maximum", maximumSequence);
            Add(select, "$limit", limit);
            if (fromUtc is not null)
            {
                predicates.Add("OccurredAtUtc >= $from");
                Add(select, "$from", fromUtc.Value.ToUniversalTime().ToString("O"));
            }
            if (toUtc is not null)
            {
                predicates.Add("OccurredAtUtc <= $to");
                Add(select, "$to", toUtc.Value.ToUniversalTime().ToString("O"));
            }
            if (recordKind is not null)
            {
                predicates.Add("RecordKind = $kind");
                Add(select, "$kind", recordKind);
            }
            if (!string.IsNullOrWhiteSpace(scenario))
            {
                predicates.Add("Scenario = $scenario COLLATE NOCASE");
                Add(select, "$scenario", scenario);
            }
            if (eventId is not null)
            {
                predicates.Add("EventId = $id");
                Add(select, "$id", eventId);
            }
            string filterSql = filter?.Bind(select) ?? "";
            select.CommandText = $"""
                CREATE TEMP TABLE IF NOT EXISTS RecordsToDelete(Sequence INTEGER PRIMARY KEY);
                DELETE FROM RecordsToDelete;
                INSERT INTO RecordsToDelete SELECT Sequence FROM DetectionEvents
                WHERE {string.Join(" AND ", predicates)}{filterSql} ORDER BY Sequence LIMIT $limit;
                SELECT COALESCE(MAX(Sequence), $after) FROM RecordsToDelete;
                """;
            // Advance by selected roots, not cascaded scenarios, which may have
            // higher sequences than roots still waiting in the next batch.
            long lastSequence = Convert.ToInt64(select.ExecuteScalar());
            var records = CollectDeletionRecords(transaction);
            using var delete = _connection.CreateCommand();
            delete.Transaction = transaction;
            delete.CommandText = """
                DELETE FROM ScenarioDetections WHERE EventSequence IN (SELECT Sequence FROM RecordsToDelete);
                DELETE FROM DetectionEvents WHERE Sequence IN (SELECT Sequence FROM RecordsToDelete);
                DELETE FROM RecordsToDelete;
                """;
            delete.ExecuteNonQuery();
            transaction.Commit();
            return (records, lastSequence);
        }
    }

    private List<DeletedEvent> CollectDeletionRecords(SqliteTransaction transaction)
    {
        using var command = _connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            INSERT OR IGNORE INTO RecordsToDelete SELECT EventSequence FROM ScenarioDetections
            WHERE DetectionSequence IN (SELECT Sequence FROM RecordsToDelete);
            SELECT EventId, OccurredAtUtc, json_extract(PayloadJson, '$.artifacts[0].relativePath')
            FROM DetectionEvents WHERE Sequence IN (SELECT Sequence FROM RecordsToDelete);
            """;
        var records = new List<DeletedEvent>();
        using var reader = command.ExecuteReader();
        while (reader.Read())
            records.Add(new(reader.GetString(0), reader.GetDateTime(1), reader.IsDBNull(2) ? null : reader.GetString(2)));
        return records;
    }

    public void MarkArtifactsComplete(long sequence)
    {
        lock (_gate) _scenariosAwaitingArtifacts.Remove(sequence);
    }

    public long CurrentSequence(bool readyForNotifications = false)
    {
        lock (_gate)
        {
            if (readyForNotifications && _scenariosAwaitingArtifacts.Count > 0)
                return _scenariosAwaitingArtifacts.Min - 1;
            using SqliteCommand command = _connection.CreateCommand();
            command.CommandText = "SELECT COALESCE(MAX(Sequence), 0) FROM DetectionEvents;";
            return Convert.ToInt64(command.ExecuteScalar(), System.Globalization.CultureInfo.InvariantCulture);
        }
    }

    public long? OldestSequence()
    {
        lock (_gate)
        {
            using SqliteCommand command = _connection.CreateCommand();
            command.CommandText = "SELECT MIN(Sequence) FROM DetectionEvents;";
            object? value = command.ExecuteScalar();
            return value is null || value == DBNull.Value ? null : Convert.ToInt64(value, System.Globalization.CultureInfo.InvariantCulture);
        }
    }

    private void EnsureSchema()
    {
        using SqliteCommand command = _connection.CreateCommand();
        CreateEventTables(command);
        using SqliteCommand columns = _connection.CreateCommand();
        EnsureEventColumns(columns);

        using var schema = _connection.CreateCommand();
        CreateScenarioTables(schema);
        using var sightingColumns = _connection.CreateCommand();
        EnsureSightingSessionColumn(sightingColumns);

        MigrateTriggerCooldownKeys();
    }

    private static void CreateEventTables(SqliteCommand command)
    {
        command.CommandText = """
            CREATE TABLE IF NOT EXISTS DetectionEvents(
                Sequence INTEGER PRIMARY KEY AUTOINCREMENT,
                EventId TEXT NOT NULL UNIQUE,
                EventType TEXT NOT NULL,
                Scenario TEXT NOT NULL,
                OccurredAtUtc TEXT NOT NULL,
                PayloadJson TEXT NOT NULL
            );
            CREATE INDEX IF NOT EXISTS IX_DetectionEvents_EventId ON DetectionEvents(EventId);
            CREATE INDEX IF NOT EXISTS IX_DetectionEvents_OccurredAtUtc ON DetectionEvents(OccurredAtUtc);
            CREATE TABLE IF NOT EXISTS DetectionHistory(
                EventSequence INTEGER PRIMARY KEY,
                HistoryKey TEXT NOT NULL,
                OccurredAtUtc TEXT NOT NULL,
                FOREIGN KEY(EventSequence) REFERENCES DetectionEvents(Sequence) ON DELETE CASCADE
            );
            CREATE INDEX IF NOT EXISTS IX_DetectionHistory_Lookup ON DetectionHistory(HistoryKey, OccurredAtUtc);
            CREATE TABLE IF NOT EXISTS TriggerHistory(
                EventSequence INTEGER NOT NULL,
                TriggerId TEXT NOT NULL,
                TriggerKey TEXT NOT NULL,
                OccurredAtUtc TEXT NOT NULL,
                PRIMARY KEY(EventSequence, TriggerId),
                FOREIGN KEY(EventSequence) REFERENCES DetectionEvents(Sequence) ON DELETE CASCADE
            );
            CREATE INDEX IF NOT EXISTS IX_TriggerHistory_Lookup ON TriggerHistory(TriggerId, TriggerKey, OccurredAtUtc);
            CREATE TABLE IF NOT EXISTS InvocationJobs(
                JobId INTEGER PRIMARY KEY AUTOINCREMENT,
                EventSequence INTEGER NOT NULL,
                EventId TEXT NOT NULL,
                InvocationId TEXT NOT NULL,
                Status TEXT NOT NULL,
                AttemptCount INTEGER NOT NULL DEFAULT 0,
                NextAttemptUtc TEXT NULL,
                LastError TEXT NULL,
                CreatedAtUtc TEXT NOT NULL,
                UpdatedAtUtc TEXT NULL,
                UNIQUE(EventSequence, InvocationId),
                FOREIGN KEY(EventSequence) REFERENCES DetectionEvents(Sequence) ON DELETE CASCADE
            );
            CREATE INDEX IF NOT EXISTS IX_InvocationJobs_Pending ON InvocationJobs(Status, NextAttemptUtc);
            CREATE TABLE IF NOT EXISTS InvocationLogs(
                LogId INTEGER PRIMARY KEY AUTOINCREMENT,
                JobId INTEGER NOT NULL,
                EventSequence INTEGER NOT NULL,
                EventId TEXT NOT NULL,
                InvocationId TEXT NOT NULL,
                InvocationName TEXT NOT NULL,
                StepOrder INTEGER NOT NULL,
                Status TEXT NOT NULL,
                Attempt INTEGER NOT NULL,
                StartedAtUtc TEXT NOT NULL,
                CompletedAtUtc TEXT NULL,
                Method TEXT NOT NULL,
                Target TEXT NOT NULL,
                RequestPayload TEXT NULL,
                ResponseStatusCode INTEGER NULL,
                ResponseBody TEXT NULL,
                Error TEXT NULL,
                FOREIGN KEY(JobId) REFERENCES InvocationJobs(JobId) ON DELETE CASCADE
            );
            CREATE INDEX IF NOT EXISTS IX_InvocationLogs_Lookup ON InvocationLogs(InvocationId, Status, LogId);
            -- Foreign-key cascades otherwise scan the entire (potentially GBs)
            -- log table for every deleted job while holding the store lock.
            CREATE INDEX IF NOT EXISTS IX_InvocationLogs_JobId ON InvocationLogs(JobId);
            """;
        command.ExecuteNonQuery();
    }

    private void EnsureEventColumns(SqliteCommand columns)
    {
        columns.CommandText = "PRAGMA table_info(DetectionEvents);";
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        using (var reader = columns.ExecuteReader())
        {
            while (reader.Read())
                names.Add(reader.GetString(1));
        }
        foreach (string column in new[] { "RecordKind", "CameraId" })
        {
            if (names.Contains(column)) continue;
            using var alter = _connection.CreateCommand();
            alter.CommandText = $"ALTER TABLE DetectionEvents ADD COLUMN {column} TEXT NOT NULL DEFAULT '{(column == "RecordKind" ? "Legacy" : "")}';";
            alter.ExecuteNonQuery();
        }
    }

    private static void CreateScenarioTables(SqliteCommand schema)
    {
        schema.CommandText = """
            CREATE INDEX IF NOT EXISTS IX_DetectionEvents_Observations ON DetectionEvents(RecordKind, CameraId, OccurredAtUtc);
            CREATE INDEX IF NOT EXISTS IX_DetectionEvents_KindSequence ON DetectionEvents(RecordKind, Sequence);
            CREATE TABLE IF NOT EXISTS ScenarioDetections(
                EventSequence INTEGER NOT NULL,
                ComponentKind TEXT NOT NULL,
                DetectionSequence INTEGER NOT NULL,
                PRIMARY KEY(EventSequence, ComponentKind),
                FOREIGN KEY(EventSequence) REFERENCES DetectionEvents(Sequence) ON DELETE CASCADE,
                FOREIGN KEY(DetectionSequence) REFERENCES DetectionEvents(Sequence) ON DELETE RESTRICT
            );
            CREATE INDEX IF NOT EXISTS IX_ScenarioDetections_Observation ON ScenarioDetections(DetectionSequence);
            CREATE TABLE IF NOT EXISTS ScenarioCompletions(
                CompletionKey TEXT PRIMARY KEY,
                EventSequence INTEGER NOT NULL,
                FOREIGN KEY(EventSequence) REFERENCES DetectionEvents(Sequence) ON DELETE CASCADE
            );
            CREATE INDEX IF NOT EXISTS IX_ScenarioCompletions_EventSequence ON ScenarioCompletions(EventSequence);
            CREATE TABLE IF NOT EXISTS RecordSightings(
                RecordSequence INTEGER PRIMARY KEY,
                CameraId TEXT NOT NULL,
                LastSeenAtUtc TEXT NOT NULL,
                LastFrameSequence INTEGER NOT NULL,
                SightingCount INTEGER NOT NULL,
                LastSessionId TEXT NOT NULL DEFAULT '',
                FOREIGN KEY(RecordSequence) REFERENCES DetectionEvents(Sequence) ON DELETE CASCADE
            );
            CREATE INDEX IF NOT EXISTS IX_RecordSightings_Recent ON RecordSightings(CameraId, LastSeenAtUtc);
            """;
        schema.ExecuteNonQuery();
    }

    private void EnsureSightingSessionColumn(SqliteCommand sightingColumns)
    {
        sightingColumns.CommandText = "PRAGMA table_info(RecordSightings);";
        bool hasSession = false;
        using (var reader = sightingColumns.ExecuteReader())
        {
            while (reader.Read())
                hasSession |= reader.GetString(1) == "LastSessionId";
        }
        if (!hasSession)
        {
            using var alter = _connection.CreateCommand();
            alter.CommandText = "ALTER TABLE RecordSightings ADD COLUMN LastSessionId TEXT NOT NULL DEFAULT '';";
            alter.ExecuteNonQuery();
        }
    }

    private void MigrateTriggerCooldownKeys()
    {
        // Preserve active cooldowns when upgrading from keys scoped to a
        // scenario. The transaction and marker make this a one-time migration.
        using var transaction = _connection.BeginTransaction();
        using var command = _connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "CREATE TABLE IF NOT EXISTS SchemaMigrations(Name TEXT PRIMARY KEY); SELECT EXISTS(SELECT 1 FROM SchemaMigrations WHERE Name = 'TriggerCooldownAcrossScenarios');";
        bool applied = Convert.ToInt32(command.ExecuteScalar()) != 0;
        if (!applied)
        {
            _connection.CreateFunction<string, string>("normalize_trigger_cooldown", ScenarioEngine.NormalizeTriggerKey, isDeterministic: true);
            command.CommandText = "UPDATE TriggerHistory SET TriggerKey = normalize_trigger_cooldown(TriggerKey); INSERT INTO SchemaMigrations(Name) VALUES ('TriggerCooldownAcrossScenarios');";
            command.ExecuteNonQuery();
        }
        transaction.Commit();
    }

    private static void Add(SqliteCommand command, string name, object value) => command.Parameters.AddWithValue(name, value);

    private void ThrowIfDisposed()
    {
        if (_disposed)
            throw new ObjectDisposedException(nameof(EventStore));
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            _connection.Dispose();
        }
        GC.SuppressFinalize(this);
    }
}
