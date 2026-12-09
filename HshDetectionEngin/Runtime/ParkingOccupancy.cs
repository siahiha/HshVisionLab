namespace HshDetectionEngin;

/// <summary>Counts consecutive valid observations separately for each spot.</summary>
public sealed class ParkingOccupancy
{
    private sealed record Observation(bool? Candidate, int Count, string Confirmed, DateTime FirstObserved,
        DateTime? AmbiguousSince = null, bool AmbiguityExpired = false, ParkingBox? LastBox = null,
        DateTime? LastAssignedAt = null);
    private readonly Dictionary<string, Observation> _previous = new(StringComparer.Ordinal);
    private readonly int _occupiedConfirmations, _emptyConfirmations;
    private readonly TimeSpan _ambiguityTimeout;
    private const double MinimumScore = .60, MinimumMargin = .15, ContinuityBonus = .08;
    private const double InteriorInsetFraction = .15;

    public ParkingOccupancy() : this(ParkingCamera.DefaultOccupiedConfirmations, ParkingCamera.DefaultEmptyConfirmations) { }

    public ParkingOccupancy(int occupiedConfirmations, int emptyConfirmations,
        int ambiguityTimeoutSeconds = ParkingCamera.DefaultAmbiguityTimeoutSeconds)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(occupiedConfirmations, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(emptyConfirmations, 1);
        ArgumentOutOfRangeException.ThrowIfNegative(ambiguityTimeoutSeconds);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(ambiguityTimeoutSeconds, 3600);
        _occupiedConfirmations = occupiedConfirmations;
        _emptyConfirmations = emptyConfirmations;
        _ambiguityTimeout = TimeSpan.FromSeconds(ambiguityTimeoutSeconds);
    }

    public void Reset() => _previous.Clear();

    public IReadOnlyList<ParkingSpotState> Observe(IReadOnlyList<ParkingSpot> spots, IReadOnlyList<ParkingBox> boxes) =>
        Observe(spots, boxes, DateTime.UtcNow, null);

    internal IReadOnlyList<ParkingSpotState> Observe(IReadOnlyList<ParkingSpot> spots, IReadOnlyList<ParkingBox> boxes,
        DateTime capturedAtUtc, Action<ParkingSpot, string, DateTime, ParkingBox?>? onConfirmation)
    {
        var covering = Assign(spots, boxes, capturedAtUtc, out bool[] ambiguous);
        var result = new ParkingSpotState[spots.Count];
        for (int i = 0; i < spots.Count; i++)
        {
            ParkingSpot spot = spots[i];
            _previous.TryGetValue(spot.Id, out Observation? previous);
            if (ambiguous[i] && covering[i] is null)
            {
                DateTime since = previous?.AmbiguousSince ?? capturedAtUtc;
                bool expired = previous?.AmbiguityExpired == true || capturedAtUtc - since >= _ambiguityTimeout;
                // Ambiguity interrupts both streaks, but never changes the historical confirmation.
                _previous[spot.Id] = new(null, 0, previous?.Confirmed ?? "unknown", capturedAtUtc,
                    since, expired, previous?.LastBox, previous?.LastAssignedAt);
                result[i] = new(spot.Id, expired ? "unknown" : previous?.Confirmed ?? "unknown") { AmbiguityExpired = expired };
                continue;
            }
            bool occupied = covering[i] is not null;
            int required = occupied ? _occupiedConfirmations : _emptyConfirmations;
            int preceding = previous?.Candidate == occupied ? previous.Count : 0;
            int count = preceding < required ? preceding + 1 : required;
            string confirmed = count == required
                ? (occupied ? "occupied" : "empty")
                : previous?.Confirmed ?? "unknown";
            DateTime firstObserved = preceding > 0 ? previous!.FirstObserved : capturedAtUtc;
            bool awaitingRecovery = count < required && previous?.AmbiguityExpired == true;
            _previous[spot.Id] = new(occupied, count, confirmed, firstObserved,
                AmbiguityExpired: awaitingRecovery, LastBox: covering[i], LastAssignedAt: occupied ? capturedAtUtc : null);
            result[i] = new(spot.Id, awaitingRecovery ? "unknown" : confirmed) { AmbiguityExpired = awaitingRecovery };
            if (count == required && confirmed != previous?.Confirmed)
                onConfirmation?.Invoke(spot, confirmed, firstObserved, covering[i]);
        }
        return result;
    }

    // Polling can expire an ambiguity even when the next scheduled inference is not due yet.
    internal IReadOnlyList<ParkingSpotState> ExpireAmbiguities(IReadOnlyList<ParkingSpotState> spots, DateTime nowUtc)
    {
        ParkingSpotState[]? result = null;
        for (int i = 0; i < spots.Count; i++)
        {
            var spot = spots[i];
            if (!_previous.TryGetValue(spot.Id, out var observation) || observation.AmbiguityExpired ||
                observation.AmbiguousSince is not DateTime since || nowUtc - since < _ambiguityTimeout) continue;
            _previous[spot.Id] = observation with { AmbiguityExpired = true };
            (result ??= spots.ToArray())[i] = new(spot.Id, "unknown") { AmbiguityExpired = true };
        }
        return result ?? spots;
    }

