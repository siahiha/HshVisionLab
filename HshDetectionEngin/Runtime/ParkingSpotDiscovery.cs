using System.Globalization;
using System.Numerics;

namespace HshDetectionEngin;

// Geometry only: no images, camera ownership, persistence or occupancy/history side effects.
// Work is bounded by 30 observations, 64 boxes per observation and 128 tracks.
public static class ParkingSpotDiscovery
{
    public const int MaximumBoxes = 64;

    private sealed class Track(int frames)
    {
        public ParkingBox?[] Boxes { get; } = new ParkingBox?[frames];
        public ParkingBox Median => Representative(Boxes.OfType<ParkingBox>().ToArray());
        public int Count => Boxes.Count(b => b is not null);
    }

    private readonly record struct Point(double X, double Y);

    private sealed record Candidate(Point Point, ulong Coverage, double Quality);

    private sealed record Proposal(Track Track, ParkingSpot Spot, int ExistingIndex);

    public static void ValidateSpots(IReadOnlyList<ParkingSpot> spots)
    {
        if (spots.Count > 512) throw new ParkingSettingsException("discovery_capacity");
        var ids = new HashSet<string>(StringComparer.Ordinal);
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var spot in spots)
        {
            if (spot is null || !ValidId(spot.Id) || !ids.Add(spot.Id) ||
                string.IsNullOrWhiteSpace(spot.Name) || !names.Add(spot.Name.Trim()) || !Valid(new(spot.X, spot.Y)))
                throw new ParkingSettingsException("invalid_spot");
            var support = spot.SupportPoints ?? [];
            if (support.Length > ParkingSpot.MaximumSupportPoints || support.Any(p => p is null || !ValidId(p.Id) || !Valid(new(p.X, p.Y))) ||
                support.Select(p => p.Id).Distinct(StringComparer.Ordinal).Count() != support.Length)
                throw new ParkingSettingsException("invalid_support_points");
        }
    }

    public static ParkingDiscoveryResult Analyze(
        IReadOnlyList<ParkingSpot> existing,
        IReadOnlyList<IReadOnlyList<ParkingBox>> observations,
        ParkingDiscoveryOptions options,
        CancellationToken token = default)
    {
        options.Validate();
        ValidateSpots(existing);
        if (observations.Count is < 3 or > 30)
            throw new ParkingSettingsException("parking_insufficient_samples");
        if (observations.Any(frame => frame.Count > MaximumBoxes))
            throw new ParkingSettingsException("discovery_capacity");

        var stable = FindStableTracks(observations, token);
        var proposals = new List<Proposal>();
        var used = new HashSet<int>();
        var names = existing.Select(s => s.Name.Trim()).ToHashSet(StringComparer.OrdinalIgnoreCase);
        long number = options.StartNumber;
        int review = 0;
        var reviewBoxes = new List<ParkingBox>();

        void MarkForReview(Track track)
        {
            review++;
            reviewBoxes.Add(track.Median);
        }

        var claims = BuildOwnershipClaims(stable, existing);
        for (int i = 0; i < stable.Length; i++)
        {
            token.ThrowIfCancellationRequested();
            Track track = stable[i];
            if (!TryResolveSpot(existing, track, claims, i, used, out int index))
            {
                MarkForReview(track);
                continue;
            }

            ParkingSpot? old = index >= 0 ? existing[index] : null;
            var optimized = Optimize(track, stable, old, token);
            if (optimized is null)
            {
                MarkForReview(track);
                continue;
            }
            if (old is null)
            {
                string name = ReserveProvisionalName(options, names, ref number);
                optimized = optimized with { Name = name };
            }
            proposals.Add(new(track, optimized, index));
        }

        // Replay the actual ownership rules with the complete proposed layout, including old
        // spots outside the detected area. Revert unsafe proposals; do not delete any old spot.
        bool removed;
        do
        {
            removed = false;
            var layout = Layout(existing, proposals);
            var replay = observations.Select(boxes => new ParkingOccupancy(1, 1).Observe(layout, boxes)).ToArray();
            for (int i = proposals.Count - 1; i >= 0; i--)
            {
                token.ThrowIfCancellationRequested();
                var proposal = proposals[i];
                int clear = CountClearObservations(proposal, layout, replay, observations);
                if (clear < Math.Ceiling(proposal.Track.Count * .9))
                {
                    proposals.RemoveAt(i);
                    MarkForReview(proposal.Track);
                    removed = true;
                }
            }
        } while (removed);

        AssignAcceptedNames(existing, proposals, options);
        int added = proposals.Count(p => p.ExistingIndex < 0);
        int updated = proposals.Count(p => p.ExistingIndex >= 0 && !Same(existing[p.ExistingIndex], p.Spot));
        return new(Layout(existing, proposals), added, updated, review, observations.Count, null) { ReviewBoxes = reviewBoxes.ToArray() };
    }

    private static Track[] FindStableTracks(IReadOnlyList<IReadOnlyList<ParkingBox>> observations, CancellationToken token)
    {
        var tracks = BuildTracks(observations, token);
        int required = Math.Max(3, (int)Math.Ceiling(observations.Count * .7));
        return tracks.Where(t => t.Count >= required && Stationary(t)).OrderBy(t => t.Median.Y)
            .ThenBy(t => t.Median.X).ToArray();
    }

    private static (int Index, double Score)[][] BuildOwnershipClaims(Track[] stable, IReadOnlyList<ParkingSpot> existing)
    {
        // Establish ownership before optimizing any coordinates. Mutual, unambiguous matches
        // prevent one old point from being used by two overlapping detections.
        var matcher = new ParkingOccupancy.BoxMatcher(existing);
        return stable.Select(t => Ownership(t, existing, matcher)
            .OrderByDescending(c => c.Score).ThenBy(c => c.Index).ToArray()).ToArray();
    }

    private static bool TryResolveSpot(
        IReadOnlyList<ParkingSpot> existing,
        Track track,
        (int Index, double Score)[][] claims,
        int trackIndex,
        HashSet<int> used,
        out int index)
    {
        var owners = claims[trackIndex];
        index = -1;
        if (owners.Length == 0)
        {
            // Weak evidence of an existing place is a reason to review, never to duplicate it.
            return !OverlapsExistingSpot(track, existing);
        }

        var best = owners[0];
        bool tied = owners.Length > 1 && best.Score - owners[1].Score < .2;
        bool contested = claims.Where((_, j) => j != trackIndex)
            .Any(other => other.Any(c => c.Index == best.Index && c.Score >= best.Score - .2));
        if (tied || contested || used.Contains(best.Index))
            return false;

        index = best.Index;
        used.Add(index);
        return true;
    }

    private static string ReserveProvisionalName(ParkingDiscoveryOptions options, HashSet<string> names, ref long number)
    {
        string name;
        do
        {
            name = options.Label.Trim() + (number++).ToString(CultureInfo.InvariantCulture);
        } while (names.Contains(name));
        names.Add(name);
        return name;
    }

    private static bool OverlapsExistingSpot(Track track, IReadOnlyList<ParkingSpot> existing) =>
        existing.Any(s => track.Boxes.OfType<ParkingBox>().Any(b => Contains(b, new(s.X, s.Y)) ||
            (s.SupportPoints?.Count(p => Interior(b, new(p.X, p.Y))) ?? 0) >= 2));

    private static int CountClearObservations(
        Proposal proposal,
        ParkingSpot[] layout,
        IReadOnlyList<ParkingSpotState>[] replay,
        IReadOnlyList<IReadOnlyList<ParkingBox>> observations)
    {
        int clear = 0;
        for (int frame = 0; frame < observations.Count; frame++)
        {
            if (proposal.Track.Boxes[frame] is not { } box) continue;
            var states = new ParkingOccupancy(1, 1).Observe(layout, [box]);
            if (states.Count(s => s.State == "occupied") == 1 &&
                states.Any(s => s.Id == proposal.Spot.Id && s.State == "occupied") &&
                replay[frame].Any(s => s.Id == proposal.Spot.Id && s.State == "occupied"))
                clear++;
        }
        return clear;
    }

    private static void AssignAcceptedNames(
        IReadOnlyList<ParkingSpot> existing,
        List<Proposal> proposals,
        ParkingDiscoveryOptions options)
    {
        // Allocate names only to accepted new places (no gaps caused by rejected proposals).
        var names = existing.Select(s => s.Name.Trim()).ToHashSet(StringComparer.OrdinalIgnoreCase);
        long number = options.StartNumber;
        for (int i = 0; i < proposals.Count; i++)
        {
            if (proposals[i].ExistingIndex < 0)
            {
                string name;
                do
                {
                    name = options.Label.Trim() + (number++).ToString(CultureInfo.InvariantCulture);
                } while (!names.Add(name));
                proposals[i] = proposals[i] with { Spot = proposals[i].Spot with { Name = name } };
            }
        }
    }

    private static ParkingSpot[] Layout(IReadOnlyList<ParkingSpot> existing, List<Proposal> proposals)
    {
        var spots = existing.ToList();
        foreach (var proposal in proposals)
            if (proposal.ExistingIndex >= 0) spots[proposal.ExistingIndex] = proposal.Spot;
            else spots.Add(proposal.Spot);
        return spots.ToArray();
    }

    private static bool Same(ParkingSpot a, ParkingSpot b) => a.X == b.X && a.Y == b.Y &&
        (a.SupportPoints ?? []).SequenceEqual(b.SupportPoints ?? []);

    private static List<Track> BuildTracks(IReadOnlyList<IReadOnlyList<ParkingBox>> frames, CancellationToken token)
    {
        var tracks = new List<Track>();
        for (int frame = 0; frame < frames.Count; frame++)
        {
            token.ThrowIfCancellationRequested();
            var boxes = new List<ParkingBox>();
            foreach (var b in frames[frame].Where(ValidBox).OrderByDescending(b => b.Confidence).ThenBy(b => b.X).ThenBy(b => b.Y))
                if (!boxes.Any(other => IoU(b, other) > .98)) boxes.Add(b);
            var available = tracks.Where(t => t.Boxes.Take(frame).Select((b, f) => (b, f)).Any(x => x.b is not null && frame - x.f <= 2))
                .Select(t => (Track: t, Median: t.Median)).ToArray();
            var edges = available.SelectMany(t => boxes.Select((box, b) => (t.Track, Box: b, Score: IoU(t.Median, box))))
                .Where(e => e.Score >= .45).OrderByDescending(e => e.Score).ToArray();
            var usedTracks = new HashSet<Track>();
            var usedBoxes = new HashSet<int>();
            foreach (var e in edges)
                if (!usedTracks.Contains(e.Track) && !usedBoxes.Contains(e.Box))
                {
                    e.Track.Boxes[frame] = boxes[e.Box];
                    usedTracks.Add(e.Track);
                    usedBoxes.Add(e.Box);
                }
            for (int b = 0; b < boxes.Count; b++)
                if (!usedBoxes.Contains(b))
                {
                    if (tracks.Count >= 128) throw new ParkingSettingsException("discovery_capacity");
                    var track = new Track(frames.Count);
                    track.Boxes[frame] = boxes[b];
                    tracks.Add(track);
                }
        }
        return tracks;
    }

    private static bool Stationary(Track track)
    {
        var median = track.Median;
        var boxes = track.Boxes.OfType<ParkingBox>().ToArray();
        return boxes.All(b => Math.Abs(b.X + b.Width / 2 - median.X - median.Width / 2) <= median.Width * .12 &&
            Math.Abs(b.Y + b.Height / 2 - median.Y - median.Height / 2) <= median.Height * .12 && IoU(b, median) >= .65);
    }

    private static IEnumerable<(int Index, double Score)> Ownership(Track track, IReadOnlyList<ParkingSpot> spots,
        ParkingOccupancy.BoxMatcher matcher)
    {
        var boxes = track.Boxes.OfType<ParkingBox>().ToArray();
        var primary = new int[spots.Count];
        var assigned = new int[spots.Count];
        var repairable = new int[spots.Count];
        foreach (var box in boxes)
        {
            var (owner, strength) = matcher.Match(box);
            if (owner >= 0)
            {
                assigned[owner]++;
                if (strength >= 2) primary[owner]++;
            }
            else if (matcher.RepairablePrimary is int weak && weak >= 0) repairable[weak]++;
        }
        var median = track.Median;
        for (int i = 0; i < spots.Count; i++)
        {
            double main = primary[i] / (double)boxes.Length, total = assigned[i] / (double)boxes.Length;
            double weak = repairable[i] / (double)boxes.Length;
            if (main < .5 && total < .7 && weak < .7) continue;
            var spot = spots[i];
            double dx = (spot.X - median.X - median.Width / 2) / (median.Width / 2);
            double dy = (spot.Y - median.Y - median.Height / 2) / (median.Height / 2);
            yield return (i, (main >= .5 ? 2 + main : total >= .7 ? total : weak * .5) +
                Math.Clamp(1 - (dx * dx + dy * dy) / 2, -1, 1) * .6);
        }
    }

    private static ParkingSpot? Optimize(Track track, Track[] tracks, ParkingSpot? old, CancellationToken token)
    {
        var median = track.Median;
        var own = track.Boxes.OfType<ParkingBox>().ToArray();
        var neighbours = tracks.Where(t => t != track && IoU(t.Median, median) > 0).ToArray();
        var points = new List<Point>();
        if (old is not null)
        {
            points.Add(new(old.X, old.Y));
            points.AddRange((old.SupportPoints ?? []).Select(p => new Point(p.X, p.Y)));
        }
        for (int y = 0; y < 9; y++)
            for (int x = 0; x < 9; x++)
                points.Add(new(median.X + median.Width * (.18 + .08 * x), median.Y + median.Height * (.18 + .08 * y)));
        var candidates = points.Where(Valid).Distinct().Select(p =>
        {
            ulong mask = 0;
            for (int f = 0; f < own.Length; f++) if (Interior(own[f], p)) mask |= 1UL << f;
            double coverage = BitOperations.PopCount(mask) / (double)own.Length;
            double foreign = neighbours.Select(t => t.Boxes.OfType<ParkingBox>().Count(b => Contains(b, p)) / (double)t.Count).DefaultIfEmpty().Max();
            double movement = old is null ? 0 : Math.Min(1, Distance(p, new(old.X, old.Y), median));
            return new Candidate(p, mask, coverage * 4 - foreign * 6 + own.Average(b => Margin(b, p)) * .3 - movement * .08);
        }).Where(c => BitOperations.PopCount(c.Coverage) >= Math.Ceiling(own.Length * .8) &&
            neighbours.All(t => t.Boxes.OfType<ParkingBox>().Count(b => Contains(b, c.Point)) <= t.Count * .1))
            .OrderByDescending(c => c.Quality).ThenBy(c => c.Point.Y).ThenBy(c => c.Point.X).ToArray();
        if (candidates.Length < 4) return null;
        bool Safe(Point p) => candidates.Any(c => c.Point == p);
        // Keep a valid manual layout byte-for-byte, including its support point IDs.
        if (old is not null && Safe(new(old.X, old.Y)) && old.SupportPoints is { Length: >= 2 } supports &&
            supports.All(p => Safe(new(p.X, p.Y))) && supports.Select(p => new Point(p.X, p.Y)).Distinct().Count() == supports.Length &&
            supports.All(p => p.X != old.X || p.Y != old.Y)) return old;

        var shortlist = new List<Candidate>();
        foreach (var candidate in candidates)
            if (shortlist.Count == 0 || shortlist.All(c => Distance(c.Point, candidate.Point, median) >= .12))
            {
                shortlist.Add(candidate);
                if (shortlist.Count == 18) break;
            }
        if (shortlist.Count < 4) return null;
        var primaries = old is not null && Safe(new(old.X, old.Y))
            ? candidates.Where(c => c.Point == new Point(old.X, old.Y)).ToArray()
            : shortlist.Take(4).ToArray();
        double best = double.NegativeInfinity;
        Candidate[]? selected = null;
        foreach (var main in primaries)
        {
            token.ThrowIfCancellationRequested();
            for (int a = 0; a < shortlist.Count; a++)
                for (int b = a + 1; b < shortlist.Count; b++)
                    for (int c = b + 1; c < shortlist.Count; c++)
                    {
                        Candidate[] group = [main, shortlist[a], shortlist[b], shortlist[c]];
                        if (group.Select(p => p.Point).Distinct().Count() != 4) continue;
                        ulong majority = (group[1].Coverage & group[2].Coverage) | (group[1].Coverage & group[3].Coverage) | (group[2].Coverage & group[3].Coverage);
                        double recovery = BitOperations.PopCount(majority) / (double)own.Length;
                        if (recovery < .9) continue;
                        double spread = group.SelectMany((p, i) => group.Skip(i + 1).Select(q => Distance(p.Point, q.Point, median))).Min();
                        double area = Math.Abs((group[2].Point.X - group[1].Point.X) * (group[3].Point.Y - group[1].Point.Y) -
                            (group[2].Point.Y - group[1].Point.Y) * (group[3].Point.X - group[1].Point.X)) / (median.Width * median.Height);
                        double score = main.Quality + group.Skip(1).Average(p => p.Quality) + recovery * 2 + spread * .7 + area * .3;
                        if (score <= best) continue;
                        best = score;
                        selected = group;
                    }
        }
        if (selected is null) return null;
        var spot = old ?? new ParkingSpot(Guid.NewGuid().ToString("N"), "", selected[0].Point.X, selected[0].Point.Y);
        int count = Math.Max(3, old?.SupportPoints?.Length ?? 0);
        var chosen = selected.Skip(1).Select(c => c.Point).ToList();
        foreach (var candidate in candidates)
            if (chosen.Count < count && candidate.Point != selected[0].Point && !chosen.Contains(candidate.Point))
                chosen.Add(candidate.Point);
        if (chosen.Count < count) return null;
        return spot with
        {
            X = selected[0].Point.X,
            Y = selected[0].Point.Y,
            SupportPoints = chosen.Select((p, i) => new ParkingSupportPoint(
                old?.SupportPoints is { } prior && i < prior.Length ? prior[i].Id : Guid.NewGuid().ToString("N"), p.X, p.Y)).ToArray()
        };
    }

    private static bool Valid(Point p) => double.IsFinite(p.X) && double.IsFinite(p.Y) && p.X is >= 0 and <= 1 && p.Y is >= 0 and <= 1;

    private static bool ValidId(string? id) => !string.IsNullOrEmpty(id) && id.All(ch => char.IsAsciiLetterOrDigit(ch) || ch is '-' or '_');

    private static bool ValidBox(ParkingBox b) => b is not null && double.IsFinite(b.X + b.Y + b.Width + b.Height) &&
        b.Width > 0 && b.Height > 0 && b.X >= 0 && b.Y >= 0 && b.X + b.Width <= 1.000001 && b.Y + b.Height <= 1.000001 &&
        float.IsFinite(b.Confidence) && b.Confidence is >= 0 and <= 1;

    private static bool Contains(ParkingBox b, Point p) => p.X >= b.X && p.X <= b.X + b.Width && p.Y >= b.Y && p.Y <= b.Y + b.Height;

    private static bool Interior(ParkingBox b, Point p) => p.X >= b.X + b.Width * .15 && p.X <= b.X + b.Width * .85 && p.Y >= b.Y + b.Height * .15 && p.Y <= b.Y + b.Height * .85;

    private static double Margin(ParkingBox b, Point p) => Math.Min(Math.Min((p.X - b.X) / b.Width, (b.X + b.Width - p.X) / b.Width),
        Math.Min((p.Y - b.Y) / b.Height, (b.Y + b.Height - p.Y) / b.Height));

    private static double Distance(Point a, Point b, ParkingBox scale) => Math.Sqrt(Math.Pow((a.X - b.X) / scale.Width, 2) + Math.Pow((a.Y - b.Y) / scale.Height, 2));

    private static double IoU(ParkingBox a, ParkingBox b)
    {
        double area = Math.Max(0, Math.Min(a.X + a.Width, b.X + b.Width) - Math.Max(a.X, b.X)) *
            Math.Max(0, Math.Min(a.Y + a.Height, b.Y + b.Height) - Math.Max(a.Y, b.Y));
        return area / (a.Width * a.Height + b.Width * b.Height - area);
    }

    private static ParkingBox Representative(ParkingBox[] boxes)
    {
        double Median(Func<ParkingBox, double> selector)
        {
            var values = boxes.Select(selector).Order().ToArray();
            return values[values.Length / 2];
        }
        return new(Median(b => b.X), Median(b => b.Y), Median(b => b.Width), Median(b => b.Height), boxes[0].ClassId, boxes.Max(b => b.Confidence));
    }
}
