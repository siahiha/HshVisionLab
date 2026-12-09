# Cooldown regression checks

This diagnostic executable exercises the current production code with synthetic
observations, timestamps, and 16x16 images. It does not start cameras, run model
inference, send notifications, or read application data directories. Runtime
state is written underneath its own output directory. Desktop policy is linked
from `HshVisionLab/DesktopFeatures.cs`; private runtime entry points are invoked
through reflection without launching the application UI.

Run from the repository root in a dedicated build directory:

```powershell
dotnet restore tests/CooldownAudit/CooldownAudit.csproj --artifacts-path .codex-build/verify
dotnet build tests/CooldownAudit/CooldownAudit.csproj --no-restore --artifacts-path .codex-build/verify
dotnet .codex-build/verify/bin/CooldownAudit/debug/CooldownAudit.dll
```

The executable prints every assertion, replaces `test-results/cooldown-audit.json`,
and returns a nonzero exit code when an intended-behavior assertion fails.
The assertions express the required behavior and fail if the original bugs return.
Both runners delete their own synthetic `test-data/<run-id>` directory when they
exit. Set `HSH_KEEP_TEST_DATA=1` only while debugging a fixture. See
[workspace maintenance](../../docs/WORKSPACE-MAINTENANCE.md) for safe cleanup.

The service checks also cover the rejected-plate archive. They verify the box-confidence cutoff at its boundary, recording on/off, same-track cooldown, and retention of the first observation's images. The delivery checks distinguish a committed event from the later notification that its JPEGs are available.

The [ScenarioFlow runner](../ScenarioFlow/Program.cs) provides focused checks from the repository root:

```powershell
dotnet build tests/ScenarioFlow --artifacts-path .codex-build/verify
dotnet .codex-build/verify/bin/ScenarioFlow/debug/ScenarioFlow.dll --supplementary-ocr
dotnet .codex-build/verify/bin/ScenarioFlow/debug/ScenarioFlow.dll --rejected-plate-storage
dotnet .codex-build/verify/bin/ScenarioFlow/debug/ScenarioFlow.dll --live-artifacts
```

These exercise OCR completion and single-frame fallback, the separate archive's storage and API, and live delivery of images for committed records, respectively.

## Validation after the 2026-11-22 fixes

At that checkpoint, `ScenarioFlow` passed 117 assertions and this suite passed
58 assertions. The service, desktop application, and both test projects built
without warnings or errors. The initial audit had 31 assertions, including 8
failures; those reproductions now pass.

Passing service checks cover plate and face processing cooldowns of 0, 1, 60,
1200, and 3600 seconds, including one millisecond before expiry and exact expiry.
The actual `PersistEventAsync` path also passes expiry checks for plate, face,
plate/face, plate/palm, and plate/face/palm triggers. Processing cooldown is 1200
seconds in those cases, yet fresh sightings still allow triggers to fire again
at 60 seconds without adding duplicate detection records.

The corrected behavior is:

| Area | Reproduction | Corrected result |
| --- | --- | --- |
| Service trigger spanning overlapping scenarios | Two identical profiles, one plate/face trigger with cooldown 60, one input frame | One trigger match across the profiles. Scenario history remains independent. A transactional migration preserves cooldowns written with the old keys, including Unicode identities. |
| Desktop plate processing | Cooldown 60, same plate at 0 and 6 seconds; cooldown 0, same plate at 0 and 1 seconds | One record in the first case and two in the second. Processing settings control the interval; the extra fixed 30-second UI filter is also removed. |
| Desktop face processing | Cooldown 0, same track observed twice | Both observations can be recorded; there is no fixed 5-second minimum. |
| Desktop face tasks with different cooldowns | Task A has 60 seconds; ten seconds later task B has 1 second, then A is observed with a new track | A remains suppressed. Each identity retains its own accepted timestamp; observed timestamps make these checks deterministic without sleeps. |
| Desktop scenario expiry | Previous record at 0, candidate at exactly 60, cooldown 60 | The candidate is eligible at exact expiry. |
| Desktop combined trigger identity | Same plate and person ID, changed display name or TrackId after 1 second | Remains suppressed. `RepeatIdentity` preserves the processing identity independently of the display name. Legacy payload identities are supported. |
| Desktop combined trigger restart | Persist a matched pair, reload the event store and engine, observe the same pair after 1 second | Remains suppressed using persisted successful trigger matches. Suppressed events do not advance expiry. |

Additional checks cover different identities and ROIs, out-of-order observations,
concurrent callbacks, upgrade/restart behavior, and plate cooldown after its image
has left the visible history list. Unknown TrackIds are scoped to the tracking
session, which changes when pipelines are rebuilt. Generic untracked labels are
not used as processing identities.

The camera's repeat cache retains at most 16,384 identity timestamps, with no
images, for at most the supported one-hour interval. When capacity is reached,
the oldest entries are evicted; those evicted identities can be recorded again
early under extreme load. Expiry is ordered, so a suppressed observation does
not scan the entire cache. Trigger history on desktop uses the existing event
store instead of an additional unbounded in-memory dictionary.

One additional passing observation documents an interaction rather than assuming
the two timers are independent: with scenario cooldown 40 seconds and trigger
cooldown 60 seconds, inputs at 0, 40, 60, and 80 trigger at **0 and 80**. The
scenario gate prevents trigger evaluation at 60. A trigger cooldown is therefore
a minimum interval; it does not guarantee another execution at its expiry.

These are tests of timing, identity, persistence, and orchestration. They do not
validate recognition accuracy or live camera behavior. Production camera capture
and decoder threading are outside these changes.
