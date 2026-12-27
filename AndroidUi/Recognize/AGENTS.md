# Recognize project instructions

- Treat this directory as an independent Android project with its own build configuration, documentation and development lifecycle.
- Keep project documentation in this directory: `README.md` for the entry point and `docs/` for additional documentation. Update these documents for Android work.
- Data and algorithms may be shared with sibling projects through explicitly documented dependencies. Keep Android application code and build configuration self-contained.
- Keep Android test/tool sources inside this project (`tests/`, `tools/`, or the standard Android test source sets). Keep verification reports and screenshots in this project's `artifacts/reports/`.
- Use this project's Gradle Wrapper for Android verification. Android build outputs and caches belong in its ignored `build/`, `.gradle/`, and `.kotlin/` directories; parent .NET verification and cleanup paths do not apply to Android-only work.
- Do not create commits or push without explicit user approval. Continue to follow the inherited UI-copy and credential-handling rules.
