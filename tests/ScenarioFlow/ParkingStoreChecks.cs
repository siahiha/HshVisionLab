using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using HshDetectionEngin;
using HshDetectionService;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

internal static class ParkingStoreChecks
{
    public static async Task Run(Action<bool, string> check, string root)
    {
        var paths = new ServicePaths(root);
        var settings = new ServiceSettingsStore(paths);
        const string model = "yolox_nano.onnx";
        const string privateSource = "https://example.invalid/synthetic-source";
        string legacyFile = Path.Combine(root, "legacy-parking.json");
        File.WriteAllText(legacyFile, """[{"id":"legacy","name":"Legacy","sourceKind":"shared","sharedCameraId":"shared-test","revision":4}]""");
        check(new ParkingStore(legacyFile).Find("legacy") is { TargetType: ParkingTarget.Vehicle, OccupiedConfirmations: 3, EmptyConfirmations: 2, Revision: 4 },
            "An existing camera without confirmation settings must receive the two defaults.");
        check(new ParkingStore(legacyFile).Find("legacy")?.ShowVehicleBoxes == true,
            "Existing parking files without a visibility preference must keep the original vehicle boxes.");
        check(new ParkingStore(legacyFile).Find("legacy") is { Enabled: true, CameraCode: "", ReconnectDelaySec: 3 },
            "Legacy parking cameras retain the management defaults for connection properties.");
        check(new ParkingStore(legacyFile).Find("legacy")?.AmbiguityTimeoutSeconds == 30,
            "Legacy cameras receive the shared thirty-second ambiguity timeout.");
        check(new ParkingStore(legacyFile).Find("legacy")?.InputSize == 0,
            "Legacy cameras retain the native model input size.");
        var store = new ParkingStore(paths.ParkingSettingsPath, id => id == "shared-test", name => name == model,
            (name, size) => name == model && size is 416 or 640 or 960);
        var draft = new ParkingCamera
        {
            Id = "south-a", Name = " South ", SourceKind = "snapshot", SourceUrl = privateSource, Model = model, InputSize = 960,
            OccupiedConfirmations = 6, EmptyConfirmations = 1, AmbiguityTimeoutSeconds = 12, Spots = [new("near", " A1 ", 0, 1)]
        };
        var camera = store.Create(draft);
        check(camera.Id.Length > 0 && camera.Name == "South" && camera.Spots[0] == new ParkingSpot("near", "A1", 0, 1),
            "The saved parking camera must keep a stable ID and normalized ground points.");
        var savedDraft = camera with { Name = "", SourceUrl = null };
        check(store.PreparePreview(savedDraft with { InputSize = 640 }).InputSize == 640 && store.Find(camera.Id)?.InputSize == 960,
            "Previewing another input size must not change the stored size.");
        Reject(() => store.PreparePreview(savedDraft with { InputSize = 1280 }), "invalid_input_size");
        Reject(() => store.Update(camera.Id, camera with { InputSize = -1 }), "invalid_input_size");
        check(new ParkingStore(paths.ParkingSettingsPath).Find(camera.Id)?.InputSize == 960,
            "The selected input size survives reloading storage.");
        Reject(() => store.Create(draft with { Id = "SOUTH-A" }), "duplicate_camera_id");
        check(ReferenceEquals(store.Find("SOUTH-A"), camera), "Camera IDs must match the runtime's case-insensitive lookup.");
        check(store.PreparePreview(savedDraft).SourceUrl == privateSource && store.Find(camera.Id)?.Name == "South",
            "A frozen draft preview must resolve the saved source without modifying the saved camera.");
        Reject(() => store.PreparePreview(savedDraft with { SourceKind = "rtsp" }), "invalid_source");
        Reject(() => store.Update(camera.Id, camera with { TargetType = "chair" }), "invalid_target_type");
        check(store.PreparePreview(savedDraft with { TargetType = ParkingTarget.Person }).TargetType == ParkingTarget.Person &&
            store.Find(camera.Id)?.TargetType == ParkingTarget.Vehicle, "A human preview must not change a saved vehicle configuration.");
        Reject(() => store.Update(camera.Id, camera with { Spots = [new("a", "One", -1, 0)] }), "invalid_spot");
        Reject(() => store.Update(camera.Id, camera with { Spots = [new("a", "One", 0, 0), new("b", "one", 1, 1)] }), "duplicate_spot");
        Reject(() => store.Update(camera.Id, camera with { Model = "color.onnx" }), "model_unavailable");
        Reject(() => store.Update(camera.Id, camera with { OccupiedConfirmations = 0 }), "invalid_occupied_confirmations");
        Reject(() => store.Update(camera.Id, camera with { EmptyConfirmations = -1 }), "invalid_empty_confirmations");
        Reject(() => store.Update(camera.Id, camera with { AmbiguityTimeoutSeconds = -1 }), "invalid_ambiguity_timeout");
        Reject(() => store.Update(camera.Id, camera with { AmbiguityTimeoutSeconds = 3601 }), "invalid_ambiguity_timeout");
        check(store.PreparePreview(camera with { AmbiguityTimeoutSeconds = 0 }).AmbiguityTimeoutSeconds == 0 &&
            store.PreparePreview(camera with { AmbiguityTimeoutSeconds = 3600 }).AmbiguityTimeoutSeconds == 3600,
            "The ambiguity timeout accepts immediate expiry and the maximum one-hour bound.");
        Reject(() => store.Update(camera.Id, camera with { SourceKind = "shared", SharedCameraId = "missing" }), "shared_camera_not_found");
        string usbId = "usb:" + new string('A', 64);
        var usbDraft = new ParkingCamera { Id = "usb-test", Name = "USB", CameraCode = " E-2 ", Enabled = false,
            ReconnectDelaySec = 11, SourceKind = "usb", SourceUrl = usbId, Model = "", InputSize = 640, AmbiguityTimeoutSeconds = 17 };
        check(store.PrepareSourceTest(usbDraft with { Name = "", Model = "missing.onnx", Spots = [new("x", "", -1, 0)] }).SourceUrl == usbId &&
            store.PrepareSourceTest(usbDraft with { SourceUrl = "1" }).SourceUrl == "1",
            "A camera-only test accepts stable or numeric USB IDs independently of parking processing.");
        Reject(() => store.PrepareSourceTest(usbDraft with { SourceUrl = privateSource }), "invalid_source");
        Reject(() => store.PrepareSourceTest(usbDraft with { SourceUrl = "usb:invalid" }), "invalid_source");
        Reject(() => store.Create(usbDraft with { ReconnectDelaySec = 0 }), "invalid_reconnect_delay");
        Reject(() => store.Create(usbDraft with { ReconnectDelaySec = 121 }), "invalid_reconnect_delay");
        Reject(() => store.Create(usbDraft with { Model = "missing.onnx" }), "model_unavailable");
        Reject(() => store.Create(usbDraft with { Spots = [new("x", "A", .5, .5)] }), "model_unavailable");

        int accepted = 0, conflicted = 0;
        Parallel.For(0, 4, i =>
        {
            try
            {
                store.Update(camera.Id, camera with { Name = $"South {i}", SourceUrl = null });
                Interlocked.Increment(ref accepted);
            }
            catch (ParkingSettingsException error) when (error.Code == "parking_conflict")
            { Interlocked.Increment(ref conflicted); }
        });
        check(accepted == 1 && conflicted == 3, "Exactly one competing edit of the same revision should succeed.");
        var saved = new ParkingStore(paths.ParkingSettingsPath).Find(camera.Id);
        check(saved is { Revision: 2, SourceUrl: privateSource, OccupiedConfirmations: 6, EmptyConfirmations: 1, AmbiguityTimeoutSeconds: 12 } &&
            saved.Spots.Single() == camera.Spots[0], "A restart must restore edits, confirmation counts, source and spot coordinates.");
        Reject(() => store.Delete(camera.Id, 1), "parking_conflict");

        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { Args = [], ContentRootPath = root });
        builder.Logging.ClearProviders();
        builder.WebHost.ConfigureKestrel(server => server.Listen(IPAddress.Loopback, 0));
        builder.Services.AddSingleton(store);
        builder.Services.AddSingleton(settings);
        var history = new ParkingHistoryStore(paths.EventDatabasePath, Path.Combine(paths.MediaDirectory, "parking"));
        builder.Services.AddSingleton(history);
        // Configuration requests must not initialize a decoder or inference service.
        builder.Services.AddSingleton<ParkingMonitor>(_ => throw new InvalidOperationException("Unexpected sampler access."));
        await using var app = builder.Build();
        ParkingApi.Map(app);
        await app.StartAsync();
        try
        {
            string address = app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.Single();
            using var http = new HttpClient { BaseAddress = new Uri(address) };
            const string route = "/api/v1/parking/cameras";
            using (var invalidDiscovery = await http.PostAsJsonAsync("/api/v1/parking/discover",
                new ParkingDiscoveryRequest(camera, new("", 1, 10))))
                check(invalidDiscovery.StatusCode == HttpStatusCode.BadRequest &&
                    (await invalidDiscovery.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("code").GetString() == "invalid_discovery_options",
                    "Invalid discovery inputs are rejected without initializing a camera or persisting a draft.");
            using (var staleDiscovery = await http.PostAsJsonAsync("/api/v1/parking/discover",
                new ParkingDiscoveryRequest(camera with { Revision = 9999 }, new())))
                check(staleDiscovery.StatusCode == HttpStatusCode.Conflict,
                    "Discovery checks the saved camera revision before touching the sampler.");
            using (var invalidLiveDiscovery = await http.PostAsJsonAsync("/api/v1/parking/discover/live",
                new ParkingDiscoveryRequest(camera, new("", 1, 10))))
                check(invalidLiveDiscovery.StatusCode == HttpStatusCode.BadRequest,
                    "Invalid live discovery requests are rejected before camera or stream initialization.");
            using (var staleLiveDiscovery = await http.PostAsJsonAsync("/api/v1/parking/discover/live",
                new ParkingDiscoveryRequest(camera with { Revision = 9999 }, new())))
                check(staleLiveDiscovery.StatusCode == HttpStatusCode.Conflict,
                    "Live discovery validates the saved revision before opening its source lease.");
            using (var created = await http.PostAsJsonAsync(route, usbDraft))
            {
                var usb = await created.Content.ReadFromJsonAsync<ParkingCamera>();
                check(created.IsSuccessStatusCode && usb is { CameraCode: "E-2", Enabled: false, ReconnectDelaySec: 11,
                    SourceKind: "usb", Model: "", AmbiguityTimeoutSeconds: 17 } && usb.SourceUrl == usbId && usb.Spots.Length == 0,
                    "USB registration round-trips the editable device and independent camera properties without a model.");
                using var legacyUpdate = await http.PutAsJsonAsync(route + "/usb-test", new
                {
                    revision = usb!.Revision, name = "USB edited", sourceKind = "usb", model = ""
                });
                var changed = new ParkingStore(paths.ParkingSettingsPath).Find("usb-test");
                check(legacyUpdate.IsSuccessStatusCode && changed is { Name: "USB edited", Enabled: false,
                    ReconnectDelaySec: 11, CameraCode: "E-2", InputSize: 640, AmbiguityTimeoutSeconds: 17 } && changed.SourceUrl == usbId,
                    "Processing-only updates from older clients preserve connection properties and the source.");
                using var removed = await http.DeleteAsync(route + "/usb-test?revision=" + changed!.Revision);
                check(removed.IsSuccessStatusCode, "An independent USB camera can be removed.");
            }
            string checkpoints = $"{route}/{camera.Id}/checkpoints?revision=2";
            var beforeHistory = await http.GetFromJsonAsync<ParkingSample>(checkpoints);
            check(beforeHistory?.Spots.Single().State == "unknown", "Opening an unobserved camera must return unknown without starting the sampler.");
            var confirmed = DateTime.UtcNow.AddMinutes(-3);
            var previous = new ParkingHistoryObservation(camera.Id, camera.Name, "near", "A1", "empty", confirmed, confirmed, null);
            history.Apply(previous);
            history.Apply(previous with { SpotId = "removed" });
            using var opened = await http.GetAsync(checkpoints);
            var opening = await opened.Content.ReadFromJsonAsync<ParkingSample>();
            check(opening is { Status: "restored", CapturedAtUtc: null, Jpeg: null } &&
                opening.Spots.Single() == new ParkingSpotState("near", "empty") { SavedAtUtc = confirmed } &&
                opened.Headers.CacheControl?.NoStore == true, "Each camera selection must read its current saved spots directly from SQLite.");
            var unavailable = new ParkingSample(null, null, "unavailable", [], [new("near", "unknown")], null);
            var waiting = unavailable.WithPendingCheckpoints(opening);
            var fresh = new ParkingSample(confirmed.AddMinutes(1), confirmed.AddMinutes(1), "ok", [], [new("near", "occupied")], null);
            check(waiting.Spots.Single().SavedAtUtc == confirmed && fresh.WithPendingCheckpoints(waiting).Spots.Single().SavedAtUtc is null &&
                unavailable.WithPendingCheckpoints(fresh).Spots.Single().State == "unknown",
                "A saved value survives initial unavailable polls until a fresh confirmation in this view.");
            var expired = unavailable with { Spots = [new("near", "unknown") { AmbiguityExpired = true }] };
            check(expired.WithPendingCheckpoints(waiting).Spots.Single() is { State: "unknown", SavedAtUtc: null, AmbiguityExpired: true },
                "An expired ambiguity cannot resurrect a saved checkpoint while waiting for fresh confirmation.");
            using var wrongRevision = await http.GetAsync($"{route}/{camera.Id}/checkpoints?revision=1");
            using var wrongCamera = await http.GetAsync($"{route}/absent/checkpoints");
            check(wrongRevision.StatusCode == HttpStatusCode.Conflict && wrongCamera.StatusCode == HttpStatusCode.NotFound,
                "Initial displays must respect the selected camera and revision.");
            using var unknownLive = await http.GetAsync($"{route}/unknown/live?revision=1");
            using var staleLive = await http.GetAsync($"{route}/{camera.Id}/live?revision=1");
            check(unknownLive.StatusCode == HttpStatusCode.NotFound && staleLive.StatusCode == HttpStatusCode.Conflict,
                "Unknown and stale live views must be rejected before starting a capture.");
            using var response = await http.GetAsync(route);
            string body = await response.Content.ReadAsStringAsync();
            using var payload = JsonDocument.Parse(body);
            var first = payload.RootElement[0];
            check(response.IsSuccessStatusCode && !body.Contains(privateSource, StringComparison.Ordinal) &&
                first.GetProperty("sourceUrl").ValueKind == JsonValueKind.Null && first.GetProperty("hasSourceUrl").GetBoolean(),
                "Camera listing should advertise a saved source without exposing its address.");
            check(first.GetProperty("occupiedConfirmations").GetInt32() == 6 && first.GetProperty("emptyConfirmations").GetInt32() == 1,
                "The camera list must publish both independent confirmation counts.");
            check(first.GetProperty("ambiguityTimeoutSeconds").GetInt32() == 12,
                "The API publishes the camera's one shared ambiguity timeout.");
            check(first.GetProperty("inputSize").GetInt32() == 960,
                "The API publishes the selected processing input size.");
            using (var invalid = await http.PutAsJsonAsync($"{route}/{camera.Id}", saved! with { AmbiguityTimeoutSeconds = 3601 }))
                check(invalid.StatusCode == HttpStatusCode.BadRequest && store.Find(camera.Id)?.Revision == 2,
                    "Invalid ambiguity settings are rejected by the API without modifying storage.");
            check(first.GetProperty("showVehicleBoxes").GetBoolean(), "The camera list must report the default visibility.");
            using var updated = await http.PutAsJsonAsync($"{route}/{camera.Id}", saved! with { SourceUrl = null, EmptyConfirmations = int.MaxValue, ShowVehicleBoxes = false, AmbiguityTimeoutSeconds = 0 });
            check(updated.IsSuccessStatusCode && !(await updated.Content.ReadAsStringAsync()).Contains(privateSource, StringComparison.Ordinal),
                "Updating a redacted parking camera must keep its source private.");
            var edited = await updated.Content.ReadFromJsonAsync<ParkingCamera>();
            check(edited?.AmbiguityTimeoutSeconds == 0 && new ParkingStore(paths.ParkingSettingsPath).Find(camera.Id)?.AmbiguityTimeoutSeconds == 0,
                "An explicit zero ambiguity timeout survives an API edit and restart.");
            check(edited?.ShowVehicleBoxes == false && new ParkingStore(paths.ParkingSettingsPath).Find(camera.Id)?.ShowVehicleBoxes == false,
                "The per-camera disabled overlay must survive an API edit and reloading the configuration.");
            check(edited is { OccupiedConfirmations: 6, EmptyConfirmations: int.MaxValue } &&
                new ParkingStore(paths.ParkingSettingsPath).Find(camera.Id) is { OccupiedConfirmations: 6, EmptyConfirmations: int.MaxValue },
                "Changing only the empty confirmation count must preserve the occupied count in the response and on disk.");
            using var stale = await http.DeleteAsync($"{route}/{camera.Id}?revision=2");
            check(stale.StatusCode == HttpStatusCode.Conflict && store.Find(camera.Id) is not null,
                "A stale web deletion must return a conflict and leave the camera intact.");
            using var deleted = await http.DeleteAsync($"{route}/{camera.Id}?revision=3");
            check(deleted.StatusCode == HttpStatusCode.NoContent && new ParkingStore(paths.ParkingSettingsPath).Cameras.Count == 0,
                "Confirmed deletion must remove the parking configuration from storage.");
            await CheckSupportPoints(check, http, store, paths.ParkingSettingsPath);
            var now = DateTime.UtcNow;
            var baseline = new ParkingHistoryObservation(camera.Id, camera.Name, "near", "A1", "empty", now, now, null);
            byte[] crop = [0xff, 0xd8, 0xff, 0xd9];
            history.Apply(baseline);
            history.Apply(baseline with { State = "occupied", FirstObservedAtUtc = now.AddSeconds(1),
                ConfirmedAtUtc = now.AddSeconds(3), VehicleJpeg = crop });
            using var historyResponse = await http.GetAsync($"{route}/{camera.Id}/history?limit=1");
            var page = await historyResponse.Content.ReadFromJsonAsync<ParkingHistoryPage>();
            var entry = page!.Items.Single();
            history.Apply(baseline with { FirstObservedAtUtc = now.AddMinutes(2), ConfirmedAtUtc = now.AddMinutes(3) });
            var presence = await http.GetFromJsonAsync<ParkingPresencePage>($"{route}/{camera.Id}/presence?limit=1");
            check(presence?.Items.Single() is { DurationMs: 119000, SpotTotalMs: 119000 } && presence.TotalMs == 119000,
                "The presence endpoint returns paired durations and report totals for the requested camera.");
            var mergePath = $"{route}/{camera.Id}/presence";
            var removedShortStay = await http.GetFromJsonAsync<ParkingPresenceGroupPage>(mergePath + "/groups?mergeMode=ShortOccupied");
            var keptStay = await http.GetFromJsonAsync<ParkingPresencePage>(mergePath + "?spotId=near&mergeMode=Both&mergeMinutes=1");
            using var invalidMerge = await http.GetAsync(mergePath + "/groups?mergeMode=Both&mergeMinutes=-1");
            check(removedShortStay is { TotalMs: 0, Items.Count: 0 } && keptStay?.Items.Single().DurationMs == 119000 &&
                invalidMerge.StatusCode == HttpStatusCode.BadRequest, "Both presence endpoints bind and validate the selected merge mode and minutes.");
            check(entry.CameraId == camera.Id && entry.State == "occupied" && entry.HasPhoto &&
                historyResponse.Headers.CacheControl?.NoStore == true, "Historical camera records must remain available after camera deletion.");
            using var photo = await http.GetAsync($"/api/v1/parking/history/{entry.Id}/photo");
            check(photo.IsSuccessStatusCode && photo.Content.Headers.ContentType?.MediaType == "image/jpeg" &&
                crop.SequenceEqual(await photo.Content.ReadAsByteArrayAsync()), "History photo endpoint must serve only the stored event crop.");
            using var missing = await http.GetAsync("/api/v1/parking/history/missing/photo");
            check(missing.StatusCode == HttpStatusCode.NotFound, "An absent event must not resolve a parking photo.");
        }
        finally { await app.StopAsync(); }

        await ParkingUsbFrameChecks.Run(check, usbId);

        void Reject(Action action, string expected)
        {
            try { action(); }
            catch (ParkingSettingsException error)
            {
                check(error.Code == expected, $"Unexpected error for parking validation: {expected}.");
                return;
            }
            check(false, $"Invalid parking operation was accepted: {expected}.");
        }
    }

