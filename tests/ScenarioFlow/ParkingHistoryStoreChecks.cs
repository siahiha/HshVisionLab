using HshDetectionEngin;
using Microsoft.Data.Sqlite;

internal static class ParkingHistoryStoreChecks
{
    private static void CheckPresence(ParkingHistoryStore store, Action<bool, string> check)
    {
        var start = new DateTime(2026, 1, 1, 23, 50, 0, DateTimeKind.Utc);
        void Record(string spot, string name, string state, int minute, string target = "vehicle")
        {
            var first = start.AddMinutes(minute);
            store.Apply(new("report", "Camera", spot, name, state, first, first.AddSeconds(minute % 7), null, target));
        }
        Record("a", "A", "empty", 0);
        Record("a", "A", "occupied", 1);
        Record("a", "Renamed", "empty", 21);
        Record("a", "Renamed", "occupied", 22);
        Record("b", "B", "occupied", 0);
        Record("b", "B", "empty", 2);
        Record("b", "B", "occupied", 3);
        Record("b", "B", "empty", 8);
        Record("a", "Renamed", "empty", 0, "person");
        Record("a", "Renamed", "occupied", 5, "person");
        Record("a", "Renamed", "empty", 7, "person");
        var page = store.ReadPresence("REPORT", limit: 1);
        check(page.NextOffset == 1 && page.Items.Single().SpotTotalMs == 300000 && page.TotalMs == 27 * 60000,
            "Presence totals span spots, target types and pages.");
        Record("a", "Renamed", "empty", 25);
        var window = store.ReadPresence("report", fromUtc: start.AddMinutes(10), untilUtc: start.AddMinutes(23));
        check(window.Items.Count == 2 && window.TotalMs == 12 * 60000 &&
            window.Items.All(row => row.SpotTotalMs == window.TotalMs) &&
            window.Items.Any(row => row.ArrivalUtc == start.AddMinutes(1) && row.DurationMs == 11 * 60000),
            "Durations clip to the selected interval while original arrival and departure remain intact.");
        var filtered = store.Read("report", fromUtc: start.AddMinutes(21), untilUtc: start.AddMinutes(22));
        check(filtered.Items.Single().FirstObservedAtUtc == start.AddMinutes(21),
            "Event filters include their lower boundary and exclude the following midnight.");
        check(store.ReadPresence("report", fromUtc: start.AddMinutes(25), untilUtc: start.AddDays(1)).Items.Count == 0,
            "A completed stay ending exactly at the start contributes no presence to the next range.");
        var rest = store.ReadPresence("report", 1, page.Through);
        check(rest.Items.Any(i => i.ArrivalUtc == null && i.DurationMs == null) &&
            rest.Items.Any(i => i.DepartureUtc == null && i.DurationMs == null) && rest.TotalMs == page.TotalMs,
            "Open or missing arrivals remain uncounted in the paged snapshot.");
        var refreshed = store.ReadPresence("report");
        var firstGroup = store.ReadPresenceGroups("report", through: page.Through, limit: 1);
        var secondGroup = store.ReadPresenceGroups("report", firstGroup.NextOffset!.Value, firstGroup.Through, limit: 1);
        check(firstGroup.Items.Single() is { SpotId: "b", TotalMs: 300000 } && secondGroup.NextOffset is null &&
            secondGroup.Items.Single() is { SpotId: "a", SpotName: "Renamed", TotalMs: 1320000 } &&
            firstGroup.TotalMs == page.TotalMs && secondGroup.TotalMs == page.TotalMs,
            "Each spot has one subtotal across monitoring types and its own place in group pagination.");
        var firstDetail = store.ReadPresence("report", through: page.Through, limit: 1, spotId: "a");
        var laterDetails = store.ReadPresence("report", firstDetail.NextOffset!.Value, page.Through, spotId: "a");
        var allDetails = firstDetail.Items.Concat(laterDetails.Items).ToArray();
        check(allDetails.All(r => r.SpotId == "a") && allDetails.Select(r => r.PeriodId).Distinct().Count() == allDetails.Length &&
            allDetails.Sum(r => r.DurationMs) == secondGroup.Items.Single().TotalMs && allDetails.Any(r => r.DepartureUtc is null),
            "Expanding and paging an older spot summary uses the same snapshot and includes unpaired periods.");
        var filteredGroups = store.ReadPresenceGroups("report", fromUtc: start.AddMinutes(10), untilUtc: start.AddMinutes(23));
        check(filteredGroups.Items.Single().TotalMs == window.TotalMs && filteredGroups.TotalMs == window.TotalMs,
            "The grouped report honors the selected interval and its clipped durations.");
        check(refreshed.TotalMs == 30 * 60000 && refreshed.Items.Any(i => i.SpotName == "Renamed" &&
            i.ArrivalUtc == start.AddMinutes(1) && i.DepartureUtc == start.AddMinutes(21) && i.SpotTotalMs == 23 * 60000),
            "Pair by period across midnight and renames, using first observations.");
        check(store.ReadPresence("report", 999).TotalMs == refreshed.TotalMs && store.ReadPresence("missing").TotalMs == 0,
            "Totals remain valid for empty report pages.");
    }

