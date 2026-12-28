using HshDetectionEngin.Face;
using HshDetectionEngin.Identity;
using HshDetectionEngin.Palm;

namespace HshDetectionService;

public static partial class ServiceApi
{
    private static void MapFacePeople(WebApplication app)
    {
        app.MapGet("/api/v1/face/people", (DetectionRuntimeHost host) => Results.Ok(host.FaceDatabase.Identities));
        app.MapPost("/api/v1/face/people", (CreatePersonRequest request, DetectionRuntimeHost host) =>
        {
            if (string.IsNullOrWhiteSpace(request.Name))
                return Results.BadRequest(new { error = "Name is required." });
            try
            {
                FaceIdentity person = host.FaceDatabase.CreatePerson(request.Name);
                return Results.Created($"/api/v1/face/people/{person.Id}", person);
            }
            catch (InvalidOperationException ex)
            {
                return Results.Conflict(new { error = ex.Message });
            }
        });
        app.MapGet("/api/v1/face/people/{personId}", (string personId, DetectionRuntimeHost host) =>
        {
            FaceIdentity? person = host.FaceDatabase.Identities.FirstOrDefault(item => item.Id == personId);
            return person is null ? Results.NotFound() : Results.Ok(person);
        });

        app.MapPatch("/api/v1/face/people/{personId}", (string personId, RenamePersonRequest request, DetectionRuntimeHost host) =>
        {
            if (string.IsNullOrWhiteSpace(request.Name))
                return Results.BadRequest(new { error = "Name is required." });
            FaceIdentity? person = host.FaceDatabase.Identities.FirstOrDefault(item => item.Id == personId);
            if (person is null) return Results.NotFound();
            string normalizedName = request.Name.Trim();
            if (host.FaceDatabase.Identities.Any(item => item.Id != personId &&
                item.Name.Equals(normalizedName, StringComparison.OrdinalIgnoreCase)))
                return Results.Conflict(new { error = $"A person named '{normalizedName}' already exists." });
            return host.FaceDatabase.Rename(personId, normalizedName)
                ? Results.NoContent()
                : Results.Conflict(new { error = "The person name could not be changed." });
        });
        app.MapPost("/api/v1/face/people/bulk-delete", (BulkDeletePeopleRequest request, DetectionRuntimeHost host) =>
        {
            if (request.PersonIds is null || request.PersonIds.Count == 0)
                return Results.BadRequest(new { error = "At least one person is required." });
            // Keep this endpoint compatible with service deployments that still
            // have the previous Identity assembly beside the executable.  The
            // single-person operation is part of the older public contract and
            // performs the same FK-cascade cleanup for face, palm and plates.
            int deletedCount = request.PersonIds
                .Where(id => !string.IsNullOrWhiteSpace(id))
                .Select(id => id.Trim())
                .Distinct(StringComparer.Ordinal)
                .Count(host.IdentityDatabase.RemovePerson);
            return Results.Ok(new { deletedCount });
        });
        app.MapDelete("/api/v1/face/people/{personId}", (string personId, DetectionRuntimeHost host) =>
            host.FaceDatabase.Remove(personId) ? Results.NoContent() : Results.NotFound());
    }