    private static async Task CheckSupportPoints(Action<bool, string> check, HttpClient http, ParkingStore store, string path)
    {
        const string route = "/api/v1/parking/cameras";
        ParkingSupportPoint[] points = [new("p1", .35, .35), new("p2", .45, .45)];
        ParkingSpot spot = new("a", "A", .1, .4) { SupportPoints = points };
        var draft = new ParkingCamera { Id = "support-test", Name = "Support test", SharedCameraId = "shared-test", Spots = [spot] };
        using var created = await http.PostAsJsonAsync(route, draft);
        var camera = await created.Content.ReadFromJsonAsync<ParkingCamera>();
        check(created.IsSuccessStatusCode && camera?.Spots.Single().SupportPoints?.SequenceEqual(points) == true &&
            new ParkingStore(path).Find(draft.Id)?.Spots.Single().SupportPoints?.SequenceEqual(points) == true,
            "Support points round-trip through the API and survive a storage restart.");
        using var legacy = await http.PutAsJsonAsync(route + "/" + draft.Id, new
        {
            revision = camera!.Revision, name = camera.Name, sharedCameraId = "shared-test",
            spots = new[] { new { id = "a", name = "A renamed", x = .15, y = .4 } }
        });
        var retained = store.Find(draft.Id)!;
        check(legacy.IsSuccessStatusCode && retained.Spots[0].SupportPoints?.SequenceEqual(points) == true && retained.Spots[0].X == .15,
            "A legacy client can move or rename the primary without silently deleting its support points.");
        using var single = await http.PutAsJsonAsync(route + "/" + draft.Id, retained with
        { Spots = [retained.Spots[0] with { SupportPoints = [points[0]] }] });
        retained = store.Find(draft.Id)!;
        check(single.IsSuccessStatusCode && retained.Spots[0].SupportPoints is { Length: 1 } &&
            new ParkingStore(path).Find(draft.Id)?.Spots[0].SupportPoints?.Single() == points[0],
            "Editing a camera can leave one support point and preserve it after a storage restart.");
        foreach (var invalid in new ParkingSupportPoint[][] {
            [new("p3", .15, .4)], [points[0], points[0]], [points[0], points[1] with { X = -1 }],
            [points[0], points[1] with { Id = "bad id" }], [points[0], new("p3", .15, .4)],
            [points[0], points[1] with { X = points[0].X, Y = points[0].Y }], [points[0], null!],
            Enumerable.Range(0, 9).Select(i => new ParkingSupportPoint("p" + i, i / 10d, .2)).ToArray()
        })
        {
            using var rejected = await http.PutAsJsonAsync(route + "/" + draft.Id, retained with
            { Spots = [retained.Spots[0] with { SupportPoints = invalid }] });
            check(rejected.StatusCode == HttpStatusCode.BadRequest && store.Find(draft.Id)?.Revision == retained.Revision,
                "Invalid support counts, positions and identities are rejected without changing the saved revision.");
        }
        try
        {
            store.Update(draft.Id, retained with { Spots = [spot with { SupportPoints = [points[0], points[1] with { X = double.NaN }] }] });
            check(false, "Nonfinite support coordinates must be rejected.");
        }
        catch (ParkingSettingsException error) { check(error.Code == "invalid_support_points", "Nonfinite support coordinates receive a validation error."); }
        using var cleared = await http.PutAsJsonAsync(route + "/" + draft.Id, retained with
        { Spots = [retained.Spots[0] with { SupportPoints = [] }] });
        check(cleared.IsSuccessStatusCode && new ParkingStore(path).Find(draft.Id)?.Spots[0].SupportPoints is { Length: 0 },
            "An explicit empty support list removes the points and survives a restart.");
        using var createdSingle = await http.PostAsJsonAsync(route, draft with
        { Id = "single-support-test", Spots = [spot with { SupportPoints = [points[0]] }] });
        check(createdSingle.IsSuccessStatusCode && new ParkingStore(path).Find("single-support-test")?.Spots[0].SupportPoints?.Single() == points[0],
            "A new camera can also save a single support point through the API.");
        store.Delete("single-support-test", store.Find("single-support-test")!.Revision);
        store.Delete(draft.Id, store.Find(draft.Id)!.Revision);
    }
}