    private static void CheckMerge(ParkingHistoryStore store, Action<bool, string> check)
    {
        var start = new DateTime(2026, 2, 1, 23, 48, 0, DateTimeKind.Utc);
        void Record(int minute, string state, string spot = "a", string target = "vehicle")
        {
            var time = start.AddMinutes(minute);
            store.Apply(new("merge", "Merge", spot, spot, state, time, time, null, target));
        }
        Record(0, "empty");
        Record(1, "occupied"); Record(11, "empty");
        Record(14, "occupied"); Record(24, "empty");
        Record(29, "occupied"); Record(31, "empty");
        Record(40, "occupied"); Record(50, "empty");
        var gaps = new ParkingPresenceMerge(ParkingMergeMode.ShortEmpty, 5);
        var shortStays = new ParkingPresenceMerge(ParkingMergeMode.ShortOccupied, 5);
        var both = new ParkingPresenceMerge(ParkingMergeMode.Both, 5);
        var joined = store.ReadPresence("merge", merge: gaps);
        check(joined.Items.Count == 3 && joined.TotalMs == 35 * 60000 && joined.Items.Any(p =>
            p.ArrivalUtc == start.AddMinutes(1) && p.DepartureUtc == start.AddMinutes(24) && p.DurationMs == 23 * 60000),
            "A short vacancy bridges both stays, including its duration. A gap of exactly five minutes stays separate.");
        var reverse = store.ReadPresence("merge", merge: shortStays);
        check(reverse.Items.Count == 3 && reverse.TotalMs == 30 * 60000 && reverse.Items.All(p => p.DurationMs == 10 * 60000),
            "Short occupied excursions disappear from presence while genuine vacancies stay separate.");
        check(store.ReadPresence("merge", merge: both).TotalMs == 33 * 60000 &&
            store.ReadPresence("merge", merge: gaps with { Minutes = 3 }).Items.Count == 4 &&
            store.ReadPresence("merge").TotalMs == 32 * 60000, "Both directions and the configurable strict threshold affect the report only.");
        var clipped = store.ReadPresenceGroups("merge", fromUtc: start.AddMinutes(12), untilUtc: start.AddMinutes(14), merge: gaps);
        check(clipped.Items.Single().TotalMs == 2 * 60000 && clipped.TotalMs == 2 * 60000,
            "The merged gap crossing midnight counts inside the selected dates even if neither transition is inside.");
        Record(0, "empty", target: "person"); Record(14, "occupied", target: "person"); Record(19, "empty", target: "person");
        Record(0, "empty", "b"); Record(11, "occupied", "b"); Record(14, "empty", "b");
        var groups = store.ReadPresenceGroups("merge", merge: both, limit: 1);
        check(groups.Items.Single().TotalMs == 38 * 60000 && groups.TotalMs == 38 * 60000,
            "An exactly five-minute stay survives. Different spots and target types never bridge.");
        var first = store.ReadPresence("merge", limit: 1, spotId: "a", through: groups.Through, merge: both);
        Record(53, "occupied");
        var rest = store.ReadPresence("merge", offset: first.NextOffset!.Value, through: groups.Through, spotId: "a", merge: both);
        check(first.Items.Concat(rest.Items).Sum(p => p.DurationMs) == groups.TotalMs &&
            store.ReadPresence("merge", merge: gaps).Items.Any(p => p.ArrivalUtc == start.AddMinutes(40) && p.DepartureUtc is null && p.DurationMs is null),
            "Details use the same snapshot as totals, and merging into an ongoing stay preserves the missing departure.");
        Record(0, "empty", "chain"); Record(1, "occupied", "chain"); Record(11, "empty", "chain");
        Record(13, "occupied", "chain"); Record(15, "empty", "chain"); Record(17, "occupied", "chain"); Record(27, "empty", "chain");
        check(store.ReadPresence("merge", spotId: "chain", merge: both).Items.Single() is { DurationMs: 1560000 },
            "Successive short excursions in both directions preserve the preceding stable state.");
    }

