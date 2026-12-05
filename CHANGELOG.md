# Changelog

All notable changes to **PDFMathTranslate Desktop** will be documented in this file.

## [1.3.0] - 2026-12-06

### Added
- **Single-File Setup Wizard (`PDFMathTranslate-Desktop-Setup-v1.3.0-win64.exe`):**
  - 8-step WinForms installation wizard (Welcome, License/Notices, Install Path validation, Environment Check for Windows x64/WebView2/VC++ x64/Disk, Engine Selection, Options, Progress, Complete) embedding the verified release payload ZIP.
  - Automatically detects existing installations and opens the Maintenance Manager instead of blindly overwriting.
  - Supports `--silent` CLI switches for scripted install, repair, and uninstall.
- **Unified Maintenance Manager GUI (`src/MaintenanceCore.cs`, `src/MaintenanceDialog.cs`, integrated into `PDFMathTranslate-Updater.exe`):**
  - Integrated into `PDFMathTranslate-Updater.exe` (`--maintenance`, `--uninstall`, `--repair`, `--diagnostics`, `--storage`, `--recover`) for 100% compatibility with v1.2.0 self-update `ExplicitAppFiles` and independent recovery even if `PDFMathTranslate-Desktop.exe` is damaged.
  - **Windows Installed Apps Registration (HKCU):** Registers `DisplayName`, `DisplayVersion`, `Publisher` (explicitly marked Unofficial), `InstallLocation`, `DisplayIcon`, `UninstallString`, `QuietUninstallString`, and `ModifyPath`, keeping `DisplayVersion` synchronized across updates.
  - **Repair:** Restores app files, shortcuts, HKCU registration, and interrupted update transactions while preserving user config and translated PDFs.
  - **Storage Management:** Safe directory size analysis (reparse-point safe) and cleanup of temp/cache, old logs, and old inactive engines while protecting active engine, rollback backups, incomplete transactions, and translated PDFs.
  - **Diagnostics:** Checks 10 core environment/health indicators with `OK`/`Warning`/`Error` status and sanitized report export (strips Windows username).
  - **Safe Uninstall (3 Modes):** App Only (default), App + Engine (safely preserves translated PDFs to `Documents` before deleting engine), and Custom Full (protects shared `%USERPROFILE%\.config\pdf2zh`).
- **Zero Console Window Popups:** All user-facing operations (Setup.exe installation, app launch, PDF translation backend & Python child processes, app/engine updates, repair, and uninstall) run without displaying CMD, PowerShell, or Python console windows while streaming progress/errors to the GUI and preserving full log files (`logs/setup-*.log`, `logs/desktop-*.log`, `logs/server-*.log`, `logs/app-updates.log`).
- **Expanded Tests & CI:** Added `tests/Run-MaintenanceTests.ps1`, `tests/Test-Setup.ps1`, and `tests/Test-NoConsoleWindows.ps1` in `.github/workflows/release.yml` to publish all 4 artifacts (`Setup.exe`, `ZIP`, and `.sha256` files).

## [1.2.0] - 2026-12-06

### Added
- **Desktop App Self-Update (`src/AppUpdateManager.cs`, `src/AppUpdateDialog.cs`, `src/Updater.cs`, `src/UpdateCoordinator.cs`):**
  - Independent `PDFMathTranslate-Updater.exe` helper compiled alongside `PDFMathTranslate-Desktop.exe` with synchronized `AssemblyVersion` / `AssemblyFileVersion` from `VERSION`.
  - Automatic 24-hour cached background check and manual check against `july0718/PDFMathTranslate-Desktop` GitHub Releases (excluding Draft, Pre-release, and `Source code` archives; supporting both GitHub Asset SHA-256 Digest and `.sha256` companion files).
  - Dedicated Desktop App Update GUI showing current/latest version, release date, download size, Release Notes, progress bar, integrity status, cancellation, update log viewer, and manual rollback.
  - Safe update pipeline: mandatory SHA-256 check, disk-space check, ZIP path-traversal / reparse-point / 100 MB cap enforcement, EXE `FileVersion` check, temporary copy execution of `PDFMathTranslate-Updater.exe` (supporting updater self-replacement), explicit app-file-only backup & replacement, `--verify-update` startup handshake, automatic rollback on failure, and interrupted-transaction recovery on startup.
  - Cross-process `UpdateLock` mutex preventing concurrent App updates, Engine updates, and duplicate updaters.
  - Dedicated `ExitForAppUpdate` clean shutdown path (bypasses close-to-tray and stops owned backend cleanly).
- **Installer & CI Upgrades:**
  - `installer/Install.ps1` now installs/upgrades `PDFMathTranslate-Updater.exe` and supports safe `v1.0.0 → v1.2.0` and `v1.1.0 → v1.2.0` upgrades preserving engines, user outputs, logs, WebView2 profile, and `config.v3.toml`.
  - Added `tests/AppUpdateTests.cs` & `tests/Run-AppUpdateTests.ps1` (mock `v1.2.0 → v1.2.1` self-update, handshake, automatic & manual rollback, crash recovery, concurrency lock) and version consistency / ZIP audit steps to `.github/workflows/release.yml`.
  - Added [docs/APP_UPDATES.md](docs/APP_UPDATES.md).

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
