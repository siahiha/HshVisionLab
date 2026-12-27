using HshDetectionEngin;

internal static class ParkingAssignmentChecks
{
    public static void Run(Action<bool, string> check)
    {
        ParkingBox car = new(.2, .2, .4, .4, 2, .9f);
        ParkingSupportPoint[] supports = [new("p1", .35, .35), new("p2", .45, .45), new("p3", .8, .8)];
        ParkingSpot main = new("a", "A", .4, .4);
        ParkingSpot fallback = new("b", "B", .9, .4) { SupportPoints = supports };
        ParkingSupportPoint[] outside = [new("o1", .75, .75), new("o2", .8, .8), new("o3", .9, .9)];
        Dictionary<string, ParkingSpotState> Classify(ParkingSpot[] spots, params ParkingBox[] boxes) =>
            new ParkingOccupancy(1, 1, 0).Observe(spots, boxes).ToDictionary(s => s.Id);

        foreach (bool reverse in new[] { false, true })
        {
            ParkingSpot[] Order(params ParkingSpot[] spots) => reverse ? spots.Reverse().ToArray() : spots;
            var clear = main with { SupportPoints = outside };
            var result = Classify(Order(clear, fallback), car, car);
            check(result["a"].State == "occupied" && result["b"].State == "empty",
                "An unambiguous interior primary stays decisive despite absent supports and the neighbour's majority.");
            foreach (double offset in new[] { -.001, 0, .001 })
            {
                var edge = clear with { X = .2 };
                var moved = car with { X = car.X + offset };
                result = Classify(Order(edge, fallback), moved, moved);
                check(result["a"].State == "empty" && result["b"].State == "occupied",
                    "Small detector jitter around an unreliable primary border cannot steal a supported neighbour's box.");
            }
            var suspect = main with { X = .3, SupportPoints = supports };
            var rival = main with { Id = "b", Name = "B", X = .5, SupportPoints = outside };
            result = Classify(Order(suspect, rival), car);
            check(result["a"].State == "occupied" && result["b"].State == "empty",
                "A primary tie is completed by positive support for one place and negative support for the other.");
            result = Classify(Order(suspect with { SupportPoints = outside }, rival), car);
            check(result.Values.All(s => s.State == "empty"),
                "Two uncertain primaries refuted by their own supports cannot create a false occupied or unknown state.");
            var noAuxiliary = suspect with { SupportPoints = null };
            result = Classify(Order(noAuxiliary, rival), car);
            check(result["a"].State == "occupied" && result["b"].State == "empty",
                "Negative support eliminates a rival without treating an absent support layout as negative evidence.");
            var centralSupport = main with { X = .05, SupportPoints = [new("a1", .4, .39), new("a2", .4, .41), new("a3", .9, .9)] };
            var marginalSupport = fallback with { SupportPoints = [new("b1", .27, .27), new("b2", .28, .28), new("b3", .85, .85)] };
            result = Classify(Order(centralSupport, marginalSupport), car, car with { X = .201 });
            check(result["a"].State == "occupied" && result["b"].State == "empty",
                "Equal auxiliary coverage can be resolved by a substantial geometry advantage in either order.");
            var tied = fallback with { SupportPoints = centralSupport.SupportPoints };
            result = Classify(Order(centralSupport, tied), car, car);
            check(result.Values.All(s => s is { State: "unknown", AmbiguityExpired: true }),
                "Indistinguishable auxiliary claims remain unknown instead of depending on configuration or detector order.");
            var interiorRival = fallback with { X = .52, SupportPoints = outside };
            result = Classify(Order(main, interiorRival), car);
            check(result["a"].State == "occupied" && result["b"].State == "empty",
                "A clear primary owner does not leave a rejected neighbour with negative support ambiguous.");
        }

        for (int total = 2; total <= ParkingSpot.MaximumSupportPoints; total++)
            for (int covered = 0; covered <= total; covered++)
            {
                var points = Enumerable.Range(0, total).Select(i => new ParkingSupportPoint("p" + i,
                    i < covered ? .32 + i * .02 : .75 + i * .01, i < covered ? .4 : .8)).ToArray();
                var spot = fallback with { SupportPoints = points };
                bool majority = covered >= total / 2 + 1;
                check(Classify([spot], car)["b"].State == (majority ? "occupied" : "empty"),
                    "Every supported point count uses a strict same-box majority; incomplete coverage is not ambiguity.");
            }

        // A separate unresolved detection must survive rejection by a clear box.
        ParkingSpot left = new("left", "Left", .4, .4), right = new("right", "Right", .6, .4);
        ParkingBox direct = new(.35, .3, .1, .2, 2, .8f), shared = new(.3, .3, .4, .2, 2, .9f);
        foreach (var boxes in new[] { new[] { direct, shared }, new[] { shared, direct } })
        {
            var result = Classify([left, right], boxes);
            check(result["left"].State == "occupied" && result["right"].State == "unknown",
                "Another unresolved box preserves genuine competition while direct presence remains decisive.");
        }

        DateTime start = new(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        var confirmed = new ParkingOccupancy(3, 2, 3);
        var partialBox = new ParkingBox(.3, .3, .1, .1, 2, .9f);
        var history = new List<string>();
        ParkingSpotState At(int second, ParkingSpot spot, params ParkingBox[] boxes) =>
            confirmed.Observe([spot], boxes, start.AddSeconds(second), (_, state, _, _) => history.Add(state))[0];
        At(0, fallback, car); At(1, fallback, car);
        check(At(2, fallback, car).State == "occupied", "Auxiliary presence requires all three configured fresh confirmations.");
        check(At(3, fallback, partialBox).State == "occupied" && At(4, fallback, partialBox).State == "empty" &&
            history.SequenceEqual(new[] { "occupied", "empty" }),
            "Partial support confirms departure with the configured empty streak instead of waiting for ambiguity expiry.");

        var recover = new ParkingOccupancy(3, 2, 3);
        ParkingSpot other = fallback with { Id = "c", Name = "C", X = .05 };
        ParkingSpotState RecoverAt(int second, params ParkingBox[] boxes) =>
            recover.Observe([fallback, other], boxes, start.AddSeconds(second), null)[0];
        RecoverAt(0, car);
        check(RecoverAt(3, car).AmbiguityExpired, "Unresolved true competition still expires at the existing deadline.");
        var ownBox = new ParkingBox(.85, .3, .1, .2, 2, .9f);
        check(RecoverAt(4, ownBox).State == "unknown" && RecoverAt(5, ownBox).State == "unknown" &&
            RecoverAt(6, ownBox) is { State: "occupied", AmbiguityExpired: false },
            "Recovery from real ambiguity requires a full new primary-confirmation streak.");
    }
}
