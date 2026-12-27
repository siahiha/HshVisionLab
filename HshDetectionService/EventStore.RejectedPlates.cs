using System.Drawing;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Data.Sqlite;

namespace HshDetectionService;

public sealed partial class EventStore
{
    private const string RejectedColumns = "Sequence, PayloadJson, LastSeenTicks, LastFrameSequence, SightingCount";
    private static readonly JsonSerializerOptions RejectedJson = new(ServiceJson.Options) { WriteIndented = false };

    private void EnsureRejectedPlateSchema()
    {
        using var command = _connection.CreateCommand();
        command.CommandText = """
            CREATE TABLE IF NOT EXISTS RejectedPlateDetections(
                Sequence INTEGER PRIMARY KEY AUTOINCREMENT, EventId TEXT NOT NULL UNIQUE,
                ScopeKey TEXT NOT NULL, TrackId INTEGER, TextKey TEXT NOT NULL,
                OccurredTicks INTEGER NOT NULL, LastSeenTicks INTEGER NOT NULL,
                LastFrameSequence INTEGER NOT NULL, SightingCount INTEGER NOT NULL DEFAULT 1,
                X INTEGER NOT NULL, Y INTEGER NOT NULL, Width INTEGER NOT NULL, Height INTEGER NOT NULL,
                PayloadJson TEXT NOT NULL);
            CREATE INDEX IF NOT EXISTS IX_RejectedPlate_Track ON RejectedPlateDetections(ScopeKey, TrackId, OccurredTicks DESC);
            CREATE INDEX IF NOT EXISTS IX_RejectedPlate_Text ON RejectedPlateDetections(ScopeKey, TextKey, OccurredTicks DESC);
            CREATE INDEX IF NOT EXISTS IX_RejectedPlate_Occurred ON RejectedPlateDetections(OccurredTicks);
            """;
        command.ExecuteNonQuery();
    }

    // Keep the first rejection, image and cooldown deadline. Only the matching
    // position and the sighting counters advance when the vehicle is seen again.
    public (DetectionEventEnvelope Record, bool Created) AppendRejectedPlate(DetectionEventEnvelope observation, int cooldownSeconds)
    {
        if (observation.RecordKind != "RejectedPlate" || !observation.Components.TryGetValue("plate", out var plate))
            throw new ArgumentException("Expected a rejected plate observation.", nameof(observation));
        string session = observation.Source["processingSessionId"]?.ToString() ?? "";
        string scope = JsonSerializer.Serialize(new[] { observation.Source["cameraId"]?.ToString(), observation.Source["roiId"]?.ToString(),
            observation.Source["taskId"]?.ToString(), session });
        int? track = session.Length > 0 && int.TryParse(plate["trackId"]?.ToString(), out int id) ? id : null;
        var bounds = plate["bounds"];
        int Coord(string key) => bounds?[key]?.GetValue<int>() ?? 0;
        var box = new Rectangle(Coord("x"), Coord("y"), Coord("width"), Coord("height"));
        string text = NormalizeRejectedText(plate["plateText"]?.ToString() ?? "");
        long ticks = observation.OccurredAtUtc.ToUniversalTime().Ticks;
        long frame = DetectionRepeatPolicy.FrameNumber(observation);

        lock (_gate)
        {
            using var transaction = _connection.BeginTransaction();
            using var command = _connection.CreateCommand();
            command.Transaction = transaction;
            Add(command, "$scope", scope);
            Add(command, "$track", (object?)track ?? DBNull.Value);
            Add(command, "$text", text);
            Add(command, "$now", ticks);
            Add(command, "$frame", frame);
            Add(command, "$x", box.X);
            Add(command, "$y", box.Y);
            Add(command, "$width", box.Width);
            Add(command, "$height", box.Height);
            int cooldown = Math.Clamp(cooldownSeconds, 0, 3600);
            long? match = null;
            if (cooldown > 0)
            {
                Add(command, "$since", ticks - TimeSpan.FromSeconds(cooldown).Ticks);
                match = FindRejectedRepeat(command, track, box, text, ticks);
            }
            if (match is long existing)
            {
                command.CommandText = """
                    UPDATE RejectedPlateDetections SET TrackId=COALESCE(TrackId,$track),
                        TextKey=CASE WHEN $now>=LastSeenTicks THEN $text ELSE TextKey END,
                        X=CASE WHEN $now>=LastSeenTicks THEN $x ELSE X END, Y=CASE WHEN $now>=LastSeenTicks THEN $y ELSE Y END,
                        Width=CASE WHEN $now>=LastSeenTicks THEN $width ELSE Width END,
                        Height=CASE WHEN $now>=LastSeenTicks THEN $height ELSE Height END,
                        LastFrameSequence=CASE WHEN $now>=LastSeenTicks THEN $frame ELSE LastFrameSequence END,
                        LastSeenTicks=MAX(LastSeenTicks,$now), SightingCount=SightingCount+1
                    WHERE Sequence=$sequence;
                    """;
                Add(command, "$sequence", existing);
                command.ExecuteNonQuery();
                command.CommandText = $"SELECT {RejectedColumns} FROM RejectedPlateDetections WHERE Sequence=$sequence";
                DetectionEventEnvelope previous;
                using (var reader = command.ExecuteReader())
                {
                    reader.Read();
                    previous = ReadRejectedRow(reader);
                }
                transaction.Commit();
                return (previous, false);
            }
            command.CommandText = """
                INSERT INTO RejectedPlateDetections(EventId,ScopeKey,TrackId,TextKey,OccurredTicks,LastSeenTicks,LastFrameSequence,X,Y,Width,Height,PayloadJson)
                VALUES ($id,$scope,$track,$text,$now,$now,$frame,$x,$y,$width,$height,$payload)
                RETURNING Sequence;
                """;
            Add(command, "$id", observation.EventId);
            Add(command, "$payload", JsonSerializer.Serialize(observation, RejectedJson));
            observation.Sequence = Convert.ToInt64(command.ExecuteScalar());
            transaction.Commit();
            ApplySighting(observation, new DateTime(ticks, DateTimeKind.Utc).ToString("O"), frame, 1, session);
            return (observation, true);
        }
    }

