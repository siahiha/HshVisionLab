using HshDetectionService;
using HshDetectionEngin;

ServicePaths paths = new();
ServiceSettingsStore settingsStore = new(paths);
ServiceSettingsDocument startupSettings = settingsStore.Service;

WebApplicationBuilder builder = WebApplication.CreateBuilder(args);
builder.Host.UseWindowsService(options => options.ServiceName = "Hsh Detection Service");
builder.WebHost.UseUrls(startupSettings.Http.ListenUrls);
builder.Services.AddCors(options => options.AddPolicy("configured-ui", policy =>
{
    string[] origins = (startupSettings.Http.CorsOrigins ?? [])
        .Where(origin => !string.IsNullOrWhiteSpace(origin))
        .Select(origin => origin.Trim().TrimEnd('/'))
        .Distinct(StringComparer.OrdinalIgnoreCase)
        .ToArray();

    if (origins.Length > 0)
    {
        policy.WithOrigins(origins)
            .AllowAnyHeader()
            .AllowAnyMethod()
            .AllowCredentials();
    }
}));
builder.Services.AddSignalR();
builder.Services.AddSingleton(paths);
builder.Services.AddSingleton(settingsStore);
builder.Services.AddSingleton<EventStore>();
builder.Services.AddSingleton<ArtifactStore>();
builder.Services.AddSingleton<EventDeletionService>();
builder.Services.AddHostedService(services => services.GetRequiredService<EventDeletionService>());
builder.Services.AddHttpClient(nameof(InvocationDeliveryService));
builder.Services.AddSingleton<InvocationDeliveryService>();
builder.Services.AddHostedService(serviceProvider => serviceProvider.GetRequiredService<InvocationDeliveryService>());
builder.Services.AddSingleton<WebRtcGateway>();
builder.Services.AddSingleton(MediaMtxRuntime.Shared);
builder.Services.AddSingleton<MediaMtxWebRtcProxy>();
builder.Services.AddSingleton<DetectionRuntimeHost>();
builder.Services.AddHostedService<ServiceWorker>();
builder.Services.AddSingleton(_ => new ParkingStore(paths.ParkingSettingsPath,
    id => settingsStore.Detection.Cameras.Any(c => c.Id == id),
    model => ParkingApi.InstalledModelNames().Contains(model, StringComparer.Ordinal),
    (model, size) => VehicleModelCatalog.InputSizes(model).Contains(size)));
builder.Services.AddSingleton(_ => new ParkingHistoryStore(paths.EventDatabasePath, Path.Combine(paths.MediaDirectory, "parking")));
builder.Services.AddSingleton<ParkingMonitor>();
builder.Services.AddSingleton<IParkingSampleReader>(services => services.GetRequiredService<ParkingMonitor>());
builder.Services.AddHostedService(services => services.GetRequiredService<ParkingMonitor>());
builder.Services.AddSingleton<DatabaseMaintenanceService>();
builder.Services.AddHostedService(services => services.GetRequiredService<DatabaseMaintenanceService>());

WebApplication app = builder.Build();
app.UseCors("configured-ui");
app.Use(async (context, next) =>
{
    if (context.Request.Path.StartsWithSegments("/health"))
    {
        await next();
        return;
    }

    ServiceSettingsDocument settings = context.RequestServices.GetRequiredService<ServiceSettingsStore>().Service;
    bool loopback = context.Connection.RemoteIpAddress is null || System.Net.IPAddress.IsLoopback(context.Connection.RemoteIpAddress);
    bool authorized = loopback && settings.Security.AllowLoopbackWithoutApiKey ||
        context.Request.Headers.TryGetValue("X-Hsh-Api-Key", out Microsoft.Extensions.Primitives.StringValues key) && key == settings.Security.ApiKey;
    if (!authorized)
    {
        context.Response.StatusCode = StatusCodes.Status401Unauthorized;
        await context.Response.WriteAsJsonAsync(new { code = "unauthorized" });
        return;
    }
    await next();
});
// The installer opts in explicitly. A standalone service keeps its status page.
bool installedWeb = args.Contains("--installed-web=true", StringComparer.OrdinalIgnoreCase);
if (installedWeb)
{
    string web = Path.GetFullPath(Path.Combine(paths.Root, "..", "Web"));
    string index = Path.Combine(web, "index.html");
    if (!File.Exists(index)) throw new FileNotFoundException("Missing web application.", index);
    var assets = new Microsoft.Extensions.FileProviders.PhysicalFileProvider(Path.Combine(web, "assets"));
    app.Lifetime.ApplicationStopped.Register(assets.Dispose);
    app.UseStaticFiles(new StaticFileOptions { FileProvider = assets, RequestPath = "/assets" });
    app.MapFallback((HttpContext context) =>
    {
        PathString path = context.Request.Path;
        if (path.StartsWithSegments("/api") || path.StartsWithSegments("/hubs") ||
            path.StartsWithSegments("/health") || path.StartsWithSegments("/assets"))
            return Results.NotFound();
        context.Response.Headers.CacheControl = "no-store";
        return Results.File(index, "text/html; charset=utf-8");
    });
}
else
{
    app.MapGet("/", () => Results.Content(ServiceHealthPage.Render(), "text/html; charset=utf-8"));
}
ServiceApi.Map(app);
await app.RunAsync();