    private static void MapFaceSamples(WebApplication app)
    {
        app.MapGet("/api/v1/face/people/{personId}/samples", (string personId, DetectionRuntimeHost host) =>
            Results.Ok(host.FaceDatabase.GetSamples().Where(sample => sample.PersonId == personId)));
        app.MapGet("/api/v1/face/samples/{sampleId}", (string sampleId, DetectionRuntimeHost host) =>
        {
            FaceSample? sample = host.FaceDatabase.GetSamples().FirstOrDefault(item => item.Id == sampleId);
            return sample is null ? Results.NotFound() : Results.Ok(sample);
        });
        app.MapGet("/api/v1/face/samples/{sampleId}/image", (string sampleId, DetectionRuntimeHost host) =>
        {
            FaceSample? sample = host.FaceDatabase.GetSamples().FirstOrDefault(item => item.Id == sampleId);
            if (sample is null) return Results.NotFound();
            byte[] image = host.FaceDatabase.GetFaceImage(sampleId);
            return image.Length == 0 ? Results.NotFound() : Results.File(image, "image/jpeg");
        });
        app.MapDelete("/api/v1/face/samples/{sampleId}", (string sampleId, DetectionRuntimeHost host) =>
            host.FaceDatabase.RemoveSample(sampleId) ? Results.NoContent() : Results.NotFound());
        app.MapPost("/api/v1/face/samples/{sampleId}/move", (string sampleId, MoveSampleRequest request, DetectionRuntimeHost host) =>
        {
            try
            {
                return host.FaceDatabase.MoveSample(sampleId, request.TargetPersonId) ? Results.Ok() : Results.NotFound();
            }
            catch (InvalidOperationException ex) { return Results.Conflict(new { error = ex.Message }); }
        });
        app.MapPost("/api/v1/face/people/{targetPersonId}/merge/{sourcePersonId}", (string targetPersonId, string sourcePersonId, DetectionRuntimeHost host) =>
        {
            try
            {
                return host.FaceDatabase.MergePeople(targetPersonId, sourcePersonId) ? Results.Ok() : Results.NotFound();
            }
            catch (InvalidOperationException ex) { return Results.Conflict(new { error = ex.Message }); }
        });
    }

    private static void MapFaceDatabase(WebApplication app)
    {
        app.MapGet("/api/v1/face/similar", (float? minimumSimilarity, bool? onlyDifferentPeople, DetectionRuntimeHost host) =>
            Results.Ok(host.FaceDatabase.FindSimilar(minimumSimilarity ?? 0.40f, onlyDifferentPeople ?? false)));
        app.MapGet("/api/v1/face/database/health", (DetectionRuntimeHost host) => Results.Ok(new
        {
            databasePath = host.FaceDatabase.DatabasePath,
            people = host.FaceDatabase.Identities.Count,
            samples = host.FaceDatabase.GetSamples().Count,
            sizeBytes = File.Exists(host.FaceDatabase.DatabasePath) ? new FileInfo(host.FaceDatabase.DatabasePath).Length : 0
        }));
        app.MapPost("/api/v1/face/database/backup", (DetectionRuntimeHost host) =>
        {
            string path = Path.Combine(host.Paths.BackupDirectory, $"identity-database-{DateTime.UtcNow:yyyyMMdd-HHmmss}.db");
            host.FaceDatabase.Save(path);
            return Results.Ok(new { path, sizeBytes = new FileInfo(path).Length });
        });
    }

