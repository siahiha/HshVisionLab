using System.Text.Json.Serialization;
using HshDetectionEngin;
using Microsoft.AspNetCore.Mvc;

namespace HshDetectionService;

public enum SpotStateFilter
{
    All = 0,
    Occupied = 1,
    Empty = 2
}

public enum SpotState
{
    Occupied = 1,
    Empty = 2,
    Unknown = 3
}

public sealed record ParkingSpotStatusRequest
{
    public string[]? CameraIds { get; init; }
    public SpotStateFilter State { get; init; } = SpotStateFilter.All;
}

public sealed record ParkingSpotStatusItem(string CameraId, string CameraName, string SpotId, string SpotName,
    SpotState State, string Status, DateTime? CapturedAtUtc, DateTime? LastSuccessUtc)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public DateTime? SavedAtUtc { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool AmbiguityExpired { get; init; }
}

public sealed record ParkingSpotStatusResponse(IReadOnlyList<ParkingSpotStatusItem> Items);

// Read-only access keeps queries independent of capture and monitoring commands.
public interface IParkingSampleReader
{
    ParkingSample GetSample(ParkingCamera camera);
}

public static class ParkingSpotStatusApi
{
    public static IResult Read(ParkingSpotStatusRequest request, ParkingStore store,
        [FromServices] IParkingSampleReader samples)
    {
        if (!Enum.IsDefined(request.State))
            return Results.BadRequest(new { code = "invalid_spot_state" });
        if (request.CameraIds?.Any(string.IsNullOrWhiteSpace) == true)
            return Results.BadRequest(new { code = "invalid_camera_ids" });

        // Use one immutable configuration snapshot for validation, selection and names.
        var cameras = store.Cameras;
        HashSet<string>? selected = request.CameraIds is { Length: > 0 } ids
            ? new(ids.Select(id => id.Trim()), StringComparer.OrdinalIgnoreCase) : null;
        if (selected is not null)
        {
            var known = cameras.Select(camera => camera.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var missing = selected.Where(id => !known.Contains(id)).ToArray();
            if (missing.Length > 0)
                return Results.BadRequest(new { code = "camera_not_found", cameraIds = missing });
        }

        var items = new List<ParkingSpotStatusItem>();
        foreach (var camera in cameras)
        {
            if (selected is not null && !selected.Contains(camera.Id) || camera.Spots.Length == 0) continue;
            // Read once per camera; never request images or initiate a fresh check.
            var sample = samples.GetSample(camera);
            var states = sample.Spots.ToDictionary(spot => spot.Id, StringComparer.Ordinal);
            foreach (var spot in camera.Spots)
            {
                states.TryGetValue(spot.Id, out var observed);
                SpotState state = observed?.State switch
                {
                    "occupied" => SpotState.Occupied,
                    "empty" => SpotState.Empty,
                    _ => SpotState.Unknown
                };
                if (request.State != SpotStateFilter.All && (int)request.State != (int)state) continue;
                items.Add(new(camera.Id, camera.Name, spot.Id, spot.Name, state, sample.Status,
                    sample.CapturedAtUtc, sample.LastSuccessUtc)
                {
                    SavedAtUtc = observed?.SavedAtUtc,
                    AmbiguityExpired = observed?.AmbiguityExpired ?? false
                });
            }
        }
        return Results.Ok(new ParkingSpotStatusResponse(items));
    }
}
