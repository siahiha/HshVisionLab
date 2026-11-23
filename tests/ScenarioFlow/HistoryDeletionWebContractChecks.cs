using System.Diagnostics;
using System.Net;
using HshDetectionService;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

static class HistoryDeletionWebContractChecks
{
    public static async Task Run(Action<bool, string> check, string root)
    {
        var paths = new ServicePaths(root);
        paths.EnsureDirectories();
        using var store = new EventStore(paths);
        var plate = store.Append(new() { EventId = "contract-plate", RecordKind = "Detection", OccurredAtUtc = DateTime.UtcNow,
            Source = new() { ["taskId"] = "plate-task" } });
        var face = store.Append(new() { EventId = "contract-face", RecordKind = "Detection", OccurredAtUtc = DateTime.UtcNow,
            Source = new() { ["taskId"] = "face-task" } });
        var scenario = store.Append(new() { EventId = "contract-scenario", RecordKind = "Scenario", ScenarioId = "entry",
            OccurredAtUtc = DateTime.UtcNow, DetectionIds = new() { ["plate"] = plate.Sequence, ["face"] = face.Sequence } });
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { Args = [], ContentRootPath = paths.Root });
        builder.Logging.ClearProviders();
        builder.WebHost.ConfigureKestrel(server => server.Listen(IPAddress.Loopback, 0));
        builder.Services.AddSingleton(store);
        builder.Services.AddSingleton(new ArtifactStore(paths));
        builder.Services.AddSingleton<EventDeletionService>();
        builder.Services.AddHostedService(services => services.GetRequiredService<EventDeletionService>());
        await using var app = builder.Build();
        ServiceApi.MapEventDeletion(app);
        await app.StartAsync();
        try
        {
            var address = app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.Single();
            var directory = new DirectoryInfo(AppContext.BaseDirectory);
            while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "DetectionManagerUi", "tests", "historyDeletionContract.mjs"))) directory = directory.Parent;
            if (directory is null) throw new InvalidOperationException("Web contract test script was not found.");
            var start = new ProcessStartInfo("node") { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
            start.ArgumentList.Add(Path.Combine(directory.FullName, "DetectionManagerUi", "tests", "historyDeletionContract.mjs"));
            start.ArgumentList.Add(address);
            using var process = Process.Start(start)!;
            var stdout = process.StandardOutput.ReadToEndAsync();
            var stderr = process.StandardError.ReadToEndAsync();
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            try { await process.WaitForExitAsync(timeout.Token); }
            catch { if (!process.HasExited) process.Kill(entireProcessTree: true); throw; }
            Console.Write(await stdout);
            if (process.ExitCode != 0) Console.Write(await stderr);
            check(process.ExitCode == 0, "The real TypeScript deletion client must complete against the real ASP.NET HTTP endpoint");
            check(store.Get(plate.EventId) is null && store.Get(scenario.EventId) is null, "Web-requested processing deletion must cascade to its scenario");
            check(store.Get(face.EventId) is not null, "Web task filter must preserve unrelated processing records");
        }
        finally { await app.StopAsync(); }
    }
}
