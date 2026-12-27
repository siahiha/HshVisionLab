using HshDetectionEngin;
using Emgu.CV;
using Emgu.CV.CvEnum;
using Emgu.CV.Structure;

internal static class ParkingOccupancyChecks
{
    public static void Run(Action<bool, string> check)
    {
        CheckLiveBorders(check);
        CheckRejectedEdge(check);
        check(ParkingSampler.ResultLifetimeMs(1000, 1000, TimeSpan.Zero) == 3000,
            "A fast one-second camera keeps its ordinary three-second stale deadline.");
        long slowResultLife = ParkingSampler.ResultLifetimeMs(1000, 6000, TimeSpan.FromMilliseconds(2700));
        check(slowResultLife > 6000 && slowResultLife <= 12000,
            "A successful six-second cycle must outlive the next cycle even when delivery takes 2.7 seconds.");
        check(ParkingSampler.ResultLifetimeMs(1000, 180_000, TimeSpan.FromSeconds(55)) == 5000 &&
            ParkingSampler.ResultLifetimeMs(1000, 180_000, TimeSpan.FromSeconds(61)) <= 0,
            "A stalled worker cannot extend the age of a one-second camera's image past one minute.");
        check(ParkingSampler.ResultLifetimeMs(120_000, 120_000, TimeSpan.Zero) == 240_000,
            "Long configured sampling intervals retain their usual freshness window.");
        var tracker = new ParkingOccupancy();
        ParkingSpot[] spots = [new("near", "A-01", .25, .375), new("edge", "A-02", .5, .5),
            new("outside", "A-03", .75, .5)];
        ParkingBox car = new(.125, .25, .375, .25, 2, .88f);
        var initial = tracker.Observe(spots, [car]);
        check(initial.All(s => s.State == "unknown"), "A single sample cannot confirm a parking state.");
        var second = tracker.Observe(spots, [car, car]);
        check(second.Select(s => s.State).SequenceEqual(["unknown", "empty", "empty"]),
            "The default confirms rejected edge and uncovered points empty on observation two while the winner needs a third.");
        var confirmed = tracker.Observe(spots, [car]);
        check(confirmed.Select(s => s.Id).SequenceEqual(spots.Select(s => s.Id)) &&
            confirmed.Select(s => s.State).SequenceEqual(["occupied", "empty", "empty"]),
            "A shared box confirms its clear winner and rejects its geometrically unrelated edge point.");
        var missed = tracker.Observe(spots, []);
        check(missed[0].State == "occupied", "One missed detection must preserve occupied state.");
        tracker.Observe(spots, [car]);
        check(tracker.Observe(spots, [])[0].State == "occupied", "An intermittent miss must restart confirmation.");
        check(tracker.Observe(spots, [])[0].State == "empty", "Two clear valid samples must mark the space empty.");
        tracker.Reset();
        check(tracker.Observe(spots, []).All(s => s.State == "unknown"), "Recovery must require two fresh observations.");
        check(tracker.Observe(spots, [car])[0].State == "unknown", "Different first and second observations must not confirm.");
        check(tracker.Observe(spots, [car])[0].State == "unknown", "A passing car must not confirm on observation two by default.");
        check(tracker.Observe(spots, [car])[0].State == "occupied", "Three fresh positive observations confirm recovery by default.");

        var asymmetric = new ParkingOccupancy(1, 4);
        check(asymmetric.Observe(spots, [car])[0].State == "occupied", "A threshold of one confirms on the first observation.");
        for (int i = 0; i < 3; i++)
            check(asymmetric.Observe(spots, [])[0].State == "occupied", "Keep occupied while an empty streak is pending.");
        asymmetric.Observe(spots, [car]);
        for (int i = 0; i < 3; i++)
            check(asymmetric.Observe(spots, [])[0].State == "occupied", "An intervening detection restarts the empty streak.");
        check(asymmetric.Observe(spots, [])[0].State == "empty", "Four consecutive clear observations confirm empty.");
        var passing = new ParkingOccupancy(4, 1);
        check(passing.Observe(spots, [])[0].State == "empty", "Vacancy may also be confirmed on the first observation.");
        for (int i = 0; i < 3; i++)
            check(passing.Observe(spots, [car])[0].State == "empty", "A short passing vehicle keeps the confirmed spot empty.");
        passing.Observe(spots, []);
        for (int i = 0; i < 3; i++)
            check(passing.Observe(spots, [car])[0].State == "empty", "A clear observation interrupts a pending occupied streak.");
        check(passing.Observe(spots, [car])[0].State == "occupied", "Four consecutive detections confirm occupied.");

        var history = new ParkingOccupancy(3, 2);
        var changes = new List<(string State, DateTime First, ParkingBox? Vehicle)>();
        DateTime start = new(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        void Sample(int second, params ParkingBox[] boxes) =>
            history.Observe([spots[0]], boxes, start.AddSeconds(second),
                (_, state, first, vehicle) => changes.Add((state, first, vehicle)));
        Sample(0);
        Sample(5);
        check(changes.SequenceEqual([("empty", start, (ParkingBox?)null)]), "The first confirmed baseline starts at its first frame.");
        Sample(10, car);
        Sample(15, car);
        Sample(20);
        Sample(25, car);
        Sample(30, car);
        var overlapping = car with { Width = .25, Confidence = .95f };
        var unrelated = car with { X = .80, Confidence = .99f };
        Sample(35, unrelated, car, overlapping);
        Sample(40, car);
        check(changes.Count == 2 && changes[1] == ("occupied", start.AddSeconds(25), overlapping),
            "The confirmed streak uses its own start and the highest scoring vehicle covering this spot.");
        Sample(45);
        Sample(50, car);
        Sample(55, car);
        Sample(60, car);
        check(changes.Count == 2, "An interrupted exit and reconfirmation do not generate another arrival.");
        Sample(65);
        history.Reset();
        Sample(90);
        check(changes.Count == 2, "An outage is not a departure and breaks the pending empty streak.");
        Sample(95);
        check(changes.Count == 3 && changes[2] == ("empty", start.AddSeconds(90), null),
            "The recovered empty streak starts after the outage and supplies no exit-frame vehicle.");

        CheckAmbiguity(check);
        ParkingSupportPointChecks.Run(check);
        ParkingAssignmentChecks.Run(check);

        using var native = new Mat(1080, 1920, DepthType.Cv8U, 3);
        native.SetTo(new MCvScalar(0, 0, 0));
        using (var carRegion = new Mat(native, new System.Drawing.Rectangle(960, 270, 480, 540)))
            carRegion.SetTo(new MCvScalar(20, 140, 230));
        var crop = ParkingSampler.CropVehicle(native, new(.5, .25, .25, .5, 2, 1));
        using var decoded = new Mat();
        CvInvoke.Imdecode(crop!, ImreadModes.ColorBgr, decoded);
        var mean = CvInvoke.Mean(decoded);
        check(decoded.Width == 480 && decoded.Height == 540 && Math.Abs(mean.V2 - 230) < 3 &&
            Math.Abs(mean.V1 - 140) < 3, "The evidence JPEG is taken at native resolution from the matching rectangle.");
    }

    private sealed record BorderSample(ParkingBox[] Boxes);
    private sealed record BorderFixture(ParkingSpot[] Spots, ParkingBox[] ScreenshotBoxes, BorderSample[] Samples);

    private static void CheckLiveBorders(Action<bool, string> check)
    {
        var fixture = System.Text.Json.JsonSerializer.Deserialize<BorderFixture>(
            File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", "ParkingBorderObservations.json")),
            new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web))!;
        DateTime start = new(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        foreach (bool reverse in new[] { false, true })
        {
            var points = reverse ? fixture.Spots.Reverse().ToArray() : fixture.Spots;
            var screenshot = reverse ? fixture.ScreenshotBoxes.Reverse().ToArray() : fixture.ScreenshotBoxes;
            var tracker = new ParkingOccupancy();
            IReadOnlyList<ParkingSpotState> states = [];
            for (int i = 0; i < 3; i++) states = tracker.Observe(points, screenshot, start.AddSeconds(i * 5), null);
            var byId = states.ToDictionary(s => s.Id);
            check(byId["spot-6"] is { State: "empty", AmbiguityExpired: false } && byId["spot-4"].State == "occupied",
                "Full screenshot: the border point confirms absent while the central person confirms present, in either ordering.");
            check(new[] { 1, 2, 5, 7 }.All(i => byId["spot-" + i].State == "occupied") && byId["spot-0"].State == "unknown",
                "Full screenshot: reliable primaries confirm presence; the corner-only primary needs auxiliary evidence.");

            var corner = fixture.Spots[0];
            var own = screenshot.Single(box => box.Contains(corner) && fixture.Spots.Count(box.Contains) == 1);
            var supplemented = points.Select(point => point.Id == corner.Id ? point with { SupportPoints = [
                new("aux-left", own.X + own.Width * .4, own.Y + own.Height * .5),
                new("aux-right", own.X + own.Width * .6, own.Y + own.Height * .5)] } : point).ToArray();
            check(new ParkingOccupancy(1, 1).Observe(supplemented, screenshot).Single(s => s.Id == corner.Id).State == "occupied",
                "Full screenshot: auxiliary evidence completes the questionable corner primary without moving it or changing its neighbour.");

            tracker.Reset();
            for (int i = 0; i < fixture.Samples.Length; i++)
            {
                var boxes = fixture.Samples[i].Boxes;
                states = tracker.Observe(points, reverse ? boxes.Reverse().ToArray() : boxes, start.AddSeconds(i * 5), null);
                if (i < 1) continue;
                check(states.Single(s => s.Id == "spot-6") is { State: "empty", AmbiguityExpired: false },
                    "Distinct live samples: a top-border point stays absent as its radial score crosses the old threshold.");
            }
            for (int i = 4; i <= 12; i++)
                states = tracker.Observe(points, fixture.Samples[^1].Boxes, start.AddSeconds(i * 5), null);
            check(states.Single(s => s.Id == "spot-6") is { State: "empty", AmbiguityExpired: false },
                "Sustained live border geometry never starts a false ambiguity deadline.");
        }

        ParkingSpot[] edgeOnly = [new("top", "Top", .5, .05), new("side", "Side", .02, .4)];
        check(new ParkingOccupancy(1, 1, 0).Observe(edgeOnly, [new(0, 0, 1, 1, 0, .9f)])
            .All(s => s is { State: "unknown", AmbiguityExpired: true }),
            "When all covered points are at the border, no point is declared clear without an interior owner.");
        ParkingSpot[] ownerAndBorder = [new("owner", "Owner", .5, .5), new("border", "Border", .5, .1)];
        var half = new ParkingOccupancy(1, 1).Observe(ownerAndBorder, [new(0, 0, 1, 1, 0, .9f)]);
        check(half[0].State == "occupied" && half[1].State == "empty",
            "A high radial score at a single-axis border cannot compete with a reliable interior owner.");
    }

    private static void CheckRejectedEdge(Action<bool, string> check)
    {
        // Approximate rectangle and point centres from the reported 98x156 crop, not model output.
        DateTime start = new(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        ParkingSpot[] points = [new("owner", "Owner", 26d / 98, 75d / 156), new("edge", "Edge", 59d / 98, 17d / 156)];
        ParkingBox box = new(8d / 98, 10d / 156, 78d / 98, 126d / 156, 0, .9f);
        var tracker = new ParkingOccupancy();
        IReadOnlyList<ParkingSpotState> Sample(int second) => tracker.Observe(points, [box], start.AddSeconds(second), null);
        Sample(0);
        check(Sample(1)[1] is { State: "empty", AmbiguityExpired: false },
            "Reported crop: a rejected top-edge point confirms absent instead of entering ambiguity.");
        var confirmed = Sample(2);
        check(confirmed[0].State == "occupied" && confirmed[1].State == "empty" &&
            tracker.ExpireAmbiguities(confirmed, start.AddMinutes(1)).All(s => !s.AmbiguityExpired),
            "Reported crop: the owner confirms present and an excluded edge point never starts an ambiguity deadline.");

        ParkingBox edgeOnly = new(54d / 98, 12d / 156, 10d / 98, 10d / 156, 0, .9f);
        var departure = new ParkingOccupancy(1, 2);
        var changes = new List<(string Spot, string State, DateTime First)>();
        IReadOnlyList<ParkingSpotState> Observe(int second, params ParkingBox[] boxes) =>
            departure.Observe(points, boxes, start.AddSeconds(second), (spot, state, first, _) => changes.Add((spot.Id, state, first)));
        Observe(0, edgeOnly);
        check(Observe(1, box)[1].State == "occupied", "Edge rejection still respects the configured clear confirmation count.");
        check(Observe(2, box)[1] is { State: "empty", AmbiguityExpired: false } &&
            changes.Count(change => change.Spot == "edge" && change.State == "empty") == 1 &&
            changes.Last() == ("edge", "empty", start.AddSeconds(1)),
            "A previously occupied edge point confirms departure from its first valid rejection, without a timeout.");

        foreach (bool reverse in new[] { false, true })
        {
            var ordered = reverse ? points.Reverse().ToArray() : points;
            var other = new ParkingBox(0, 0, 1, .6, 0, .9f);
            ParkingBox[] mixed = reverse ? [other, box] : [box, other];
            var contested = new ParkingOccupancy(1, 1, 0).Observe(ordered, mixed).ToDictionary(s => s.Id);
            check(contested["owner"].State == "occupied" && contested["edge"] is { State: "unknown", AmbiguityExpired: true },
                "Rejecting a point for one box cannot erase viable ambiguity from another box, in either ordering.");
            ParkingBox[] supported = reverse ? [edgeOnly, box] : [box, edgeOnly];
            check(new ParkingOccupancy(1, 1).Observe(ordered, supported).All(s => s.State == "occupied"),
                "An edge rejected by one box remains present when it has its own single-point detection.");
        }

        foreach (var (x, y) in new[] { (58, 17), (60, 18), (57, 16) })
        {
            var jittered = new[] { points[0], points[1] with { X = x / 98d, Y = y / 156d } };
            check(new ParkingOccupancy(1, 1).Observe(jittered, [box])[1].State == "empty",
                "Small top-edge coordinate changes preserve rejection of the unrelated point.");
        }
    }

    private static void CheckAmbiguity(Action<bool, string> check)
    {
        DateTime start = new(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        ParkingSpot[] pair = [new("a", "A", .4, .5), new("b", "B", .6, .5)];
        ParkingBox left = new(.35, .4, .1, .2, 2, .7f), right = left with { X = .55 };
        ParkingBox shared = new(.3, .4, .4, .2, 2, .99f);
        var singleEdge = new ParkingOccupancy(1, 1);
        check(singleEdge.Observe([new("edge", "Edge", .3, .4)], [shared]).Single().State == "unknown",
            "A lone primary on the corner needs auxiliary evidence instead of automatically claiming the box.");

        foreach (bool reverse in new[] { false, true })
        {
            var evidence = new Dictionary<string, ParkingBox?>();
            var direct = new ParkingOccupancy(1, 1);
            var points = reverse ? pair.Reverse().ToArray() : pair;
            ParkingBox[] boxes = reverse ? [right, left, shared] : [shared, left, right];
            var states = direct.Observe(points, boxes, start, (spot, _, _, box) => evidence[spot.Id] = box);
            check(states.All(s => s.State == "occupied") && evidence["a"] == left && evidence["b"] == right,
                "Single-point boxes own their spots before higher-confidence shared boxes, in either ordering.");
            var duplicate = new ParkingOccupancy(1, 1);
            ParkingBox winner = new(.3, .4, .6, .2, 2, .9f);
            var scored = duplicate.Observe(points, [right, winner, winner], start, null).ToDictionary(s => s.Id);
            check(scored["b"].State == "occupied" && scored["a"].State == "empty",
                "A duplicate shared box cannot fill or create ambiguity for its clearly rejected runner-up.");
        }

        var samePoints = pair.Select(s => s with { X = .5 }).ToArray();
        check(new ParkingOccupancy(1, 1, 0).Observe(samePoints, [shared]).All(s => s is { State: "unknown", AmbiguityExpired: true }),
            "Coincident points remain ambiguous and a zero timeout expires immediately.");
        ParkingSpot[] weak = [new("a", "A", .1, 0), new("b", "B", .99, 0)];
        check(new ParkingOccupancy(1, 1).Observe(weak, [new(0, 0, 1, 1, 2, 1)]).All(s => s.State == "unknown"),
            "A large score margin cannot accept a winner with poor absolute geometry.");
        ParkingSpot[] close = [new("a", "A", .49, .5), new("b", "B", .55, .5)];
        check(new ParkingOccupancy(1, 1).Observe(close, [shared]).All(s => s.State == "unknown"),
            "Two high but similar scores require ambiguity handling rather than choosing the closest point.");

        ParkingSpot[] four = [new("a", "A", .2, .5), new("b", "B", .4, .5),
            new("c", "C", .6, .5), new("d", "D", .8, .5)];
        ParkingBox a = new(.15, .4, .1, .2, 2, .9f), c = a with { X = .55 };
        ParkingBox ab = new(.1, .4, .4, .2, 2, .9f), cd = ab with { X = .5 };
        var timed = new ParkingOccupancy(1, 1, 10);
        int confirmations = 0;
        IReadOnlyList<ParkingSpotState> Timed(int second, params ParkingBox[] boxes) =>
            timed.Observe(four, boxes, start.AddSeconds(second), (_, _, _, _) => confirmations++);
        Timed(0, a, c);
        Timed(1, ab, c);
        Timed(6, ab, cd);
        var firstExpired = Timed(11, ab, cd);
        check(firstExpired.Select(s => s.State).SequenceEqual(["unknown", "unknown", "occupied", "empty"]) &&
            firstExpired.Take(2).All(s => s.AmbiguityExpired),
            "One shared duration uses each ambiguity's own start, unaffected by new frames or other spots.");
        var allExpired = timed.ExpireAmbiguities(firstExpired, start.AddSeconds(16));
        check(allExpired.All(s => s is { State: "unknown", AmbiguityExpired: true }) && confirmations == 4,
            "Polling expires pending ambiguity without another inference or invented history confirmation.");
        check(ReferenceEquals(allExpired, timed.ExpireAmbiguities(allExpired, start.AddSeconds(17))),
            "Repeated expiration polls reuse the result without extending the deadline.");
        var recovered = Timed(18, a, c);
        check(recovered.Select(s => s.State).SequenceEqual(["occupied", "empty", "occupied", "empty"]) && confirmations == 4,
            "Recovery of the same confirmed states clears expiry without duplicate arrival or departure callbacks.");
        Timed(19, ab, cd);
        check(Timed(20, ab, cd).Select(s => s.State).SequenceEqual(["occupied", "empty", "occupied", "empty"]),
            "A resolved ambiguity grants the next ambiguity a new full timeout.");
        timed.Reset();
        check(Timed(40, ab, cd).All(s => s.State == "unknown" && !s.AmbiguityExpired),
            "Reset clears old confirmations, ownership and ambiguity deadlines.");

        var streak = new ParkingOccupancy(3, 2, 10);
        var changes = new List<(string Spot, string State, DateTime First)>();
        IReadOnlyList<ParkingSpotState> Streak(int second, params ParkingBox[] boxes) =>
            streak.Observe(pair, boxes, start.AddSeconds(second), (spot, state, first, _) => changes.Add((spot.Id, state, first)));
        Streak(0); Streak(1);
        Streak(2, left); Streak(3, left);
        Streak(4, shared);
        Streak(5, left); Streak(6, left);
        check(changes.Count == 2, "Ambiguity interrupts a pending occupied streak even before its timeout.");
        Streak(7, left);
        check(changes.Last() == ("a", "occupied", start.AddSeconds(5)),
            "An arrival after ambiguity begins at the first new unambiguous observation.");
        Streak(8);
        Streak(9, shared); Streak(19, shared);
        check(Streak(20, left)[0] is { State: "unknown", AmbiguityExpired: true } &&
            Streak(21, left)[0].State == "unknown" && Streak(22, left)[0] is { State: "occupied", AmbiguityExpired: false } && changes.Count == 3,
            "Expired spots need a full fresh streak and returning occupancy does not duplicate history.");
        Streak(23); Streak(24);
        check(changes.Last() == ("a", "empty", start.AddSeconds(23)) && changes.Count == 4,
            "A real departure after recovery uses only new clear frames.");
    }
}
