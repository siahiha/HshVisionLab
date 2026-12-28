using System.Text.Json;

namespace HshDetectionService;

public sealed class DatabaseMaintenanceService : BackgroundService
{
    private readonly object _gate = new();
    private readonly IServiceSettingsReader _settings;
    private readonly ServicePaths _paths;
    private readonly ILogger<DatabaseMaintenanceService> _logger;
    private readonly IDatabaseMaintenanceOperations _operations;
    private CancellationTokenSource? _runCancellation;
    private Task? _run;
    private bool _stopping;
    private bool _disposed;
    private DateTimeOffset? _lastScheduledAttempt;
    private DatabaseMaintenanceStatus _status = new("Idle", null, null, null, null, []);
    private string StatePath => Path.Combine(_paths.DatabaseDirectory, "maintenance-state.json");

    public DatabaseMaintenanceService(ServicePaths paths, ServiceSettingsStore settings, ILogger<DatabaseMaintenanceService> logger)
        : this(paths, settings, logger, new SqliteMaintenanceOperations())
    {
    }

    internal DatabaseMaintenanceService(
        ServicePaths paths,
        IServiceSettingsReader settings,
        ILogger<DatabaseMaintenanceService> logger,
        IDatabaseMaintenanceOperations operations)
    {
        _paths = paths;
        _settings = settings;
        _logger = logger;
        _operations = operations;
        try
        {
            if (File.Exists(StatePath))
            {
                var saved = JsonSerializer.Deserialize<SavedState>(File.ReadAllText(StatePath), ServiceJson.Options);
                _lastScheduledAttempt = saved?.LastScheduledAttempt;
                if (saved?.Status is { } status)
                    _status = status.IsRunning ? status with
                    {
                        State = "Interrupted",
                        CurrentDatabase = null,
                        Databases = status.Databases.Select(db => db.State is "Running" or "Pending" ? db with { State = "Interrupted" } : db).ToArray()
                    } : status;
            }
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
            _logger.LogWarning("Database maintenance state could not be read.");
        }
    }

    public DatabaseMaintenanceStatus Status
    {
        get
        {
            var settings = _settings.Service.DatabaseMaintenance;
            lock (_gate)
                return _status with { NextRunAtUtc = settings.NextRun(DateTimeOffset.UtcNow, _lastScheduledAttempt, TimeZoneInfo.Local) };
        }
    }

    public bool Start(bool manual = true)
    {
        var settings = _settings.Service.DatabaseMaintenance;
        lock (_gate)
        {
            if (_stopping || _run is { IsCompleted: false } || (!settings.Events && !settings.Identity))
                return false;
            _runCancellation?.Dispose();
            _runCancellation = new CancellationTokenSource();
            var files = SelectedFiles(settings).Select(file =>
                (_status.Databases.FirstOrDefault(db => db.Id == file.Id) ?? new(file.Id, Path.GetFileName(file.Path)))
                with
                { State = "Pending", BeforeBytes = null, ReclaimedBytes = 0, Error = null }).ToArray();
            _status = new("Running", DateTimeOffset.UtcNow, null, null, null, files);
            if (!manual) _lastScheduledAttempt = _status.StartedAtUtc;
            var token = _runCancellation.Token;
            _run = Task.Run(() => Run(settings, manual, token));
            return true;
        }
    }

    public DatabaseMaintenanceStatus Cancel()
    {
        lock (_gate)
        {
            if (_status.IsRunning)
            {
                _status = _status with { State = "Cancelling" };
                _runCancellation?.Cancel();
            }
        }
        return Status;
    }

    private IEnumerable<(string Id, string Path)> SelectedFiles(DatabaseMaintenanceSettings settings)
    {
        if (settings.Events) yield return ("events", _paths.EventDatabasePath);
        if (settings.Identity) yield return ("identity", _paths.IdentityDatabasePath);
    }