    public static void Run(Action<bool, string> check, string root)
    {
        string db = Path.Combine(root, "events.db");
        string photos = Path.Combine(root, "photos");
        Directory.CreateDirectory(root);
        using (var legacy = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = db }.ToString()))
        {
            legacy.Open();
            using var seed = legacy.CreateCommand();
            seed.CommandText = """
                CREATE TABLE parking_spot_checkpoints(camera_id TEXT COLLATE NOCASE,spot_id TEXT,state TEXT,confirmed_at_utc TEXT,
                    period_id TEXT,photo_path TEXT,PRIMARY KEY(camera_id,spot_id));
                INSERT INTO parking_spot_checkpoints VALUES('legacy','s','occupied','2026-01-01T00:00:00.0000000Z','p',NULL);
                CREATE TABLE parking_spot_events(sequence INTEGER PRIMARY KEY AUTOINCREMENT,id TEXT UNIQUE,camera_id TEXT COLLATE NOCASE,
                    camera_name TEXT,spot_id TEXT,spot_name TEXT,state TEXT,first_observed_at_utc TEXT,confirmed_at_utc TEXT,period_id TEXT,photo_path TEXT);
                INSERT INTO parking_spot_events VALUES(7,'e','legacy','C','s','S','occupied','2026-01-01T00:00:00.0000000Z',
                    '2026-01-01T00:00:00.0000000Z','p',NULL);
                """;
            seed.ExecuteNonQuery();
        }
        var store = new ParkingHistoryStore(db, photos);
        CheckPresence(store, check);
        CheckMerge(store, check);
        var old = new ParkingCamera { Id = "legacy", Spots = [new("s", "S", .5, .5)] };
        var person = old with { TargetType = ParkingTarget.Person };
        check(store.ReadInitialSample(old).Spots.Single().State == "occupied" && store.ReadInitialSample(person).Status == "unknown" &&
            store.Read(old.Id).Items.Single() is { Sequence: 7, TargetType: ParkingTarget.Vehicle, PeriodId: "p" },
            "Migration must restore old events and checkpoints as vehicles only.");
        var start = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        var baseline = new ParkingHistoryObservation("north", "North", "a", "A", "empty", start, start, null);
        byte[] crop = [0xff, 0xd8, 41, 0xff, 0xd9];
        var entered = baseline with { State = "occupied", FirstObservedAtUtc = start.AddSeconds(5),
            ConfirmedAtUtc = start.AddSeconds(15), VehicleJpeg = crop };
        var left = baseline with { CameraName = "Renamed", SpotName = "A1", FirstObservedAtUtc = start.AddMinutes(2),
            ConfirmedAtUtc = start.AddMinutes(2).AddSeconds(5) };

        var arrived = entered with { CameraId = old.Id, SpotId = "s", TargetType = ParkingTarget.Person, VehicleJpeg = null };
        store.Apply(arrived);
        check(store.Read(old.Id).Items.Count == 1, "A new target type establishes its own baseline without an invented transition.");
        store.Apply(left with { CameraId = old.Id, SpotId = "s", TargetType = ParkingTarget.Person });
        check(store.Read(old.Id).Items.First() is { TargetType: ParkingTarget.Person, State: "empty" } departure && departure.PeriodId != "p" &&
            store.ReadInitialSample(old).Spots.Single().State == "occupied" && store.ReadInitialSample(person).Spots.Single().State == "empty",
            "Switching back must restore each target's own checkpoint, period and history.");

        store.Apply(baseline);
        check(store.Read("north").Items.Count == 0, "Establishing a first state must not invent an arrival or departure.");
        Parallel.For(0, 4, _ => store.Apply(entered));
        var reopened = new ParkingHistoryStore(db, photos);
        reopened.Apply(entered with { ConfirmedAtUtc = start.AddMinutes(1) });
        reopened.Apply(baseline with { ConfirmedAtUtc = start.AddSeconds(50) });
        check(reopened.Read("north").Items.Count == 1, "Retries, recovery, and out-of-order observations must preserve one entry.");
        reopened.Apply(left);
        var page = reopened.Read("NORTH", limit: 1);
        var exit = page.Items.Single();
        var older = reopened.Read("north", page.NextBefore, 1);
        var entry = older.Items.Single();
        check(page.NextBefore == exit.Sequence && older.NextBefore is null && exit.Sequence > entry.Sequence &&
            reopened.Read("other").Items.Count == 0, "Camera history must page backwards without skipping or duplicating events.");
        check(entry is { State: "occupied", CameraName: "North", SpotName: "A", HasPhoto: true } &&
            exit is { State: "empty", CameraName: "Renamed", SpotName: "A1", HasPhoto: true } &&
            exit.PeriodId == entry.PeriodId && entry.FirstObservedAtUtc == entered.FirstObservedAtUtc &&
            entry.ConfirmedAtUtc == entered.ConfirmedAtUtc && exit.ConfirmedAtUtc == left.ConfirmedAtUtc,
            "The pair must preserve event times, the names at each observation and a common parking period.");
        check(ReadPhoto(reopened, entry.Id).SequenceEqual(crop) && ReadPhoto(reopened, exit.Id).SequenceEqual(crop) &&
            Directory.EnumerateFiles(photos).Count() == 1, "An entry and exit must share one physical JPEG.");

        var other = baseline with { SpotId = "b", SpotName = "B", State = "occupied", VehicleJpeg = crop };
        reopened.Apply(other);
        check(reopened.Read("north").Items.Count == 2, "An occupied baseline gets no fabricated entry.");
        var camera = new ParkingCamera { Id = "NORTH", Spots = [
            new("b", "Renamed B", .1, .2), new("new", "New", .3, .4), new("a", "A1", .5, .6)] };
        int reads = 0;
        using (var sampler = new ParkingSampler(() => [camera], _ => null, () => false,
            recordHistory: _ => throw new InvalidOperationException("Displaying checkpoints must not write history."),
            readCheckpoints: id => { Interlocked.Increment(ref reads); return reopened.ReadCheckpoints(id); }))
        {
            var sample = sampler.GetSample(camera);
            check(sample.Status == "restored" && sample.FrameId == 0 && sample.Boxes.Count == 0 &&
                sample.Jpeg is null && sample.CapturedAtUtc is null && sample.LastSuccessUtc is null,
                "The first sample must be available before capture with no invented frame or capture time.");
            check(sample.Spots.SequenceEqual(new ParkingSpotState[] {
                new("b", "occupied") { SavedAtUtc = other.ConfirmedAtUtc }, new("new", "unknown"),
                new("a", "empty") { SavedAtUtc = left.ConfirmedAtUtc } }),
                "Restore current spots by stable IDs, including a baseline without an entry, and leave new spots unknown.");
            Parallel.For(0, 20, _ => sampler.GetSample(camera));
            check(reads == 1, "Opening or polling multiple viewers must not query checkpoints repeatedly.");
            var foreign = sampler.GetSample(camera with { Id = "elsewhere" });
            check(foreign.Status == "unknown" && foreign.Spots.All(s => s.State == "unknown" && s.SavedAtUtc is null),
                "Spot IDs from another camera must not supply initial colors.");
        }
        reopened.Apply(other with { State = "empty", ConfirmedAtUtc = start.AddSeconds(10), VehicleJpeg = null });
        var observedExit = reopened.Read("north").Items.First();
        check(observedExit.SpotId == "b" && observedExit.State == "empty" && observedExit.PeriodId != entry.PeriodId &&
            ReadPhoto(reopened, observedExit.Id).SequenceEqual(crop), "A later exit from an occupied baseline must keep that vehicle crop.");
        var next = entered with { FirstObservedAtUtc = start.AddMinutes(5), ConfirmedAtUtc = start.AddMinutes(6) };
        reopened.Apply(next);
        check(reopened.Read("north").Items.First().PeriodId != entry.PeriodId, "A later stay in the same spot requires its own period.");

        string retryDb = Path.Combine(root, "retry.db"), retryPhotos = Path.Combine(root, "retryPhotos");
        var retry = new ParkingHistoryStore(retryDb, retryPhotos);
        retry.Apply(baseline);
        File.WriteAllText(retryPhotos, "This test file makes the media directory temporarily unavailable.");
        retry.Apply(entered);
        retry.Apply(left);
        var outage = retry.Read("north").Items;
        check(outage.Count == 2 && outage.All(item => ReadPhoto(retry, item.Id).SequenceEqual(crop)),
            "An unavailable media volume must not block later transitions or reading the durably staged crop.");
        File.Delete(retryPhotos);
        var recovered = new ParkingHistoryStore(retryDb, retryPhotos);
        recovered.Apply(entered);
        var persisted = recovered.Read("north").Items;
        check(persisted.Count == 2 && persisted.All(item => ReadPhoto(recovered, item.Id).SequenceEqual(crop)) &&
            Directory.EnumerateFiles(retryPhotos).Count() == 1, "Restart must recover a pending crop without duplicating a record.");
        using var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = retryDb }.ToString());
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT COUNT(*) FROM parking_pending_photos";
        check((long)command.ExecuteScalar()! == 0, "Published photos should have no duplicate image in the database.");
        CheckAmbiguityHistory(check, root);
        CheckRejectedEdgeHistory(check, root);
    }

    private static void CheckAmbiguityHistory(Action<bool, string> check, string root)
    {
        var store = new ParkingHistoryStore(Path.Combine(root, "ambiguity.db"), Path.Combine(root, "ambiguity-photos"));
        var tracker = new ParkingOccupancy(1, 1, 10);
        DateTime start = new(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        ParkingSpot[] spots = [new("a", "A", .4, .5), new("b", "B", .6, .5)];
        ParkingBox car = new(.35, .4, .1, .2, 2, .9f), shared = new(.3, .4, .4, .2, 2, .9f);
        byte[] photo = [0xff, 0xd8, 0xff, 0xd9];
        IReadOnlyList<ParkingSpotState> Sample(int second, params ParkingBox[] boxes) =>
            tracker.Observe(spots, boxes, start.AddSeconds(second), (spot, state, first, box) =>
                store.Apply(new("ambiguous", "Camera", spot.Id, spot.Name, state, first,
                    start.AddSeconds(second), box is null ? null : photo)));
        Sample(0);
        Sample(1, car);
        Sample(2, shared);
        check(Sample(12, shared).All(s => s is { State: "unknown", AmbiguityExpired: true }) &&
            store.Read("ambiguous").Items.Count == 1,
            "Expired ambiguity makes both spots unknown without adding a database arrival or departure.");
        Sample(13, car);
        check(store.Read("ambiguous").Items.Count == 1,
            "Recovery of a parked vehicle does not create another history entry.");
        Sample(14);
        var events = store.Read("ambiguous").Items;
        check(events.Count == 2 && events[0].State == "empty" && events[0].FirstObservedAtUtc == start.AddSeconds(14) &&
            events[0].PeriodId == events[1].PeriodId && ReadPhoto(store, events[0].Id).SequenceEqual(photo),
            "A clear departure after ambiguity closes the existing parking period with its original photo.");
    }

    private static void CheckRejectedEdgeHistory(Action<bool, string> check, string root)
    {
        var store = new ParkingHistoryStore(Path.Combine(root, "edge-rejection.db"), Path.Combine(root, "edge-rejection-photos"));
        var tracker = new ParkingOccupancy(1, 2, 30);
        DateTime start = new(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        ParkingSpot[] points = [new("owner", "Owner", 26d / 98, 75d / 156), new("edge", "Edge", 59d / 98, 17d / 156)];
        ParkingBox box = new(8d / 98, 10d / 156, 78d / 98, 126d / 156, 0, .9f);
        ParkingBox edgeOnly = new(54d / 98, 12d / 156, 10d / 98, 10d / 156, 0, .9f);
        byte[] edgePhoto = [0xff, 0xd8, 1, 0xff, 0xd9], ownerPhoto = [0xff, 0xd8, 2, 0xff, 0xd9];
        IReadOnlyList<ParkingSpotState> Sample(int second, params ParkingBox[] boxes) =>
            tracker.Observe(points, boxes, start.AddSeconds(second), (spot, state, first, evidence) =>
                store.Apply(new("edge-rejection", "Camera", spot.Id, spot.Name, state, first, start.AddSeconds(second),
                    evidence is null ? null : evidence == edgeOnly ? edgePhoto : ownerPhoto, ParkingTarget.Person)));
        Sample(0); Sample(1);
        Sample(2, edgeOnly);
        Sample(4, box);
        check(store.Read("edge-rejection").Items.Count == 2,
            "A first rejected edge observation does not prematurely record a departure.");
        var result = Sample(5, box);
        var events = store.Read("edge-rejection").Items;
        var arrival = events.Single(item => item.SpotId == "edge" && item.State == "occupied");
        var departure = events.Single(item => item.SpotId == "edge" && item.State == "empty");
        check(result[1] is { State: "empty", AmbiguityExpired: false } && events.Count == 3 &&
            departure.FirstObservedAtUtc == start.AddSeconds(4) && departure.ConfirmedAtUtc == start.AddSeconds(5) &&
            departure.PeriodId == arrival.PeriodId && ReadPhoto(store, departure.Id).SequenceEqual(edgePhoto),
            "Confirmed edge rejection records absence with the original period and photo, from the first clear rejection.");
        check(Sample(36, box)[1].State == "empty" && store.Read("edge-rejection").Items.Count == 3,
            "Continued edge rejection stays absent beyond the ambiguity timeout without duplicate history.");
    }

    private static byte[] ReadPhoto(ParkingHistoryStore store, string eventId)
    {
        using var stream = store.OpenPhoto(eventId);
        if (stream is null) return [];
        using var buffer = new MemoryStream();
        stream.CopyTo(buffer);
        return buffer.ToArray();
    }
}
