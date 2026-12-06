# Changelog

All notable changes to **PDFMathTranslate Desktop** will be documented in this file.

## [2.0.0] - 2026-12-06

### Added
- **Native Windows Desktop UI (WPF + WPF-UI on App-Local .NET 10.0.15):**
  - Replaced the embedded Gradio web page with a native fluent desktop application (`app/2.0.0/PDFMathTranslate.App.exe`) launched via the compatible `net48` root stub (`PDFMathTranslate-Desktop.exe`).
  - Automatic private `.NET 10.0.15` Windows Desktop Runtime provisioning (`dotnet\`) verified by SHA-512 pinned in `engine-manifest.json` (no global .NET installation or admin rights required).
- **Direct Python Stdio Bridge (`backend/pmt_bridge/`):**
  - Drives the official `pdf2zh-next` (`v2.10.2`) and `BabelDOC` (`v0.7.1`) engine directly over anonymous stdio pipes with `CREATE_NO_WINDOW` and `KILL_ON_JOB_CLOSE` Job Objects—no open TCP port (`0.0.0.0:7860`) in the default path, and never modifies `%USERPROFILE%\.config\pdf2zh\config.v3.toml`.
  - Structured JSON Lines protocol (`selftest`, `describe`, `import-config`, `serve`), real-time progress streaming, graceful cancellation within 10 s, and deterministic error classification (`EngineErrorClassifier` / `error-patterns.json`).
- **Multi-Document Queue, SQLite History & Crash Recovery (`userdata\jobs.db`):**
  - Drag-and-drop multiple PDFs or folders, inspect PDF headers safely (`PdfInspector`), prioritize/pause/cancel/retry jobs, persist job history and glossary links in SQLite WAL mode, and recover interrupted jobs cleanly after unexpected termination.
  - Cross-process `ActivityRegistry` (`EnsureIdle`) prevents concurrent updates, engine swaps, or uninstalls while translation jobs or a legacy WebUI session are active.
- **Built-in PDF Viewer (`PDF.js 6.5.438` + WebView2):**
  - Single-document and side-by-side comparison views with synchronized scrolling (100 ms debounce + recursion guard), full-text search, zoom presets, and instant Source/Mono/Dual switching.
  - Strict virtual-host isolation (`https://pmt-viewer.local` / `https://pmt-doc.local/<128-bit-token>` with `Range` 206 streaming), tightened CSP, scripting disabled, external-link confirmation, and isolated viewer profile (`userdata\WebView2Viewer`).
- **24-Provider Dynamic Configuration, DPAPI Secrets & Glossary Manager:**
  - Dynamically generates provider forms from the installed engine (`--mode describe`), stores secrets encrypted via Windows DPAPI (`userdata\secrets.dat`), and redacts secrets (`sk-`, `AIza`, `Bearer`, KV/query/registered keys) and `<USER>` paths across logs and crash dialogs.
  - Opt-in read-only `config.v3.toml` import with per-secret consent checkboxes and plaintext notice.
  - Dedicated CSV Glossary manager (`GlossaryPage`) with validation, inline editing, default-enable flags, and Recycle Bin deletion.
- **Integrated Lifecycle & Opt-In Legacy WebUI:**
  - In-app **Engine**, **Updates & Maintenance** (`AppUpdatePage` + storage breakdown + sanitized diagnostics + `PDFMathTranslate-Updater.exe` launcher), and opt-in **Legacy WebUI** (`LegacyWebUiWindow`, separate `WebView2` profile, explicit network-exposure consent, immediate server teardown on window close).
- **Seamless `v1.3.0 → v2.0.0` Upgrade & Rollback:**
  - Format-3 installation receipt, per-file `app-files.json` SHA-256 verification, atomic `MigrationTransaction` preserving engines, translated PDFs, `WebView2`, `userdata`, and `config.v3.toml`, plus automatic handshake rollback (`MIG-04`) and manual rollback back to `v1.3.0` (`MIG-05`).
- **Accessibility, Packaging & Notices:**
  - Keyboard-only translation start (`Ctrl+Enter` + `AutomationProperties.Name` across views), POSIX `/` ZIP entry normalization in `scripts/Package.ps1` (fixing Windows PowerShell 5.1 compatibility with `MIG-02`), RC prerelease protection in `.github/workflows/release.yml`, and updated `THIRD_PARTY_NOTICES.md`.

### Known Limitations (v2.0.0)
- **Localization (`UI-12`, partial):** Runtime `ko`/`en` switching (`Strings.{ko,en}.resx`, zero missing keys) updates all 9 main navigation labels live; sub-page interior static labels remain in Korean and are slated for expansion in a follow-up minor update.
- **Not yet executed:** 300–500 page large-document real translation (`RE-02`) and ≥ 60-minute continuous UI soak test (`RE-03`).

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
