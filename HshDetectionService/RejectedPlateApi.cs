namespace HshDetectionService;

public static class RejectedPlateApi
{
    public static void Map(WebApplication app)
    {
        var records = app.MapGroup("/api/v1/rejected-plates");
        records.MapGet("", (int? limit, long? beforeSequence, EventStore store) =>
            Results.Ok(store.ReadRejectedPlates(limit ?? 50, beforeSequence)));
        records.MapGet("/{eventId}", (string eventId, EventStore store) =>
            store.GetRejectedPlate(eventId) is { } item ? Results.Ok(item) : Results.NotFound());
        records.MapPost("/deletions", (RejectedPlateDeletionRequest request, EventDeletionService deletions) =>
        {
            try
            {
                var status = deletions.StartRejected(request);
                return Results.Accepted($"/api/v1/event-deletions/{status.Id}", status);
            }
            catch (ArgumentException error) { return Results.BadRequest(new { error = error.Message }); }
            catch (InvalidOperationException error) { return Results.Conflict(new { error = error.Message }); }
        });
        records.MapGet("/{eventId}/artifacts/{artifactId}", (string eventId, string artifactId, EventStore store, ArtifactStore artifacts) =>
        {
            var item = store.GetRejectedPlate(eventId);
            var artifact = item?.Artifacts.FirstOrDefault(image => image.ArtifactId == artifactId);
            if (artifact is null) return Results.NotFound();
            string path = artifacts.Resolve(artifact, rejectedPlate: true);
            return File.Exists(path) ? Results.File(path, artifact.ContentType) : Results.NotFound();
        });
        records.MapDelete("/{eventId}", (string eventId, EventStore store, ArtifactStore artifacts) =>
        {
            lock (artifacts.RejectedPlateImageGate)
            {
                var record = store.GetRejectedPlate(eventId);
                if (record is null) return Results.NotFound();
                var deleted = new DeletedEvent(record.EventId, record.OccurredAtUtc, record.Artifacts.FirstOrDefault()?.RelativePath);
                try { artifacts.DeleteArtifacts(deleted, rejectedPlate: true); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    return Results.Problem("Could not remove images for this rejected plate record.");
                }
                store.DeleteRejectedPlateRows([deleted]);
                return Results.NoContent();
            }
        });
    }
}