    private static void MapPalmRecognition(WebApplication app)
    {
        app.MapGet("/api/v1/palm/people", (DetectionRuntimeHost host) => Results.Ok(host.PalmDatabase.Identities));
        app.MapGet("/api/v1/palm/people/summary", (DetectionRuntimeHost host) =>
            Results.Ok(host.IdentityDatabase.GetPalmSamples()
                .GroupBy(sample => sample.PersonId, StringComparer.Ordinal)
                .Select(group => new PalmPersonSummary(group.Key, group.Count()))));
        app.MapGet("/api/v1/palm/people/{personId}/samples", (string personId, DetectionRuntimeHost host) =>
            Results.Ok(host.PalmDatabase.GetSamples().Where(sample => sample.PersonId == personId)));
        app.MapGet("/api/v1/palm/samples/{sampleId}/image", (string sampleId, DetectionRuntimeHost host) =>
        {
            byte[] image = host.PalmDatabase.GetPalmImage(sampleId);
            return image.Length == 0 ? Results.NotFound() : Results.File(image, "image/jpeg");
        });
        app.MapDelete("/api/v1/palm/samples/{sampleId}", (string sampleId, DetectionRuntimeHost host) =>
            host.PalmDatabase.RemoveSample(sampleId) ? Results.NoContent() : Results.NotFound());
        app.MapPost("/api/v1/palm/samples/{sampleId}/move", (string sampleId, MoveSampleRequest request, DetectionRuntimeHost host) =>
            host.PalmDatabase.MoveSample(sampleId, request.TargetPersonId) ? Results.Ok() : Results.NotFound());
        app.MapGet("/api/v1/palm/database/health", (DetectionRuntimeHost host) => Results.Ok(new
        {
            databasePath = host.PalmDatabase.DatabasePath,
            people = host.PalmDatabase.Identities.Count,
            samples = host.PalmDatabase.GetSamples().Count,
            sizeBytes = File.Exists(host.PalmDatabase.DatabasePath) ? new FileInfo(host.PalmDatabase.DatabasePath).Length : 0
        }));
        app.MapGet("/api/v1/palm/similar", (float? minimumSimilarity, bool? onlyDifferentPeople, DetectionRuntimeHost host) =>
            Results.Ok(host.PalmDatabase.FindSimilar(minimumSimilarity ?? 0.40f, onlyDifferentPeople ?? false)));
        app.MapPost("/api/v1/palm/samples", async (HttpRequest request, DetectionRuntimeHost host, CancellationToken cancellationToken) =>
        {
            IFormCollection form = await request.ReadFormAsync(cancellationToken);
            IFormFile? file = form.Files.FirstOrDefault();
            if (file is null || file.Length == 0)
                return Results.BadRequest(new { error = "An image file is required." });
            string? personId = form["personId"].FirstOrDefault();
            string? personName = form["personName"].FirstOrDefault();
            await using var stream = new MemoryStream();
            await file.CopyToAsync(stream, cancellationToken);
            PalmSample sample = await host.EnrollPalmSampleAsync(personId, personName, stream.ToArray(), file.FileName, cancellationToken);
            return Results.Ok(sample);
        });
    }

    private static void MapPersonPlates(WebApplication app)
    {
        app.MapGet("/api/v1/identity/people/{personId}/plates", (string personId, DetectionRuntimeHost host) =>
            Results.Ok(host.IdentityDatabase.GetPlates(personId)));
        app.MapPost("/api/v1/identity/people/{personId}/plates", (string personId, AddPlateRequest request, DetectionRuntimeHost host) =>
        {
            if (string.IsNullOrWhiteSpace(request.PlateText))
                return Results.BadRequest(new { error = "Plate text is required." });
            try
            {
                PersonPlateRecord plate = host.IdentityDatabase.AddPlate(personId, request.PlateText, request.IsPrimary, request.Notes);
                return Results.Created($"/api/v1/identity/plates/{plate.Id}", plate);
            }
            catch (ArgumentException ex) { return Results.BadRequest(new { error = ex.Message }); }
            catch (InvalidOperationException ex) { return Results.Conflict(new { error = ex.Message }); }
            catch (Microsoft.Data.Sqlite.SqliteException ex)
            {
                return Results.Conflict(new { error = ex.Message });
            }
        });
        app.MapDelete("/api/v1/identity/plates/{plateId}", (string plateId, DetectionRuntimeHost host) =>
            host.IdentityDatabase.RemovePlate(plateId) ? Results.NoContent() : Results.NotFound());
    }

    private static void MapFaceEnrollment(WebApplication app)
    {
        app.MapPost("/api/v1/face/people/{personId}/samples", async (HttpRequest request, string personId, DetectionRuntimeHost host, CancellationToken cancellationToken) =>
        {
            IFormCollection form = await request.ReadFormAsync(cancellationToken);
            IFormFile? file = form.Files.FirstOrDefault();
            if (file is null || file.Length == 0)
                return Results.BadRequest(new { error = "An image file is required." });
            await using var stream = new MemoryStream();
            await file.CopyToAsync(stream, cancellationToken);
            FaceSample sample = await host.EnrollFaceSampleAsync(personId, null, stream.ToArray(), file.FileName, cancellationToken);
            return Results.Ok(sample);
        });
    }
}
