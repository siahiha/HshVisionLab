namespace HshDetectionService;

public static class DatabaseMaintenanceApi
{
    public static void Map(WebApplication app)
    {
        app.MapGet("/api/v1/database-maintenance", (DatabaseMaintenanceService maintenance, ServiceSettingsStore store) =>
        {
            var service = store.Service;
            return Results.Ok(new { service.Revision, settings = service.DatabaseMaintenance, status = maintenance.Status });
        });
        app.MapPut("/api/v1/database-maintenance", (MaintenanceSettingsRequest request, ServiceSettingsStore store) =>
        {
            if (request.Settings is null || request.Revision < 0)
                return Results.BadRequest(new { code = "invalid_settings" });
            try
            {
                store.SaveDatabaseMaintenance(request.Settings, request.Revision);
                return Results.Ok(new { revision = store.Service.Revision });
            }
            catch (ConfigurationConflictException)
            {
                return Results.Conflict(new { code = "configuration_conflict" });
            }
        });
        app.MapPost("/api/v1/database-maintenance/run", (DatabaseMaintenanceService maintenance) =>
            maintenance.Start() ? Results.Accepted("/api/v1/database-maintenance", maintenance.Status) :
                Results.Conflict(new { code = "maintenance_unavailable" }));
        app.MapPost("/api/v1/database-maintenance/cancel", (DatabaseMaintenanceService maintenance) => Results.Ok(maintenance.Cancel()));
    }

    public sealed record MaintenanceSettingsRequest(long Revision, DatabaseMaintenanceSettings? Settings);
}