    private ParkingBox?[] Assign(IReadOnlyList<ParkingSpot> spots, IReadOnlyList<ParkingBox> boxes,
        DateTime capturedAtUtc, out bool[] ambiguous)
    {
        var assigned = new ParkingBox?[spots.Count];
        ambiguous = new bool[spots.Count];
        var multiple = new List<ParkingBox>();
        foreach (var box in boxes)
        {
            if (!double.IsFinite(box.X + box.Y + box.Width + box.Height) || box.Width <= 0 || box.Height <= 0 ||
                !float.IsFinite(box.Confidence)) continue;
            int count = 0, only = -1;
            for (int i = 0; i < spots.Count; i++)
            {
                if (!box.Contains(spots[i])) continue;
                only = i;
                count++;
            }
            if (count == 1 && BetterEvidence(box, assigned[only])) assigned[only] = box;
            else if (count > 1) multiple.Add(box);
        }
        // Resolve simple boxes first, independently of detector or configured spot ordering.
        var direct = assigned.Select(box => box is not null).ToArray();
        var assignedScores = new double[spots.Count];
        foreach (var box in multiple)
        {
            int best = -1;
            double bestScore = double.NegativeInfinity, runnerUp = double.NegativeInfinity, bestGeometry = 0;
            for (int i = 0; i < spots.Count; i++)
            {
                // Only multi-point boxes use this inset. Nearness to the centre on one axis
                // must not compensate for lying on another edge and defeat the true owner.
                if (!InsideInterior(box, spots[i])) continue;
                double geometry = GeometryScore(box, spots[i]);
                double score = geometry;
                if (_previous.TryGetValue(spots[i].Id, out var previous) && !previous.AmbiguityExpired &&
                    previous.LastBox is { } prior && previous.LastAssignedAt is DateTime last &&
                    capturedAtUtc - last >= TimeSpan.Zero && capturedAtUtc - last < _ambiguityTimeout && IoU(box, prior) >= .5)
                    score += ContinuityBonus;
                if (score > bestScore)
                {
                    runnerUp = bestScore;
                    bestScore = score;
                    bestGeometry = geometry;
                    best = i;
                }
                else runnerUp = Math.Max(runnerUp, score);
            }
            bool resolved = best >= 0 && bestGeometry >= MinimumScore && bestScore - runnerUp >= MinimumMargin;
            for (int i = 0; i < spots.Count; i++)
            {
                if (!box.Contains(spots[i])) continue;
                // Border points are excluded only with a clear interior owner. Otherwise all
                // covered points stay uncertain. Another box's ambiguity cannot be erased.
                if (!resolved || i != best && InsideInterior(box, spots[i]) && GeometryScore(box, spots[i]) >= MinimumScore)
                    ambiguous[i] = true;
            }
            if (!resolved || direct[best]) continue;
            // Keep already assigned interior points in scoring. A duplicate of an assigned vehicle
            // must never be forced onto its second-best, neighbouring spot.
            if (bestScore > assignedScores[best] || bestScore == assignedScores[best] && BetterEvidence(box, assigned[best]))
            {
                assigned[best] = box;
                assignedScores[best] = bestScore;
            }
        }
        return assigned;
    }

    private static bool InsideInterior(ParkingBox box, ParkingSpot spot)
    {
        double insetX = box.Width * InteriorInsetFraction, insetY = box.Height * InteriorInsetFraction;
        return spot.X >= box.X + insetX && spot.X <= box.X + box.Width - insetX &&
            spot.Y >= box.Y + insetY && spot.Y <= box.Y + box.Height - insetY;
    }

    private static double GeometryScore(ParkingBox box, ParkingSpot spot)
    {
        double dx = (spot.X - box.X - box.Width / 2) / (box.Width / 2);
        double dy = (spot.Y - box.Y - box.Height / 2) / (box.Height / 2);
        return 1 - (dx * dx + dy * dy) / 2;
    }

    private static bool BetterEvidence(ParkingBox box, ParkingBox? current)
    {
        if (current is null) return true;
        if (box.Confidence != current.Confidence) return box.Confidence > current.Confidence;
        double area = box.Width * box.Height, currentArea = current.Width * current.Height;
        if (area != currentArea) return area < currentArea;
        if (box.X != current.X) return box.X < current.X;
        if (box.Y != current.Y) return box.Y < current.Y;
        if (box.Width != current.Width) return box.Width < current.Width;
        if (box.Height != current.Height) return box.Height < current.Height;
        return box.ClassId < current.ClassId;
    }

    private static double IoU(ParkingBox a, ParkingBox b)
    {
        double intersection = Math.Max(0, Math.Min(a.X + a.Width, b.X + b.Width) - Math.Max(a.X, b.X)) *
            Math.Max(0, Math.Min(a.Y + a.Height, b.Y + b.Height) - Math.Max(a.Y, b.Y));
        return intersection / (a.Width * a.Height + b.Width * b.Height - intersection);
    }
}