    private static long? FindRejectedRepeat(SqliteCommand command, int? track, Rectangle box, string text, long ticks)
    {
        if (track is not null)
        {
            command.CommandText = """
                SELECT Sequence FROM RejectedPlateDetections WHERE ScopeKey=$scope AND TrackId=$track
                    AND OccurredTicks>$since AND OccurredTicks<=$now ORDER BY OccurredTicks DESC LIMIT 1;
                """;
            if (command.ExecuteScalar() is long found) return found;
        }
        if (box.Width <= 0 || box.Height <= 0) return null;
        // A missing OCR identity is usable only across a short, spatially continuous sighting.
        // Positive tracks never merge with other positive tracks, even when OCR text matches.
        command.CommandText = $"""
            SELECT Sequence FROM RejectedPlateDetections WHERE ScopeKey=$scope AND TextKey=$text
                AND OccurredTicks>$since AND OccurredTicks<=$now AND LastSeenTicks<=$now
                AND ($frame=0 OR LastFrameSequence<>$frame)
                {(track.HasValue ? "AND TrackId IS NULL" : "")}
                {(text.Length == 0 ? "AND LastSeenTicks >= $continuity" : "")}
                AND X<$x+$width AND X+Width>$x AND Y<$y+$height AND Y+Height>$y
                AND (MIN(X+Width,$x+$width)-MAX(X,$x)) * (MIN(Y+Height,$y+$height)-MAX(Y,$y))
                    >= $areaFraction*(1.0*Width*Height+1.0*$width*$height)
            ORDER BY OccurredTicks DESC LIMIT 2;
            """;
        double iou = text.Length == 0 ? 0.55 : 0.40;
        Add(command, "$areaFraction", iou / (1 + iou));
        if (text.Length == 0) Add(command, "$continuity", ticks - TimeSpan.FromSeconds(1).Ticks);
        using var reader = command.ExecuteReader();
        if (!reader.Read()) return null;
        long sequence = reader.GetInt64(0);
        // Two plausible vehicles in the same region cannot be confidently correlated.
        return reader.Read() ? null : sequence;
    }

    private static string NormalizeRejectedText(string text)
    {
        var key = new StringBuilder(text.Length);
        foreach (char character in text)
        {
            if (char.IsDigit(character)) key.Append((char)('0' + (int)char.GetNumericValue(character)));
            else if (char.IsLetter(character)) key.Append(character switch
            {
                'ي' or 'ى' => 'ی',
                'ك' => 'ک',
                _ => char.ToUpperInvariant(character)
            });
        }
        return key.ToString();
    }

    public bool UpdateRejectedPlateArtifacts(DetectionEventEnvelope observation)
    {
        lock (_gate)
        {
            using var command = _connection.CreateCommand();
            command.CommandText = """
                UPDATE RejectedPlateDetections SET PayloadJson=json_set(PayloadJson,'$.artifacts',json($artifacts))
                WHERE Sequence=$sequence AND EventId=$id;
                """;
            Add(command, "$artifacts", JsonSerializer.Serialize(observation.Artifacts, RejectedJson));
            Add(command, "$sequence", observation.Sequence);
            Add(command, "$id", observation.EventId);
            return command.ExecuteNonQuery() == 1;
        }
    }

