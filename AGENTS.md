# Repository instructions

- Do not create commits or push to any remote without explicit user approval for that action. Approval for an earlier checkpoint does not authorize committing or pushing subsequent changes.
- Keep camera capture on the single direct FFmpeg path. Preserve the single-thread RTSP decoder and newest-frame ownership policy.
- Treat CPU usage and bounded memory as requirements for camera previews and web streaming.
- Never print camera credentials, API keys, or private source URLs in diagnostics or test output.

## User interface copy

- Do not add explanatory subtitles, banners, cards, tooltips, or placeholder paragraphs that describe a menu's purpose, repeat what its contents do, or explain internal application logic. This applies throughout the application. Add such prose only when the user explicitly requests it.
- Keep interface text limited to concise titles, control labels, actual data/status, validation/errors, operation confirmations, and essential input guidance (units, accepted format/range, and special values such as zero). Do not use input guidance to explain processing algorithms, storage, architecture, or execution flow.
- Put technical and behavioral explanations in developer documentation, not in the product interface. When editing a screen, remove redundant explanatory copy instead of moving it into another UI element.
