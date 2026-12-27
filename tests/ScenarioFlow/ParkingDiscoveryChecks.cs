using HshDetectionEngin;

internal static class ParkingDiscoveryChecks
{
    public static void Run(Action<bool, string> check)
    {
        ParkingBox first = new(.08, .2, .28, .5, 2, .9f), second = new(.6, .2, .28, .5, 2, .9f);
        IReadOnlyList<IReadOnlyList<ParkingBox>> Frames(params ParkingBox[] boxes) =>
            Enumerable.Range(0, 10).Select(_ => (IReadOnlyList<ParkingBox>)boxes.ToArray()).ToArray();
        var options = new ParkingDiscoveryOptions();
        ParkingDiscoveryResult Analyze(ParkingSpot[] spots, IReadOnlyList<IReadOnlyList<ParkingBox>> frames) =>
            ParkingSpotDiscovery.Analyze(spots, frames, options);
        var result = Analyze([], Frames(first, second));
        check(result.Added == 2 && result.Updated == 0 && result.NeedsReview == 0 && result.Spots.Select(s => s.Name).SequenceEqual(["A1", "A2"]),
            "Two stable vehicles produce two deterministically named places.");
        check(result.Spots.All(s => s.SupportPoints is { Length: 3 } && s.SupportPoints.Select(p => (p.X, p.Y)).Append((s.X, s.Y)).Distinct().Count() == 4),
            "Each proposal has one main and three distinct auxiliary points.");
        var reversed = Analyze([], Frames(second, first));
        check(result.Spots.Select(s => (s.Name, s.X, s.Y)).SequenceEqual(reversed.Spots.Select(s => (s.Name, s.X, s.Y))),
            "Detector ordering cannot change spatial naming or geometry.");
        var people = ParkingSpotDiscovery.Analyze([], Frames(first with { ClassId = 0 }, second with { ClassId = 0 }), new("B", 5));
        check(people.Spots.Select(s => s.Name).SequenceEqual(["B5", "B6"]), "People use the same geometry and requested numbering.");
        var again = Analyze(result.Spots, Frames(first, second));
        check(again.Added == 0 && again.Updated == 0 && again.Spots.SequenceEqual(result.Spots),
            "A repeated scan is idempotent and preserves names, IDs and all point coordinates.");
        var old = new ParkingSpot("old", "Custom", .20, .45);
        var filled = Analyze([old], Frames(first, second));
        check(filled.Added == 1 && filled.Updated == 1 && filled.Spots[0] is { Id: "old", Name: "Custom", X: .20, Y: .45, SupportPoints.Length: 3 } &&
            filled.Spots[1].Name == "A1" && old.SupportPoints is null,
            "An existing primary is kept, missing supports are added, and only a new place consumes a number without mutating input.");
        var occupiedName = old with { Name = "a1" };
        var collision = Analyze([occupiedName], Frames(first, second));
        check(collision.Added == 1 && collision.Spots[1].Name == "A2", "Names are reserved case-insensitively without overwriting existing places.");
        var fallback = old with { X = .02, SupportPoints = [new("p1", .18, .4), new("p2", .25, .5)] };
        var recovered = Analyze([fallback], Frames(first));
        check(recovered.Added == 0 && recovered.Updated == 1 && recovered.Spots[0].Id == old.Id && recovered.Spots[0].X > .08 &&
            recovered.Spots[0].SupportPoints![0].Id == "p1" && recovered.Spots[0].SupportPoints![1].Id == "p2",
            "A place owned through support evidence is repaired with stable identity instead of duplicated.");
        var missed = new ParkingSpot("missed", "Missing", .95, .95);
        var partial = Analyze([old, missed], Frames(first));
        check(partial.Spots.Contains(missed) && partial.Spots.Length == 2, "Unseen and empty places are never removed or moved.");
        var partialSupport = Analyze([old with { SupportPoints = [new("one", .21, .4)] }], Frames(first));
        check(partialSupport.Updated == 1 && partialSupport.Spots[0].SupportPoints is { Length: 3 } && partialSupport.Spots[0].SupportPoints![0].Id == "one",
            "An unfinished single support point can be completed without losing its identity.");
        var border = Analyze([old with { X = .085 }], Frames(first));
        check(border.Added == 0 && border.Updated == 1 && border.Spots[0].X > .12, "An unsafe main point at the detection border is moved into the stable interior.");
        foreach (bool reverse in new[] { false, true })
        {
            var edgeOwner = new ParkingSpot("edge", "Edge", first.X, .45);
            var supportedOwner = fallback with { Id = "supported", Name = "Supported" };
            ParkingSpot[] original = reverse ? [supportedOwner, edgeOwner] : [edgeOwner, supportedOwner];
            var corrected = Analyze(original, Frames(first));
            check(corrected.Added == 0 && corrected.Updated == 1 && corrected.Spots.Single(s => s.Id == edgeOwner.Id) == edgeOwner &&
                corrected.Spots.Single(s => s.Id == supportedOwner.Id).X > first.X,
                "Discovery uses the supported owner instead of moving a neighbouring legacy border point into its box, in either order.");
            var uncertain = old with { X = .15, SupportPoints = [new("p1", .18, .4), new("p2", .25, .5)] };
            var rejected = new ParkingSpot("rival", "Rival", .29, .45)
                { SupportPoints = [new("r1", .8, .8), new("r2", .9, .9)] };
            original = reverse ? [rejected, uncertain] : [uncertain, rejected];
            var completed = Analyze(original, Frames(first));
            check(completed.Added == 0 && completed.Updated == 0 && completed.NeedsReview == 0 && completed.Spots.SequenceEqual(original),
                "Discovery accepts an already valid primary tie resolved by auxiliary evidence without moving either place or requesting review.");
            var sameSupport = supportedOwner with { Id = "duplicate", Name = "Duplicate", X = .95 };
            original = reverse ? [sameSupport, supportedOwner] : [supportedOwner, sameSupport];
            var unresolved = Analyze(original, Frames(first));
            check(unresolved.Added == 0 && unresolved.Updated == 0 && unresolved.NeedsReview == 1 && unresolved.Spots.SequenceEqual(original),
                "An unresolved auxiliary tie cannot be bypassed by discovery's legacy point repair fallback.");
        }
        var weakFrames = Enumerable.Range(0, 10).Select(i => (IReadOnlyList<ParkingBox>)new[] { first with { X = i < 4 ? .08 : .09 } }).ToArray();
        var weak = Analyze([old with { X = .085 }], weakFrames);
        check(weak.Added == 0 && weak.Updated == 0 && weak.NeedsReview == 1 && weak.ReviewBoxes.Length == 1,
            "Weak existing ownership is marked for review and cannot create a duplicate.");
        var duplicates = Analyze([], Frames(first, first, first with { X = .081 }));
        check(duplicates.Added == 1, "Repeated boxes cannot create repeated places.");
        var transient = Enumerable.Range(0, 10).Select(i => (IReadOnlyList<ParkingBox>)(i < 4 ? new[] { first } : [])).ToArray();
        check(Analyze([], transient).Added == 0, "A short-lived detection is not promoted to a place.");
        var moving = Enumerable.Range(0, 10).Select(i => (IReadOnlyList<ParkingBox>)new[] { first with { X = .08 + i * .018 } }).ToArray();
        check(Analyze([], moving).Added == 0, "A vehicle moving through the view cannot create a chain of parking places.");
        var jitter = Enumerable.Range(0, 10).Select(i => (IReadOnlyList<ParkingBox>)new[] { first with { X = .08 + (i % 3 - 1) * .007 } }).ToArray();
        check(Analyze([], jitter).Added == 1, "Small detector jitter is tolerated across the sampled frames.");
        var overlapA = first with { Width = .4 };
        var overlapB = second with { X = .34, Width = .4 };
        var overlap = Analyze([], Frames(overlapA, overlapB));
        check(overlap.Added == 2 && overlap.NeedsReview == 0, "Partially overlapping vehicles retain two distinct places.");
        foreach (var box in new[] { overlapA, overlapB })
        {
            var states = new ParkingOccupancy(1, 1).Observe(overlap.Spots, [box]);
            check(states.Count(s => s.State == "occupied") == 1, "A single overlapping vehicle cannot occupy its neighbour.");
            var target = overlap.Spots.Single(s => states.Any(state => state.Id == s.Id && state.State == "occupied"));
            var supportOnly = target with { X = .99, Y = .99 };
            check(new ParkingOccupancy(1, 1).Observe([supportOnly], [box]).Single().State == "occupied",
                "Auxiliary points still identify the same vehicle when the primary is missed.");
        }
        var severe = Analyze([], Frames(first with { Width = .5 }, first with { X = .09, Width = .5 }));
        check(severe.Added == 0 && severe.NeedsReview > 0, "Unresolvable overlap is left for review instead of forcing unsafe points.");
        var tied = Analyze([old, old with { Id = "other", Name = "Other" }], Frames(first));
        check(tied.Added == 0 && tied.Updated == 0 && tied.NeedsReview == 1 && tied.Spots[0] == old,
            "Two equally plausible existing owners are preserved and do not cause a third place.");
        var malformed = Analyze([], Frames(first with { X = double.NaN }, first with { Width = -1 }, first with { Confidence = float.NaN }));
        check(malformed.Added == 0, "Invalid geometry is ignored without publishing invalid coordinates.");
        using var cancel = new CancellationTokenSource(); cancel.Cancel();
        try { ParkingSpotDiscovery.Analyze([], Frames(first), options, cancel.Token); check(false, "Cancelled analysis was accepted."); }
        catch (OperationCanceledException) { check(true, "Cancelled analysis publishes no result."); }
        foreach (var invalid in new[] { new ParkingDiscoveryOptions(""), new("A", 0), new("A", 1, 4), new("A", 1, 31), new("A\n") })
            try { invalid.Validate(); check(false, "Invalid discovery options were accepted."); }
            catch (ParkingSettingsException ex) { check(ex.Code == "invalid_discovery_options", "Discovery limits are validated before camera access."); }
        try { Analyze([], Enumerable.Range(0, 31).Select(_ => (IReadOnlyList<ParkingBox>)new[] { first }).ToArray()); check(false, "Unbounded observations accepted."); }
        catch (ParkingSettingsException) { check(true, "The observation budget is bounded."); }
        var capacityBoxes = Enumerable.Range(0, 64).Select(i => new ParkingBox(.02 + i % 8 * .12, .02 + i / 8 * .12, .08, .08, 2, .9f)).ToArray();
        var capacityFrames = Enumerable.Range(0, 30).Select(_ => (IReadOnlyList<ParkingBox>)capacityBoxes).ToArray();
        var watch = System.Diagnostics.Stopwatch.StartNew();
        var capacity = ParkingSpotDiscovery.Analyze([], capacityFrames, new(DurationSeconds: 30));
        check(capacity.Added == 64 && capacity.NeedsReview == 0, "The maximum supported frame and detection budget produces a complete safe layout.");
        Console.WriteLine($"Discovery capacity: 64 targets, 30 observations, {watch.ElapsedMilliseconds} ms.");
        var maximumExisting = capacity.Spots.Concat(Enumerable.Range(0, 448)
            .Select(i => new ParkingSpot("unseen-" + i, "Unseen " + i, .995, .995))).ToArray();
        watch.Restart();
        var retained = Analyze(maximumExisting, capacityFrames);
        check(retained.Added == 0 && retained.Updated == 0 && retained.NeedsReview == 0 && retained.Spots.SequenceEqual(maximumExisting),
            "The shared matcher preserves 512 existing places at the full observation and detection budget.");
        Console.WriteLine($"Discovery existing capacity: 512 places, 64 targets, 30 observations, {watch.ElapsedMilliseconds} ms.");
    }

