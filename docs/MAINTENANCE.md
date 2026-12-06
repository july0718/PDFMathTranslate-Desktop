# Unified Installation, Maintenance, Storage, Diagnostics & Uninstall Guide (v2.0.0)

## 1. Installing via `Setup.exe` (Recommended for New Users)

Download **`PDFMathTranslate-Desktop-Setup-v2.0.0-win64.exe`** from GitHub Releases and double-click it.
- **No administrator privileges required** (installs per-user under `%LOCALAPPDATA%\PDFMathTranslate-Desktop`).
- **8-Step Guided Wizard:** Welcome → License (AGPL-3.0 + Third-Party Notices) → Install Path Validation → Environment Check (Windows x64, WebView2 Runtime, VC++ x64 Runtime, Disk Space) → Translation Engine Selection (Recommended Stable default, Latest, or Local file/ZIP) → Shortcuts & Launch Options → Progress (includes app-local `.NET 10.0.15` runtime provisioning) → Complete.
- **SmartScreen Notice:** Because this is an unsigned open-source build (no Authenticode certificate), Windows SmartScreen may display a warning on first launch. Verify the official `.sha256` checksum before running.
- **Existing Installation Detection:** If PDFMathTranslate Desktop is already installed, running `Setup.exe` automatically opens the **Maintenance Manager** instead of blindly overwriting your installation.

## 2. Launching Maintenance Features

In **v2.0.0**, storage analysis, sanitized environment diagnostics, and app updates are integrated directly into the WPF app under **Updates & Maintenance (`업데이트·유지보수`)**, and you can also launch the independent `net48` **Maintenance Manager** (`PDFMathTranslate-Updater.exe`) at any time:
1. Inside the app: **Updates & Maintenance → Maintenance · Storage · Diagnostics (`유지보수 · 저장공간 · 진단`)** → **Open Maintenance Manager (`--maintenance`)** (or direct `--repair`, `--diagnostics`, `--storage` buttons).
2. Windows Settings → **Apps → Installed apps** → **PDFMathTranslate Desktop (Unofficial)** → **Modify** or **Uninstall**.
3. Independently from PowerShell/CMD (works even if `PDFMathTranslate-Desktop.exe` or `.NET 10` is damaged):
   ```powershell
   & "$env:LOCALAPPDATA\PDFMathTranslate-Desktop\PDFMathTranslate-Updater.exe" --maintenance
   ```

## 3. Maintenance Features

- **Overview & Updates:** View install path, app version (`v2.0.0`), installed/stable engine versions, total disk usage, and launch updates or rollback.
- **Repair:** Restores missing or corrupted app files, app-local `.NET 10.0.15` runtime, shortcuts, Windows Installed Apps registration (`HKCU`), and interrupted update transactions (`--recover`) while preserving `userdata\`, user config, and translated PDFs.
- **Storage Management:** Accurately calculates disk usage across `app\`, `dotnet\`, `runtime\`, `userdata\`, `backups\`, `logs\`, and `WebView2\` (ignoring reparse points/symlinks) and cleans temporary files, caches, old logs (keeping newest 5), and old inactive engines—while **always protecting** the active engine, rollback backup, incomplete transactions, `userdata\`, and translated PDFs (migrating `pdf2zh_files` safely before deleting old engines).
- **Diagnostics:** Checks OS x64, WebView2 Runtime, VC++ x64 Runtime, app-local `.NET 10.0.15`, app files, Windows registration, active engine, port 7860, write permissions/free space, update transaction state, and GitHub API reachability. Supports copying a **sanitized report** with your Windows username stripped (`<USER>`).
- **Safe Uninstall (3 Modes):** Requires `IActivityGate.EnsureIdle()` + `UpdateLock`.
  1. **App Only (Default):** Removes app binaries, `dotnet\`, shortcuts, and Windows Installed Apps registration. Preserves `runtime\` engine, `userdata\` (`settings.json`, `secrets.dat`, `jobs.db`, glossaries), user config, and translated PDFs.
  2. **App + Engine:** Safely copies any translated PDFs out of `runtime\...\pdf2zh_files` to a timestamped folder in `Documents` (verifying every file) before removing the engine.
  3. **Custom Full:** Individual checkboxes for engine, `userdata\`, backups, cache, logs, WebView2 profiles, and engine-folder PDFs. Shared `%USERPROFILE%\.config\pdf2zh\` is **never** auto-deleted.