    public IReadOnlyList<DetectionEventEnvelope> ReadRejectedPlates(int limit = 50, long? beforeSequence = null)
    {
        lock (_gate)
        {
            using var command = _connection.CreateCommand();
            string predicate = beforeSequence.HasValue ? "WHERE Sequence < $before" : "";
            command.CommandText = $"SELECT {RejectedColumns} FROM RejectedPlateDetections {predicate} ORDER BY Sequence DESC LIMIT $limit";
            if (beforeSequence.HasValue) Add(command, "$before", beforeSequence.Value);
            Add(command, "$limit", Math.Clamp(limit, 1, 200));
            using var reader = command.ExecuteReader();
            var result = new List<DetectionEventEnvelope>();
            while (reader.Read()) result.Add(ReadRejectedRow(reader));
            return result;
        }
    }

    public DetectionEventEnvelope? GetRejectedPlate(string eventId)
    {
        lock (_gate)
        {
            using var command = _connection.CreateCommand();
            command.CommandText = $"SELECT {RejectedColumns} FROM RejectedPlateDetections WHERE EventId=$id";
            Add(command, "$id", eventId);
            using var reader = command.ExecuteReader();
            return reader.Read() ? ReadRejectedRow(reader) : null;
        }
    }

    private static DetectionEventEnvelope ReadRejectedRow(SqliteDataReader reader)
    {
        var value = JsonSerializer.Deserialize<DetectionEventEnvelope>(reader.GetString(1), ServiceJson.Options)!;
        value.Sequence = reader.GetInt64(0);
        ApplySighting(value, new DateTime(reader.GetInt64(2), DateTimeKind.Utc).ToString("O"), reader.GetInt64(3),
            reader.GetInt64(4), value.Source["processingSessionId"]?.ToString() ?? "");
        return value;
    }

    internal bool ExistsRejectedPlate(string eventId)
    {
        lock (_gate)
        {
            using var command = _connection.CreateCommand();
            command.CommandText = "SELECT 1 FROM RejectedPlateDetections WHERE EventId=$id";
            Add(command, "$id", eventId);
            return command.ExecuteScalar() is not null;
        }
    }

    internal long CurrentRejectedPlateSequence()
    {
        lock (_gate)
        {
            using var command = _connection.CreateCommand();
            command.CommandText = "SELECT COALESCE(MAX(Sequence),0) FROM RejectedPlateDetections";
            return Convert.ToInt64(command.ExecuteScalar());
        }
    }

    private static string RejectedDeletionFilter(SqliteCommand command, EventDeletionRequest request, long maximumSequence)
    {
        Add(command, "$maximum", maximumSequence);
        if (request.FromUtc is not { } from || request.ToUtc is not { } to)
            return "Sequence <= $maximum";
        Add(command, "$from", from.ToUniversalTime().Ticks);
        Add(command, "$to", to.ToUniversalTime().Ticks);
        return "Sequence <= $maximum AND OccurredTicks BETWEEN $from AND $to";
    }

    internal long CountRejectedPlatesForDeletion(EventDeletionRequest request, long maximumSequence)
    {
        lock (_gate)
        {
            using var command = _connection.CreateCommand();
            command.CommandText = "SELECT COUNT(*) FROM RejectedPlateDetections WHERE " +
                RejectedDeletionFilter(command, request, maximumSequence);
            return Convert.ToInt64(command.ExecuteScalar());
        }
    }

    internal IReadOnlyList<DeletedEvent> ReadRejectedDeletionBatch(EventDeletionRequest request, long maximumSequence)
    {
        lock (_gate)
        {
            using var command = _connection.CreateCommand();
            string filter = RejectedDeletionFilter(command, request, maximumSequence);
            string order = request.FromUtc.HasValue ? "OccurredTicks,Sequence" : "Sequence";
            command.CommandText = $"""
                SELECT EventId, OccurredTicks, json_extract(PayloadJson, '$.artifacts[0].relativePath')
                FROM RejectedPlateDetections WHERE {filter} ORDER BY {order} LIMIT 50;
                """;
            using var reader = command.ExecuteReader();
            var records = new List<DeletedEvent>();
            while (reader.Read())
                records.Add(new DeletedEvent(reader.GetString(0),
                                new DateTime(reader.GetInt64(1), DateTimeKind.Utc), reader.IsDBNull(2) ? null : reader.GetString(2)));
            return records;
        }
    }

    internal int DeleteRejectedPlateRows(IEnumerable<DeletedEvent> records)
    {
        lock (_gate)
        {
            using var transaction = _connection.BeginTransaction();
            using var command = _connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = "DELETE FROM RejectedPlateDetections WHERE EventId=$id";
            var id = command.Parameters.Add("$id", SqliteType.Text);
            int deleted = 0;
            foreach (var record in records)
            {
                id.Value = record.EventId;
                deleted += command.ExecuteNonQuery();
            }
            transaction.Commit();
            return deleted;
        }
    }
}
