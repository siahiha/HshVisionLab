# Repository instructions

- Do not create commits or push to any remote without explicit user approval for that action. Approval for an earlier checkpoint does not authorize committing or pushing subsequent changes.
- Keep camera capture on the single direct FFmpeg path. Preserve the single-thread RTSP decoder and newest-frame ownership policy.
- Treat CPU usage and bounded memory as requirements for camera previews and web streaming.
- Never print camera credentials, API keys, or private source URLs in diagnostics or test output.

## Build and test storage

- Reuse `.codex-build/verify` with `--artifacts-path` for temporary .NET verification; do not create a new build tree for each check or use a shared `--output` for multiple projects.
- Keep reusable test/tool sources in `tests` or `HshDetectionEngin.Tools`, and small reports in `artifacts/reports`. After verification, run `HshDetectionEngin.Tools/Clean-Workspace.ps1 -Apply` to remove generated temporary assets.
- Use the cleanup tool's preview before broader cleanup. Application `bin` directories contain real databases, images, settings and licenses: never recursively delete them or run an indiscriminate `git clean -fdx`.

## User interface copy

- Do not add explanatory subtitles, banners, cards, tooltips, or placeholder paragraphs that describe a menu's purpose, repeat what its contents do, or explain internal application logic. This applies throughout the application. Add such prose only when the user explicitly requests it.
- Keep interface text limited to concise titles, control labels, actual data/status, validation/errors, operation confirmations, and essential input guidance (units, accepted format/range, and special values such as zero). Do not use input guidance to explain processing algorithms, storage, architecture, or execution flow.
- Put technical and behavioral explanations in developer documentation, not in the product interface. When editing a screen, remove redundant explanatory copy instead of moving it into another UI element.

## CRUD controls

- Put create, edit, save, and delete commands in the shared bottom action bar, outside the scrolling page content. Modal editors own an equivalent footer outside their scroll region.
- Align the action group to the left in Persian (RTL) and to the right in English (LTR). Keep controls compact and consistent.
- Publish only the active tab's and selected record's actions. Preserve drafts when switching tabs.
- Every delete command, including bulk deletion, requires an asynchronous confirmation dialog before changing data. Do not use blocking native confirmation for deletion.
