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
ServiceApi.Map(app);
await app.RunAsync();
