namespace HshDetectionService;

internal interface IDatabaseMaintenanceOperations
{
    DatabaseFileStatus Inspect(string id, string path);
    Task<DatabaseFileStatus> Shrink(
        string id,
        string path,
        DatabaseMaintenanceSettings settings,
        bool manual,
        Action<DatabaseFileStatus> report,
        CancellationToken token);
}

internal sealed class SqliteMaintenanceOperations : IDatabaseMaintenanceOperations
{
    public DatabaseFileStatus Inspect(string id, string path) => SqliteDatabaseMaintenance.Inspect(id, path);

    public Task<DatabaseFileStatus> Shrink(
        string id,
        string path,
        DatabaseMaintenanceSettings settings,
        bool manual,
        Action<DatabaseFileStatus> report,
        CancellationToken token) =>
        SqliteDatabaseMaintenance.Shrink(id, path, settings, manual, report, token);
}
