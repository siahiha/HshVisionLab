using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using HshDetectionEngin;
using HshDetectionService;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

internal static class ParkingSpotStatusChecks
{
    private const string Route = "/api/v1/parking/spots/status";

    public static async Task Run(Action<bool, string> check, string root)
    {
        Directory.CreateDirectory(root);
        var store = new ParkingStore(Path.Combine(root, "parking.json"));
        var first = store.Create(new ParkingCamera
        {
            Id = "cam-a", Name = "دوربین اول", SourceKind = "snapshot", SourceUrl = "https://example.invalid/frame",
            Model = "fixture.onnx", Spots = [new("one", "جایگاه اول", .2, .2), new("two", "جایگاه دوم", .5, .5), new("three", "جایگاه سوم", .8, .8)]
        });
        var second = store.Create(first with
        {
            Id = "cam-b", Name = "دوربین دوم", Enabled = false,
            Spots = [new("one", "جایگاه اول", .2, .2), new("two", "جایگاه دوم", .5, .5)]
        });
        store.Create(first with { Id = "no-spots", Name = "No spots", Spots = [] });
        DateTime captured = new(2026, 12, 11, 8, 30, 0, DateTimeKind.Utc);
        DateTime saved = captured.AddMinutes(-5);
        var samples = new Samples();
        samples.Values[first.Id] = new(captured, captured, "ok", [new(.1, .1, .2, .2, 2, .9f)],
            [new("one", "occupied"), new("two", "empty"), new("three", "unknown"), new("removed", "occupied")], [1, 2, 3]);
        samples.Values[second.Id] = new(null, null, "disabled", [],
            [new("one", "occupied") { SavedAtUtc = saved }, new("two", "unknown") { AmbiguityExpired = true }], null);

        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { Args = [], ContentRootPath = root });
        builder.Logging.ClearProviders();
        builder.WebHost.ConfigureKestrel(server => server.Listen(IPAddress.Loopback, 0));
        builder.Services.AddSingleton(store);
        builder.Services.AddSingleton(new ServiceSettingsStore(new ServicePaths(root)));
        builder.Services.AddSingleton(new ParkingHistoryStore(Path.Combine(root, "events.db"), Path.Combine(root, "photos")));
        builder.Services.AddSingleton<IParkingSampleReader>(samples);
        // Any accidental dependency on the processing monitor must fail this read-only test.
        builder.Services.AddSingleton<ParkingMonitor>(_ => throw new InvalidOperationException("Unexpected processing access."));
        await using var app = builder.Build();
        ParkingApi.Map(app);
        await app.StartAsync();
        try
        {
            string address = app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.Single();
            using var http = new HttpClient { BaseAddress = new Uri(address) };
            async Task<JsonElement[]> Read(string body)
            {
                samples.Reads.Clear();
                using var response = await http.PostAsync(Route, new StringContent(body, Encoding.UTF8, "application/json"));
                check(response.StatusCode == HttpStatusCode.OK, $"A valid status query returns HTTP 200; received {(int)response.StatusCode}.");
                check(response.Headers.CacheControl?.NoStore == true, "Current spot statuses cannot be cached.");
                var payload = await response.Content.ReadFromJsonAsync<JsonElement>();
                return payload.GetProperty("items").EnumerateArray().ToArray();
            }
            async Task Reject(string body, string? code = null)
            {
                samples.Reads.Clear();
                using var response = await http.PostAsync(Route, new StringContent(body, Encoding.UTF8, "application/json"));
                check(response.StatusCode == HttpStatusCode.BadRequest, "Invalid status queries return HTTP 400.");
                check(samples.Reads.Count == 0, "An invalid query cannot read or initiate camera processing.");
                if (code is not null)
                    check((await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("code").GetString() == code,
                        "Invalid status queries identify the failed input.");
            }

            foreach (string body in new[] { "{}", "{\"cameraIds\":null}", "{\"cameraIds\":[],\"state\":0}" })
            {
                var all = await Read(body);
                check(all.Length == 5 && all.Count(item => item.GetProperty("cameraId").GetString() == second.Id) == 2,
                    "Omitted, null and empty camera lists include every configured camera, including disabled cameras.");
                check(samples.Reads.SequenceEqual([first.Id, second.Id]),
                    "Each selected camera is read once and cameras without spots need no sample.");
                check(all.Select(item => item.GetProperty("state").GetInt32()).SequenceEqual([1, 2, 3, 1, 3]),
                    "State enums are numeric, unknown is three and removed sample spots never appear.");
                check(all[0].GetProperty("cameraName").GetString() == first.Name &&
                    all[0].GetProperty("spotName").GetString() == first.Spots[0].Name &&
                    all[3].GetProperty("cameraName").GetString() == second.Name &&
                    all[0].GetProperty("spotId").GetString() == all[3].GetProperty("spotId").GetString(),
                    "Every row carries the correct camera and spot identity, even when spot IDs repeat across cameras.");
                check(all[0].GetProperty("capturedAtUtc").GetDateTime() == captured &&
                    all[0].GetProperty("lastSuccessUtc").GetDateTime() == captured &&
                    !all[0].TryGetProperty("savedAtUtc", out _) && !all[0].TryGetProperty("ambiguityExpired", out _),
                    "Fresh sample times retain UTC and optional fallback markers are absent.");
                check(all[3].GetProperty("status").GetString() == "disabled" &&
                    all[3].GetProperty("savedAtUtc").GetDateTime() == saved &&
                    all[3].GetProperty("lastSuccessUtc").ValueKind == JsonValueKind.Null &&
                    all[3].GetProperty("capturedAtUtc").ValueKind == JsonValueKind.Null &&
                    all[4].GetProperty("ambiguityExpired").GetBoolean(),
                    "Saved states and expired ambiguities are preserved without inventing a recent check.");
                check(all.All(item => !item.TryGetProperty("jpeg", out _) && !item.TryGetProperty("boxes", out _) &&
                    !item.TryGetProperty("sourceUrl", out _) && !item.TryGetProperty("model", out _)),
                    "Status responses contain no images, boxes, source addresses or model details.");
            }
            var occupied = await Read("{\"state\":1}");
            check(occupied.Length == 2 && occupied.All(item => item.GetProperty("state").GetInt32() == 1),
                "Occupied filtering spans all cameras and retains the saved-state marker.");
            var empty = await Read("{\"cameraIds\":[\"cam-a\",\"cam-b\"],\"state\":2}");
            check(empty.Length == 1 && empty[0].GetProperty("spotId").GetString() == "two" &&
                empty[0].GetProperty("cameraId").GetString() == first.Id,
                "Empty filtering never mistakes an unknown or expired state for vacancy.");
            var selected = await Read("{\"cameraIds\":[\" CAM-A \",\"cam-a\",\"CAM-A\"]}");
            check(selected.Length == 3 && samples.Reads.SequenceEqual([first.Id]),
                "Selected IDs are trimmed, case insensitive and deduplicated before reading samples.");
            check((await Read("{\"cameraIds\":[\"cam-b\"],\"state\":2}")).Length == 0,
                "A filter without matches returns an empty items array.");
            check((await Read("{\"cameraIds\":[\"no-spots\"]}")).Length == 0 && samples.Reads.Count == 0,
                "A valid camera with no spots returns an empty result without reading a sample.");

            foreach (string status in new[] { "restored", "stale", "unavailable", "unknown" })
            {
                samples.Values[first.Id] = new(captured, captured, status, [],
                    [new("one", "occupied") { SavedAtUtc = saved }, new("two", "unknown") { AmbiguityExpired = true }], null);
                var rows = await Read("{\"cameraIds\":[\"cam-a\"]}");
                check(rows.Length == 3 && rows.All(item => item.GetProperty("status").GetString() == status) &&
                    rows[0].GetProperty("savedAtUtc").GetDateTime() == saved &&
                    rows[1].GetProperty("state").GetInt32() == 3 && rows[2].GetProperty("state").GetInt32() == 3,
                    "Sample health, saved states and missing observations remain distinguishable for every current configured spot.");
            }

            foreach (string state in new[] { "-1", "3", "2147483647" })
                await Reject("{\"state\":" + state + "}", "invalid_spot_state");
            foreach (string body in new[] { "{\"state\":\"occupied\"}", "{\"state\":\"1\"}", "{\"state\":1.5}",
                "{\"state\":null}", "{\"cameraIds\":\"cam-a\"}", "{\"cameraIds\":[1]}", "null", "[]", "{" })
                await Reject(body);
            foreach (string body in new[] { "{\"cameraIds\":[null]}", "{\"cameraIds\":[\"\"]}", "{\"cameraIds\":[\"  \"]}" })
                await Reject(body, "invalid_camera_ids");
            await Reject("{\"cameraIds\":[\"cam-a\",\"missing\"]}", "camera_not_found");
            using (var missing = await http.PostAsJsonAsync(Route, new { cameraIds = new[] { "missing", "MISSING" } }))
                check((await missing.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("cameraIds").GetArrayLength() == 1,
                    "Unknown camera IDs are reported once and never silently broaden the selection.");

            // Existing callers keep their original string states and full sample contract.
            var legacy = JsonSerializer.Serialize(samples.Values[first.Id], new JsonSerializerOptions(JsonSerializerDefaults.Web));
            check(legacy.Contains("\"state\":\"occupied\"", StringComparison.Ordinal),
                "Numeric status DTOs do not change the existing per-camera sample state serialization.");

            store.Delete(first.Id, first.Revision);
            store.Delete(second.Id, second.Revision);
            var last = store.Find("no-spots")!; store.Delete(last.Id, last.Revision);
            check((await Read("{}")).Length == 0 && samples.Reads.Count == 0,
                "An empty configuration returns an empty list without invoking the monitor.");
        }
        finally { await app.StopAsync(); }
    }

    private sealed class Samples : IParkingSampleReader
    {
        public Dictionary<string, ParkingSample> Values { get; } = new(StringComparer.OrdinalIgnoreCase);
        public List<string> Reads { get; } = [];
        public ParkingSample GetSample(ParkingCamera camera)
        {
            Reads.Add(camera.Id);
            return Values[camera.Id];
        }
    }
}
