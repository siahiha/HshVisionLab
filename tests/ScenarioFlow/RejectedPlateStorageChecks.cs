using System.Drawing;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using HshDetectionService;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

static class RejectedPlateStorageChecks
{
    public static async Task Run(Action<bool, string> check, string root)
    {
        RejectedPlateEvidenceChecks.Run(check);
        var paths = new ServicePaths(root);
        paths.EnsureDirectories();
        using var store = new EventStore(paths);
        var artifacts = new ArtifactStore(paths);
        var start = DateTime.UtcNow;
        DetectionEventEnvelope Reading(int ms, string text, int x = 20, int? track = null, string session = "session-a", string camera = "camera-a")
            => new()
            {
                RecordKind = "RejectedPlate", OccurredAtUtc = start.AddMilliseconds(ms),
                Source = new() { ["cameraId"] = camera, ["roiId"] = "roi", ["taskId"] = "plate", ["processingSessionId"] = session, ["sourceFrameSequence"] = ms + 1 },
                Components = new() { ["plate"] = new JsonObject { ["plateText"] = text, ["trackId"] = track, ["rejectionReason"] = "Incomplete",
                    ["bounds"] = new JsonObject { ["x"] = x, ["y"] = 20, ["width"] = 100, ["height"] = 30 } } }
            };

        var (first, created) = store.AppendRejectedPlate(Reading(0, "۱۲x", track: 7), 10);
        var (repeat, secondCreated) = store.AppendRejectedPlate(Reading(5000, "99", x: 700, track: 7), 10);
        check(created && !secondCreated && first.EventId == repeat.EventId && repeat.OccurredAtUtc == first.OccurredAtUtc &&
            repeat.Components["plate"]["plateText"]!.GetValue<string>() == "۱۲x" && repeat.Source["sightingCount"]!.GetValue<long>() == 2,
            "The same tracked vehicle must retain its first rejection even when OCR and position change");
        check(store.AppendRejectedPlate(Reading(10000, "99", track: 7), 10).Created,
            "A repeat must not extend the fixed window measured from the first rejection");
        check(store.AppendRejectedPlate(Reading(10100, "99", track: 8), 10).Created &&
            store.AppendRejectedPlate(Reading(10200, "99", track: 7, session: "new-session"), 10).Created,
            "Different tracks and restarted sessions must remain separate");
        var (textFirst, _) = store.AppendRejectedPlate(Reading(20000, "۳-كa"), 10);
        check(store.AppendRejectedPlate(Reading(20200, "3کA", x: 26), 10).Record.EventId == textFirst.EventId,
            "Trackless OCR must match normalized digits and letters in a similar region");
        check(store.AppendRejectedPlate(Reading(20300, "3کA", x: 400), 10).Created &&
            store.AppendRejectedPlate(Reading(20400, "3کA", camera: "camera-b"), 10).Created,
            "Different vehicles or cameras must not merge on a shared partial plate");
        var (unknown, _) = store.AppendRejectedPlate(Reading(30000, ""), 10);
        check(store.AppendRejectedPlate(Reading(30400, "", x: 24), 10).Record.EventId == unknown.EventId &&
            store.AppendRejectedPlate(Reading(31800, ""), 10).Created, "Unreadable trackless plates must require short spatial continuity");
        check(store.AppendRejectedPlate(Reading(32100, "", x: 600), 0).Created &&
            store.AppendRejectedPlate(Reading(32200, "", x: 600), 0).Created, "A zero cooldown must keep each rejected sighting");
        check(store.CurrentSequence() == 0 && store.ReadLatest(100).Count == 0 && store.Delete(null, null).Count == 0 &&
            store.GetRejectedPlate(first.EventId) is not null, "Rejected history must be independent of normal queries, cursors and deletion");
        var normal = store.Append(new DetectionEventEnvelope { EventId = first.EventId, RecordKind = "Detection", OccurredAtUtc = start });
        using var image = new Bitmap(12, 8);
        var normalImage = artifacts.SaveBitmap(normal.EventId, "PlateCrop", image, 1, start.AddDays(7), start);
        var rejectedImage = artifacts.SaveBitmap(first.EventId, "PlateCrop", image, 1, start.AddDays(7), start, rejectedPlate: true);
        first.Artifacts.Add(rejectedImage);
        check(store.UpdateRejectedPlateArtifacts(first) && store.GetRejectedPlate(first.EventId)?.Source["sightingCount"]?.GetValue<long>() == 2,
            "Attaching the first image must preserve later sightings");
        check(artifacts.Resolve(rejectedImage).StartsWith(paths.RejectedPlateArtifactDirectory + Path.DirectorySeparatorChar) &&
            artifacts.Resolve(normalImage) != artifacts.Resolve(rejectedImage), "Rejected images must occupy their own media root");

        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { Args = [], ContentRootPath = root });
        builder.Logging.ClearProviders();
        builder.WebHost.ConfigureKestrel(server => server.Listen(IPAddress.Loopback, 0));
        builder.Services.AddSingleton(store); builder.Services.AddSingleton(artifacts);
        builder.Services.AddSingleton<EventDeletionService>();
        builder.Services.AddHostedService(services => services.GetRequiredService<EventDeletionService>());
        await using var app = builder.Build();
        RejectedPlateApi.Map(app);
        ServiceApi.MapEventDeletion(app);
        await app.StartAsync();
        try
        {
            string address = app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.Single();
            using var client = new HttpClient { BaseAddress = new Uri(address) };
            const string records = "/api/v1/rejected-plates";
            var latest = await client.GetFromJsonAsync<DetectionEventEnvelope[]>(records + "?limit=2");
            var older = await client.GetFromJsonAsync<DetectionEventEnvelope[]>(records + $"?limit=2&beforeSequence={latest![1].Sequence}");
            check(latest.Length == 2 && latest[0].Sequence > latest[1].Sequence && older!.Length == 2 && older.All(item => item.Sequence < latest[1].Sequence),
                "The rejected list must use bounded, exclusive newest-first pagination");
            var detail = await client.GetFromJsonAsync<DetectionEventEnvelope>($"{records}/{first.EventId}");
            using var photo = await client.GetAsync(rejectedImage.DownloadUrl);
            check(detail?.EventId == first.EventId && photo.IsSuccessStatusCode && photo.Content.Headers.ContentType?.MediaType == "image/jpeg",
                "The rejected detail and its photo URL must resolve independently");
            using var deletion = await client.DeleteAsync($"{records}/{first.EventId}");
            using var repeated = await client.DeleteAsync($"{records}/{first.EventId}");
            check(deletion.StatusCode == HttpStatusCode.NoContent && repeated.StatusCode == HttpStatusCode.NotFound &&
                store.GetRejectedPlate(first.EventId) is null && !store.UpdateRejectedPlateArtifacts(first) && !File.Exists(artifacts.Resolve(rejectedImage)),
                "Deleting a rejected observation must remove its photos and reject a late attachment");
            check(store.Get(normal.EventId) is not null && File.Exists(artifacts.Resolve(normalImage)), "Rejected deletion must preserve even a normal record and photo with the same ID");
            await CheckBulkDeletion(check, client, store, artifacts);
        }
        finally { await app.StopAsync(); }
    }

    private static async Task CheckBulkDeletion(Action<bool, string> check, HttpClient client, EventStore store, ArtifactStore artifacts)
    {
        const string endpoint = "/api/v1/rejected-plates/deletions";
        var from = new DateTime(2005, 6, 8, 0, 0, 0, DateTimeKind.Utc);
        var through = from.AddDays(1).AddTicks(-1);
        DetectionEventEnvelope Add(DateTime time) => store.AppendRejectedPlate(new DetectionEventEnvelope
        {
            RecordKind = "RejectedPlate", OccurredAtUtc = time,
            Components = new() { ["plate"] = new JsonObject { ["plateText"] = "" } },
        }, 0).Record;

        async Task<EventDeletionStatus> Start(object request)
        {
            using var response = await client.PostAsJsonAsync(endpoint, request);
            check(response.StatusCode == HttpStatusCode.Accepted, "Rejected history deletion must return a pollable operation");
            return (await response.Content.ReadFromJsonAsync<EventDeletionStatus>())!;
        }

        async Task<EventDeletionStatus> Finish(string id)
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            while (true)
            {
                var status = (await client.GetFromJsonAsync<EventDeletionStatus>($"/api/v1/event-deletions/{id}", timeout.Token))!;
                if (status.IsFinished) return status;
                await Task.Delay(5, timeout.Token);
            }
        }

        using var bitmap = new Bitmap(12, 8);
        EventArtifactDescriptor Save(DetectionEventEnvelope item, string type, bool rejected = true) =>
            artifacts.SaveBitmap(item.EventId, type, bitmap, 1, through.AddDays(7), item.OccurredAtUtc, rejectedPlate: rejected);
        bool Exists(EventArtifactDescriptor image) => File.Exists(artifacts.Resolve(image));

        var before = Add(from.AddTicks(-1));
        var left = Add(from);
        var right = Add(through);
        var after = Add(through.AddTicks(1));
        var matchingNormal = store.Append(new() { RecordKind = "Detection", EventId = left.EventId, OccurredAtUtc = from });
        var normalPhoto = Save(matchingNormal, "PlateCrop", rejected: false);
        var leftCrop = Save(left, "PlateCrop");
        var leftFrame = Save(left, "FullFrameRaw");
        left.Artifacts.AddRange([leftCrop, leftFrame]);
        check(store.UpdateRejectedPlateArtifacts(left), "Seed committed crop and full frame for the archive request");
        var pendingPhoto = Save(right, "PlateCrop");  // The writer has not attached this file to its row yet.
        var afterPhoto = Save(after, "PlateCrop");
        foreach (object invalid in new object[] { new { }, new { scope = "typo" }, new { scope = "range", fromUtc = from },
                 new { scope = "range", fromUtc = through, toUtc = from }, new { scope = "all", toUtc = through } })
        {
            using var response = await client.PostAsJsonAsync(endpoint, invalid);
            check(response.StatusCode == HttpStatusCode.BadRequest, "Ambiguous scope and incomplete or reversed dates must not start a purge");
        }
        check(store.GetRejectedPlate(left.EventId) is not null && Exists(leftFrame), "Invalid requests must preserve the archive");

        var range = new { scope = "range", fromUtc = from, toUtc = through, operationId = Guid.NewGuid() };
        var started = await Start(range);
        var arrival = Add(from);
        var status = await Finish(started.Id);
        check(status.State == "Completed" && status.ProcessedCount == 2 && status.DeletedCount == 2 &&
            store.GetRejectedPlate(left.EventId) is null && store.GetRejectedPlate(right.EventId) is null,
            "Range deletion must include both UTC boundaries");
        check(!Exists(leftCrop) && !Exists(leftFrame) && !Exists(pendingPhoto) && !store.UpdateRejectedPlateArtifacts(right),
            "Purging a range must remove both committed JPEGs and a pending JPEG for a deleted row");
        check(started.MaximumSequence is long watermark && watermark >= right.Sequence && watermark < arrival.Sequence &&
            store.GetRejectedPlate(before.EventId) is not null && store.GetRejectedPlate(after.EventId) is not null &&
            Exists(afterPhoto) && store.GetRejectedPlate(arrival.EventId) is not null,
            "Out-of-range or late-arriving rejects must survive, even when a new one is dated inside the range");
        var retried = await Start(range);
        check(retried.Id == started.Id && retried.IsFinished && store.GetRejectedPlate(arrival.EventId) is not null,
            "Retrying a completed operation must not expand the original selection");

        if (OperatingSystem.IsWindows())
        {
            var locked = Add(from.AddYears(-1));
            var photo = Save(locked, "PlateCrop");
            locked.Artifacts.Add(photo);
            store.UpdateRejectedPlateArtifacts(locked);
            var lockRange = new { scope = "range", fromUtc = locked.OccurredAtUtc, toUtc = locked.OccurredAtUtc };
            using (var handle = File.Open(artifacts.Resolve(photo), FileMode.Open, FileAccess.Read, FileShare.None))
            {
                var blocked = await Finish((await Start(lockRange)).Id);
                check(blocked.State == "Failed" && store.GetRejectedPlate(locked.EventId) is not null && Exists(photo),
                    "A locked JPEG must report a cleanup failure and retain its row for a later retry");
            }
            var recovered = await Finish((await Start(lockRange)).Id);
            check(recovered.State == "Completed" && recovered.DeletedCount == 1 && !Exists(photo),
                "A new request can finish a failed cleanup after its locked image is released");
        }

        int existing = store.ReadRejectedPlates(200).Count;
        const int extras = 205;
        for (int i = 0; i < extras; i++) Add(from.AddSeconds(i));
        var all = await Start(new { scope = "all", operationId = Guid.NewGuid() });
        var latest = Add(from.AddYears(-2));
        var complete = await Finish(all.Id);
        check(complete.State == "Completed" && complete.TotalCount == existing + extras && complete.ProcessedCount == existing + extras &&
            complete.DeletedCount == existing + extras && store.ReadRejectedPlates(2).Single().EventId == latest.EventId && !Exists(afterPhoto),
            "A multi-batch archive purge must finish its original selection and retain later captures");
        check(store.Get(matchingNormal.EventId) is not null && Exists(normalPhoto),
            "Bulk deletion must preserve normal history and JPEGs even for identical record IDs");
    }
}