    private async Task Run(DatabaseMaintenanceSettings settings, bool manual, CancellationToken token)
    {
        try
        {
            SaveState(); // Persist a scheduled attempt before any database writes.
            foreach (var file in SelectedFiles(settings))
            {
                token.ThrowIfCancellationRequested();
                lock (_gate) _status = _status with { CurrentDatabase = file.Id };
                var result = await _operations.Shrink(file.Id, file.Path, settings, manual, Update, token);
                Update(result);
            }
            lock (_gate)
            {
                string state = token.IsCancellationRequested ? "Cancelled" :
                    _status.Databases.Any(db => db.State == "Failed") ? "Failed" :
                    _status.Databases.Any(db => db.State is "Deferred" or "Partial") ? "Deferred" : "Completed";
                _status = _status with { State = state };
            }
        }
        catch (OperationCanceledException) { lock (_gate) _status = _status with { State = "Cancelled" }; }
        catch (Exception)
        {
            // Do not expose paths, connection strings or configuration in logs/API.
            _logger.LogWarning("Database maintenance failed.");
            lock (_gate) _status = _status with { State = "Failed", Error = "maintenance_failed" };
        }
        finally
        {
            lock (_gate)
                _status = _status with
                {
                    FinishedAtUtc = DateTimeOffset.UtcNow,
                    CurrentDatabase = null,
                    Databases = _status.Databases.Select(db => db.State is "Running" or "Pending"
                        ? db with { State = _status.State == "Cancelled" ? "Cancelled" : "Interrupted" } : db).ToArray()
                };
            SaveState();
        }
    }

    private void Update(DatabaseFileStatus file)
    {
        lock (_gate)
            _status = _status with { Databases = _status.Databases.Select(db => db.Id == file.Id ? file : db).ToArray() };
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        // Startup initializes databases first; all inspection stays off HTTP threads.
        await Task.Delay(TimeSpan.FromSeconds(2), stoppingToken);
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                if (!Status.IsRunning)
                {
                    var files = new[] { ("events", _paths.EventDatabasePath), ("identity", _paths.IdentityDatabasePath) }
                        .Select(file => _operations.Inspect(file.Item1, file.Item2)).ToArray();
                    lock (_gate)
                    {
                        if (!_status.IsRunning)
                            _status = _status with
                            {
                                Databases = files.Select(file =>
                            {
                                var previous = _status.Databases.FirstOrDefault(db => db.Id == file.Id);
                                return previous is null ? file : file with
                                {
                                    State = previous.State,
                                    BeforeBytes = previous.BeforeBytes,
                                    ReclaimedBytes = previous.ReclaimedBytes,
                                    Error = previous.Error
                                };
                            }).ToArray()
                            };
                    }
                    if (Status.NextRunAtUtc is { } next && next <= DateTimeOffset.UtcNow)
                        Start(manual: false);
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger.LogWarning("Database maintenance inspection failed.");
            }
            await Task.Delay(TimeSpan.FromSeconds(30), stoppingToken);
        }
    }

    private void SaveState()
    {
        try
        {
            SavedState saved;
            lock (_gate) saved = new(_lastScheduledAttempt, _status);
            string temporary = StatePath + ".tmp";
            File.WriteAllText(temporary, JsonSerializer.Serialize(saved, ServiceJson.Options));
            File.Move(temporary, StatePath, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logger.LogWarning("Database maintenance state could not be saved.");
            lock (_gate) _status = _status with { Error = "state_write_failed" };
        }
    }

    public override async Task StopAsync(CancellationToken cancellationToken)
    {
        Task? run;
        lock (_gate)
        {
            _stopping = true;
            _runCancellation?.Cancel();
            run = _run;
        }
        await base.StopAsync(cancellationToken);
        if (run is not null) await run.WaitAsync(cancellationToken);
    }

    public override void Dispose()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            _stopping = true;
            _runCancellation?.Cancel();
            _runCancellation?.Dispose();
            _runCancellation = null;
        }
        base.Dispose();
    }

    private sealed record SavedState(DateTimeOffset? LastScheduledAttempt, DatabaseMaintenanceStatus Status);
}
