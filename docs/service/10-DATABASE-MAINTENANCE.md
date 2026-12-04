# Database maintenance

The web settings page has a **Database maintenance** tab. Save a daily or multi-day schedule, service-local execution time, free-space thresholds and selected databases. Automatic runs are disabled by default. **Shrink now** uses the saved database selection and bypasses the free-space thresholds; **Cancel operation** interrupts the current run. Neither action deletes live records.

Only the active service databases are maintained: `database/events.db` and `database/identity-database.db`. Face and palm adapters share the identity database, so it is processed once. Legacy import files, backups and external SQL invocation targets are excluded. API clients cannot supply file paths.

## Configuration and scheduling

`service-settings.json` contains `databaseMaintenance`:

```json
{
  "enabled": false,
  "intervalDays": 1,
  "localTime": "03:00",
  "minimumFreeMb": 64,
  "minimumFreePercent": 20,
  "events": true,
  "identity": true
}
```

Both thresholds must be met for a scheduled shrink. MB denotes 1,048,576 bytes. The scheduler checks every 30 seconds; it catches up one overdue attempt when the service starts, then schedules from that attempt's local calendar date. Manual execution does not change the automatic schedule. Attempts and the last result are persisted atomically in `database/maintenance-state.json`, including failed/cancelled attempts, so restarting cannot cause repeated runs on the same day. Disabling the schedule prevents future automatic runs; use Cancel to stop a run already in progress.

Maintenance settings have their own version-checked endpoint. Saving them does not restart cameras or reload the detection runtime.

## SQLite behavior and limits

- New databases use `auto_vacuum=INCREMENTAL`. Free pages are reclaimed in at most 256-page batches, with a 20 ms yield between batches and a five-minute budget per database.
- Existing `auto_vacuum=NONE` databases need a one-time `VACUUM` rebuild to enable incremental vacuum. This runs only as part of requested/scheduled maintenance, never implicitly at store startup. It can need temporary disk space. SQLite rolls back an interrupted rebuild; a disk-full error is reported explicitly.
- Each maintenance connection has a private cache, pooling disabled, a 2 MiB page-cache target and file-backed temporary storage. It never holds `EventStore` or `IdentityDatabase`'s application lock and never closes or replaces their live connections.
- A native SQLite progress handler interrupts VM work after two seconds per shrinking statement or on cancellation. Busy waits are separately bounded by a one-second provider timeout. These are cooperative limits: an operating-system disk operation or rollback can take additional time. Writes can briefly wait for a maintenance transaction; WAL readers and the status/cancel API use independent paths.
- If a legacy rebuild cannot fit this time budget, it reports `Deferred / time_budget` and leaves data intact. A large occupied legacy database may require a separate offline migration during an operator-approved maintenance window. The worker never escalates to an unbounded online VACUUM automatically.
- Periodic passive checkpoints and a final best-effort truncate checkpoint reclaim WAL space. A reader pinning the WAL yields `Deferred / checkpoint_busy`; a later run retries, even when there are no remaining free pages. Database and WAL sizes are displayed separately. Reported reclaimed bytes measure actual file sizes, and concurrent ingestion can reduce that number.
- Cancellation preserves completed batches. Pending files are not processed. Only one maintenance job may run at a time.

SQLite references: [auto-vacuum](https://www.sqlite.org/pragma.html#pragma_auto_vacuum), [VACUUM](https://www.sqlite.org/lang_vacuum.html), [progress handler](https://www.sqlite.org/c3ref/progress_handler.html).

## API

All routes use the service's existing API authentication:

| Method | Route | Result |
| --- | --- | --- |
| GET | `/api/v1/database-maintenance` | Settings, revision, cached file metrics, current/last status and next run |
| PUT | `/api/v1/database-maintenance` | `{ "revision": 3, "settings": { ... } }`; 409 on stale revision |
| POST | `/api/v1/database-maintenance/run` | 202 immediately; 409 if another job is active or no database is selected |
| POST | `/api/v1/database-maintenance/cancel` | Current status; safe to repeat |

Status polling never performs SQLite work. File metrics are sampled by the background worker every 30 seconds while idle and during a run. Errors use stable codes without exposing paths, connection strings or private settings.

## Verification

### Event database size report

On the Windows service host, run the following command against the affected database or a consistent SQLite backup. Supply the actual database path. The script runs on demand, opens SQLite read-only and reports sizes in bytes.

```powershell
.\HshDetectionEngin.Tools\Measure-EventDatabase.ps1 -DatabasePath 'D:\DetectionService\database\events.db'
```

The first rows give the physical main file and WAL sizes. The **Logical pages** row reports the SQLite snapshot size, including unused freelist pages in **UnusedBytes**. Each following row identifies a table or index, its allocated size, and the unused space inside its allocated pages. A large `InvocationLogs` row, for example, identifies the space attributable to invocation logs. Only schema names and sizes are printed.

For rejected-plate storage, inspect the `RejectedPlateDetections` table and the `IX_RejectedPlate_*` indexes. The byte counts cover SQLite metadata. JPEGs occupy separate space in `media/rejected-plate-artifacts/`. After an archive deletion, freed SQLite pages can remain available for reuse inside the main file until database maintenance reclaims them. The file, logical-page and per-object rows are different views of the same storage. Use the per-object rows when comparing space by table or index.

The script uses the Windows SQLite engine's aggregate `dbstat` inspection. Reading a multi-gigabyte file can compete with ingestion for disk I/O and delay WAL checkpoints for the duration of the snapshot. Use a consistent backup or run it during a quiet period. For a closed, static SQLite backup with no accompanying WAL or rollback journal, add `-ImmutableBackup` to skip locking and sidecar creation. The file sizes are sampled separately and can change on an active service.

### Detection delivery timings

The .NET meter `HshDetectionService.Events` emits histogram measurements in milliseconds. Use a .NET metrics collector on the service process while reproducing a delay. For example, with `dotnet-counters` installed, run the following command and substitute the service process ID.

```powershell
dotnet-counters monitor --process-id <PID> --counters HshDetectionService.Events
```

| Histogram | Interval |
| --- | --- |
| `event.queue.duration` | Time waiting to process a detection batch |
| `event.record.duration` | Time to persist the detection record |
| `event.artifact.duration` | Time to prepare and persist the image artifacts |
| `event.history.send.duration` | Time spent sending the live history notification from the service |

In the panel tab's browser console, the expression below returns the latest estimated delay from the observation time (`occurredAtUtc`) to the live browser callback, in milliseconds. For a scenario, this starts at the latest contributing observation. It includes queue time and requires synchronized browser and service clocks. The panel retains one measurement and excludes replay and image updates.

```javascript
performance.getEntriesByName('detection-history-receipt', 'mark').at(-1)?.detail.estimatedLatencyMs
```

### Automated maintenance checks

`tests/ScenarioFlow --database-maintenance` exercises NONE conversion, incremental reclamation with an open application connection, retained rows and foreign keys, SQLite integrity, concurrent reads, blocked writers, pinned WAL readers, cancellation inside VACUUM and between incremental batches, resumption, thresholds, missing files, asynchronous HTTP start/status/cancel, settings conflicts, scheduled execution and persistence across restarts. All fixtures use disposable databases, not the installed service's files.
