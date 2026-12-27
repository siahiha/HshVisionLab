using HshDetectionEngin;

internal static class ParkingSupportPointChecks
{
    public static void Run(Action<bool, string> check)
    {
        ParkingBox car = new(.2, .2, .4, .4, 2, .9f);
        ParkingSpot fallback = new("a", "A", .1, .4)
        {
            SupportPoints = [new("p1", .35, .35), new("p2", .45, .45)]
        };
        var tracker = new ParkingOccupancy(3, 2);
        check(tracker.Observe([fallback], [car]).Single().State == "unknown" &&
            tracker.Observe([fallback], [car]).Single().State == "unknown" &&
            tracker.Observe([fallback], [car]).Single().State == "occupied",
            "Support points confirm the missed primary only after the configured positive streak.");
        check(tracker.Observe([fallback], []).Single().State == "occupied" &&
            tracker.Observe([fallback], []).Single().State == "empty",
            "Support point departures retain the independent empty confirmation count.");

        var partial = fallback with { SupportPoints = [new("p1", .35, .35), new("p2", .8, .8)] };
        check(new ParkingOccupancy(1, 1, 0).Observe([partial], [car]).Single() is { State: "empty", AmbiguityExpired: false },
            "Less than an auxiliary majority, without a clear primary, is negative evidence rather than ambiguity.");
        ParkingBox other = new(.7, .7, .2, .2, 2, .9f);
        check(new ParkingOccupancy(1, 1, 0).Observe([partial], [car, other]).Single().State == "empty",
            "Support points covered by different vehicles are never pooled into a positive vote or create spurious ambiguity.");
        var three = fallback with { SupportPoints = [new("p1", .35, .35), new("p2", .45, .45), new("p3", .8, .8)] };
        check(new ParkingOccupancy(1, 1).Observe([three], [car]).Single().State == "occupied",
            "Two of three interior support points form a strict majority.");
        var four = three with { SupportPoints = [.. three.SupportPoints!, new("p4", .9, .9)] };
        check(new ParkingOccupancy(1, 1, 0).Observe([four], [car]).Single().State == "empty",
            "Half the support points do not constitute a majority or an ambiguous positive claim.");
        var edge = fallback with { SupportPoints = [new("p1", .2, .3), new("p2", .6, .5)] };
        check(new ParkingOccupancy(1, 1).Observe([edge], [car]).Single().State == "empty",
            "Support points on a detection border do not create an auxiliary ownership claim.");

        ParkingSpot primary = new("b", "B", .4, .4);
        var singleSupport = fallback with { SupportPoints = [new("p1", .35, .35)] };
        check(new ParkingOccupancy(1, 1).Observe([singleSupport], [car]).Single().State == "empty" &&
            new ParkingOccupancy(1, 1).Observe([primary with { SupportPoints = singleSupport.SupportPoints }], [car]).Single().State == "occupied",
            "One saved support point preserves primary-only assignment until a complete auxiliary layout exists.");
        var contested = new ParkingOccupancy(1, 1).Observe([fallback, primary], [car]);
        check(contested[0].State == "empty" && contested[1].State == "occupied",
            "A clear primary owner takes precedence over a neighbouring spot's support points.");
        var mainWithAbsentSupport = primary with { SupportPoints = [new("p1", .8, .8), new("p2", .9, .9)] };
        check(new ParkingOccupancy(1, 1).Observe([mainWithAbsentSupport], [car]).Single().State == "occupied",
            "Absent support points never veto a clear primary assignment.");

        ParkingSpot neighbour = new("c", "C", .9, .4) { SupportPoints = fallback.SupportPoints };
        foreach (bool reverse in new[] { false, true })
        {
            ParkingSpot[] spots = reverse ? [neighbour, fallback] : [fallback, neighbour];
            check(new ParkingOccupancy(1, 1, 0).Observe(spots, [car, car]).All(s => s.State == "unknown"),
                "A tied auxiliary claim stays ambiguous in either order, including duplicate boxes.");
        }
        var weaker = neighbour with { SupportPoints = three.SupportPoints };
        foreach (bool reverse in new[] { false, true })
        {
            ParkingSpot[] spots = reverse ? [weaker, fallback] : [fallback, weaker];
            var result = new ParkingOccupancy(1, 1, 0).Observe(spots, [car, car with { X = .205 }]).ToDictionary(s => s.Id);
            check(result["a"].State == "occupied" && result["c"].State == "empty",
                "A strong support owner wins once; losing and duplicate claims cannot fill or make the runner-up ambiguous.");
        }

        // An unresolved primary tie can use support points, but it still has only one owner.
        var ambiguousMain = fallback with { X = .3, SupportPoints = [new("p1", .35, .35), new("p2", .45, .45)] };
        var rival = primary with { X = .5 };
        var resolved = new ParkingOccupancy(1, 1, 0).Observe([ambiguousMain, rival], [car]);
        check(resolved[0].State == "occupied" && resolved[1].State == "empty",
            "Support evidence resolves an ambiguous primary box and rejects the losing claim.");

        // Genuine tied ownership interrupts a streak and uses the existing deadline.
        DateTime start = new(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        var recovery = new ParkingOccupancy(2, 2, 3);
        recovery.Observe([fallback, neighbour], [car], start, null);
        var unknown = recovery.Observe([fallback, neighbour], [car], start.AddSeconds(3), null);
        check(unknown[0].AmbiguityExpired &&
            recovery.Observe([fallback, neighbour], [], start.AddSeconds(4), null)[0].State == "unknown" &&
            recovery.Observe([fallback, neighbour], [], start.AddSeconds(5), null)[0].State == "empty",
            "Real auxiliary competition expires and recovery requires a fresh complete confirmation streak.");
    }
}