    public static async Task RunSamplerAsync(Action<bool, string> check)
    {
        // A missing shared camera exercises connecting/cancellation without a decoder or model.
        using var sampler = new ParkingSampler(() => [], _ => null, () => true);
        var camera = new ParkingCamera { SourceKind = "shared", SharedCameraId = "test", Spots = [] };
        using var cancel = new CancellationTokenSource();
        int reports = 0;
        var updates = new InlineDiscoveryProgress(value => { reports++; check(value.ElapsedMilliseconds == 0 && value.Phase == "connecting", "The sampling clock starts after the source is ready."); if (reports == 2) cancel.Cancel(); });
        var watch = System.Diagnostics.Stopwatch.StartNew();
        var running = sampler.DiscoverSpotsAsync(camera, new(DurationSeconds: 5), cancel.Token, updates: updates);
        try { await sampler.DiscoverSpotsAsync(camera, new(DurationSeconds: 5), CancellationToken.None); check(false, "Concurrent scan accepted."); }
        catch (ParkingSettingsException ex) { check(ex.Code == "discovery_busy", "Concurrent scans fail promptly without opening or queuing another capture."); }
        check(await sampler.PreviewAsync(camera, CancellationToken.None) is null, "A scan holds the shared editor preview slot.");
        try { await running; check(false, "Cancelled scan returned a layout."); }
        catch (OperationCanceledException) { check(reports == 2 && watch.ElapsedMilliseconds >= 200, "Connecting reports real progress and cancellation releases the live source lease."); }
        using var cancelled = new CancellationTokenSource(); cancelled.Cancel();
        try { await sampler.DiscoverSpotsAsync(camera, new(DurationSeconds: 5), cancelled.Token); check(false, "Cancelled scan accepted."); }
        catch (OperationCanceledException) { check(true, "Cancellation releases the slot and the next request observes its own cancellation."); }

        var session = new ParkingDiscoverySession([], new());
        var captured = DateTime.UtcNow.AddSeconds(-20); // Inference completed long after a fresh capture.
        var box = new ParkingBox(.1, .2, .3, .5, 2, .9f);
        ParkingSample Sample(int n) => new(captured.AddSeconds(n), captured.AddSeconds(n), "ok", [box], [], [1]);
        check(session.Add(Sample(0), 1, 1, true), "Freshness is assessed at acquisition rather than after slow inference.");
        check(!session.Add(Sample(0), 1, 1, true) && !session.Add(Sample(1), 1, 2, false), "Duplicate and stale-at-capture frames do not count as evidence.");
        check(session.Progress(CancellationToken.None)?.Sample is not null && session.Progress(CancellationToken.None)?.Spots.Length == 0,
            "The first successful sample publishes its boxes before proposing points.");
        session.Add(Sample(4), 1, 3, true); session.Add(Sample(8), 1, 4, true);
        var result = session.Complete(CancellationToken.None);
        var repeated = session.Preview(CancellationToken.None)!;
        check(result.Added == 1 && result.Samples == 3 && result.Spots[0].Id == repeated.Spots[0].Id &&
            result.Spots[0].SupportPoints!.Select(p => p.Id).SequenceEqual(repeated.Spots[0].SupportPoints!.Select(p => p.Id)),
            "Three distinct successful observations suffice on slow cameras, and preview point IDs remain stable.");
    }
    private sealed class InlineDiscoveryProgress(Action<ParkingDiscoveryUpdate> report) : IProgress<ParkingDiscoveryUpdate> { public void Report(ParkingDiscoveryUpdate value) => report(value); }
}
