namespace HshDetectionEngin;

/// <summary>Counts consecutive valid observations separately for each spot.</summary>
public sealed class ParkingOccupancy
{
    private sealed record Observation(
        bool? Candidate,
        int Count,
        string Confirmed,
        DateTime FirstObserved,
        DateTime? AmbiguousSince = null,
        bool AmbiguityExpired = false,
        ParkingBox? LastBox = null,
        DateTime? LastAssignedAt = null);

    private readonly Dictionary<string, Observation> _previous = new(StringComparer.Ordinal);
    private readonly int _occupiedConfirmations, _emptyConfirmations;
    private readonly TimeSpan _ambiguityTimeout;
    private const double MinimumScore = .60, MinimumMargin = .15, ContinuityBonus = .08;
    private const double InteriorInsetFraction = .15;

    private readonly record struct Evidence(
        int Index,
        bool MainCovered,
        bool MainReliable,
        double MainScore,
        bool HasSupport,
        int SupportCovered,
        int SupportTotal,
        double SupportGeometry)
    {
        public bool Majority => HasSupport && SupportCovered >= Math.Max(2, SupportTotal / 2 + 1);
        public double Coverage => HasSupport ? (double)SupportCovered / SupportTotal : 0;
    }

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
                observation.AmbiguousSince is not DateTime since || nowUtc - since < _ambiguityTimeout)
                continue;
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
        var strengths = new int[spots.Count];
        // A decision is made against ALL places for each box, including places
        // already assigned by another box. Never force a duplicate to a runner-up.
        var matcher = new BoxMatcher(spots, (spot, box) => Continuity(spot, box, capturedAtUtc));
        foreach (var box in boxes)
        {
            var (owner, strength) = matcher.Match(box);
            if (owner >= 0)
            {
                if (strength > strengths[owner] || strength == strengths[owner] && BetterEvidence(box, assigned[owner]))
                {
                    assigned[owner] = box;
                    strengths[owner] = strength;
                }
                // This box has one clear owner. Its losing claims alone cannot
                // make neighbours unknown; a different unresolved box still can.
                continue;
            }
            matcher.MarkAmbiguities(ambiguous);
        }
        return assigned;
    }

    // Reused by discovery so repairing a layout cannot silently apply a different
    // ownership rule from monitoring. Scratch storage is O(spots), not O(boxes*spots).
    internal sealed class BoxMatcher(IReadOnlyList<ParkingSpot> spots,
        Func<ParkingSpot, ParkingBox, double>? continuity = null)
    {
        private readonly List<Evidence> _evidence = new(spots.Count);
        public bool HasSupportClaims => _evidence.Any(e => e.Majority);
        public int RepairablePrimary
        {
            get
            {
                Evidence? single = null;
                foreach (var item in _evidence)
                    if (item.MainCovered)
                    {
                        if (single is not null) return -1;
                        single = item;
                    }
                // Discovery may repair one consistently covered legacy border
                // point, but must never override a competing auxiliary claim.
                return !HasSupportClaims && single is { HasSupport: false } candidate ? candidate.Index : -1;
            }
        }

        public (int Owner, int Strength) Match(ParkingBox box)
        {
            _evidence.Clear();
            if (!double.IsFinite(box.X + box.Y + box.Width + box.Height) || box.Width <= 0 || box.Height <= 0 ||
                !float.IsFinite(box.Confidence)) return (-1, 0);
            int primaryCount = 0;
            for (int i = 0; i < spots.Count; i++)
            {
                var spot = spots[i];
                bool mainCovered = box.Contains(spot);
                if (mainCovered) primaryCount++;
                double geometry = mainCovered ? GeometryScore(box, spot) : 0;
                bool reliable = mainCovered && InsideInterior(box, spot) && geometry >= MinimumScore;
                var points = spot.SupportPoints;
                bool hasSupport = points is { Length: >= 2 };
                int covered = 0;
                double supportGeometry = 0;
                if (hasSupport) foreach (var point in points!)
                    {
                        if (!InsideInterior(box, point.X, point.Y)) continue;
                        covered++;
                        supportGeometry += GeometryScore(box, point.X, point.Y);
                    }
                var item = new Evidence(i, mainCovered, reliable, geometry + (reliable ? continuity?.Invoke(spot, box) ?? 0 : 0),
                    hasSupport, covered, points?.Length ?? 0, covered > 0 ? supportGeometry / covered : 0);
                if (mainCovered || item.Majority) _evidence.Add(item);
            }

            // A clear interior primary owns its box even if supports are absent or
            // disagree. Mere contact with a box edge is not a clear primary.
            int owner = PrimaryOwner(_evidence, useSupportExclusions: false);
            int strength = primaryCount == 1 ? 3 : 2;
            if (owner < 0)
            {
                owner = SupportOwner(_evidence);
                strength = 1;
                // Negative auxiliary evidence may eliminate a rival primary.
                // A missing auxiliary layout is not negative evidence.
                if (owner < 0 && !HasSupportClaims)
                {
                    owner = PrimaryOwner(_evidence, useSupportExclusions: true);
                    strength = 2;
                }
            }
            return (owner, strength);
        }

        public void MarkAmbiguities(bool[] ambiguous)
        {
            foreach (var item in _evidence)
                if (item.Majority || item.MainCovered && !item.HasSupport)
                    ambiguous[item.Index] = true;
        }
    }

    private double Continuity(ParkingSpot spot, ParkingBox box, DateTime capturedAtUtc) =>
        _previous.TryGetValue(spot.Id, out var previous) && !previous.AmbiguityExpired &&
        previous.LastBox is { } prior && previous.LastAssignedAt is DateTime last &&
        capturedAtUtc - last >= TimeSpan.Zero && capturedAtUtc - last < _ambiguityTimeout && IoU(box, prior) >= .5
            ? ContinuityBonus : 0;

    private static int PrimaryOwner(List<Evidence> evidence, bool useSupportExclusions)
    {
        int best = -1;
        double score = double.NegativeInfinity, runnerUp = double.NegativeInfinity;
        foreach (var item in evidence)
        {
            if (!item.MainReliable || useSupportExclusions && item.HasSupport && !item.Majority)
                continue;
            if (item.MainScore > score)
            {
                runnerUp = score;
                score = item.MainScore;
                best = item.Index;
            }
            else runnerUp = Math.Max(runnerUp, item.MainScore);
        }
        return best >= 0 && score - runnerUp >= MinimumMargin ? best : -1;
    }

    private static int SupportOwner(List<Evidence> evidence)
    {
        Evidence? best = null;
        foreach (var item in evidence)
        {
            if (!item.Majority) continue;
            if (best is null || item.Coverage > best.Value.Coverage ||
                item.Coverage == best.Value.Coverage && item.SupportGeometry > best.Value.SupportGeometry)
                best = item;
        }
        if (best is not { } winner) return -1;
        foreach (var other in evidence)
        {
            if (!other.Majority || other.Index == winner.Index) continue;
            double coverageGap = winner.Coverage - other.Coverage;
            // Coverage and geometry are separate evidence: a small scaled geometry
            // term must not make all equal-coverage contests impossible to resolve.
            if (coverageGap < MinimumMargin && winner.SupportGeometry - other.SupportGeometry < MinimumMargin)
                return -1;
        }
        return winner.Index;
    }

    private static bool InsideInterior(ParkingBox box, ParkingSpot spot)
        => InsideInterior(box, spot.X, spot.Y);

    private static bool InsideInterior(ParkingBox box, double x, double y)
    {
        double insetX = box.Width * InteriorInsetFraction, insetY = box.Height * InteriorInsetFraction;
        return x >= box.X + insetX && x <= box.X + box.Width - insetX &&
            y >= box.Y + insetY && y <= box.Y + box.Height - insetY;
    }

    private static double GeometryScore(ParkingBox box, ParkingSpot spot)
        => GeometryScore(box, spot.X, spot.Y);

    private static double GeometryScore(ParkingBox box, double x, double y)
    {
        double dx = (x - box.X - box.Width / 2) / (box.Width / 2);
        double dy = (y - box.Y - box.Height / 2) / (box.Height / 2);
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
