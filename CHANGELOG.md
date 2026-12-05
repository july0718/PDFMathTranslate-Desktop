# Changelog

All notable changes to **PDFMathTranslate Desktop** will be documented in this file.

## [1.1.0] - 2026-12-06

### Added
- **Unified Version Manifest (`engine-manifest.json`):** Separately tracks Desktop App Version (`v1.1.0`), Recommended Stable Engine (`v2.10.2 / BabelDOC v0.7.1`), Installed Engine Version, and Latest Upstream Engine Version.
- **Automatic Engine Update Check (`src/EngineManager.cs`):**
  - Queries official `PDFMathTranslate-next` GitHub Releases API in the background (24-hour local cache in `updates/engine-release-cache.json`) and on manual request.
  - Excludes Draft and Prerelease builds by default; dynamically selects the compatible Windows x64 `with-assets` archive (choosing the highest BabelDOC semver if multiple assets exist in one release).
  - Gracefully handles GitHub API rate limits (`403`/`429`) and offline/network errors without affecting translation.
- **In-App Version Management UI (`src/EngineDialog.cs`, `src/Desktop.cs`):**
  - New `File`, `Translation Engine`, and `Help` menu bar structure preserving all v1.0.0 actions.
  - Version Management dialog showing App version, Installed engine, Recommended Stable version, Latest official version, BabelDOC version, Last checked timestamp, Compatibility status (`Compatible` / `Unverified` / `Incompatible`), and Download size.
  - Actions for checking updates, installing Stable, installing Latest, selecting specific releases, rolling back to the previous known-good version, cleaning up older versions, and opening Release Notes.
  - Background notifications only—never replaces the installed engine without explicit user approval.
- **Safe Engine Update, Isolated Probe & Automatic Rollback:**
  - Downloads to staging with retries and mandatory SHA-256 verification, extracts safely with path-traversal protection, validates structure/metadata, probes the candidate engine on an isolated ephemeral TCP port before touching port `7860`, preserves the previous version in `runtime/versions/`, atomically updates `runtime/active-engine.json`, and automatically rolls back if activation fails.
  - Refuses to update while PDF downloads are active or while attached to an externally owned `pdf2zh` server.
- **Installer Version Selection & Safe v1.0.0 Migration (`installer/Install.ps1`):**
  - Interactive and CLI selection for Recommended Stable (`-EngineChannel Stable`), Official Latest (`-EngineChannel Latest`), Specific tag (`-EngineVersion vX.Y.Z`), existing local reuse, or local ZIP.
  - Safe in-place v1.0.0 → v1.1.0 upgrade (`-Upgrade` or interactive prompt) migrating `runtime/pdf2zh` to `runtime/versions/<tag>/pdf2zh` while preserving user outputs, logs, WebView2 profile, and `config.v3.toml`.
- **Desktop App Self-Update Check:** Queries `july0718/PDFMathTranslate-Desktop` latest release and opens the GitHub Release page when an update is available.
- **Expanded Automated Tests & CI:** Added `tests/Run-EngineManagerTests.ps1` (`EngineManagerTests.cs`) and expanded `tests/Test-Installer.ps1` in `.github/workflows/release.yml`.

## [1.0.0] - 2026-12-05

### Added
- Standalone Windows x64 WinForms + Microsoft Edge WebView2 desktop client (`PDFMathTranslate-Desktop.exe`).
- Automatic hidden-console backend lifecycle management (`pdf2zh.exe --gui --server-port 7860`) using unnamed Windows Job Objects.
- Safe process ownership, single-instance enforcement, close-to-tray protection, session/server logging, and automated installer with SHA-256 verification.
