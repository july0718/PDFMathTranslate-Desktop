# Unified Installation, Maintenance, Storage, Diagnostics & Uninstall Guide (v1.3.0+)

## 1. Installing via `Setup.exe` (Recommended for New Users)

Download **`PDFMathTranslate-Desktop-Setup-v1.3.0-win64.exe`** from GitHub Releases and double-click it.
- **No administrator privileges required** (installs per-user under `%LOCALAPPDATA%\PDFMathTranslate-Desktop`).
- **8-Step Guided Wizard:** Welcome → License (AGPL-3.0 + Third-Party Notices) → Install Path Validation → Environment Check (Windows x64, WebView2 Runtime, VC++ x64 Runtime, Disk Space) → Translation Engine Selection (Recommended Stable default, Latest, or Local file/ZIP) → Shortcuts & Launch Options → Progress → Complete.
- **SmartScreen Notice:** Because this is an unsigned open-source build (no Authenticode certificate), Windows SmartScreen may display a warning on first launch. Always verify the official `.sha256` checksum before running.
- **Existing Installation Detection:** If PDFMathTranslate Desktop is already installed, running `Setup.exe` automatically opens the **Maintenance Manager** instead of blindly overwriting your installation.

## 2. Launching the Maintenance Manager

You can open the unified Maintenance Manager from:
1. Inside the app: **File → Installation & Maintenance Manager (`파일 → 설치 및 유지보수 관리자…`)**, or **Help → Repair / Diagnostics / Storage**.
2. Windows Settings → **Apps → Installed apps** → **PDFMathTranslate Desktop (Unofficial)** → **Modify** or **Uninstall**.
3. Independently (even if `PDFMathTranslate-Desktop.exe` is damaged or missing):
   ```powershell
   & "$env:LOCALAPPDATA\PDFMathTranslate-Desktop\PDFMathTranslate-Updater.exe" --maintenance
   ```

## 3. Maintenance Features

- **Overview & Updates:** View install path, app version, installed/stable engine versions, total disk usage, and check for updates.
- **Repair:** Restores missing or corrupted app files, shortcuts, Windows Installed Apps registration (`HKCU`), and interrupted update transactions (`--recover`) while preserving your user config and translated PDFs.
- **Storage Management:** Accurately calculates disk usage (ignoring reparse points/symlinks) and cleans temporary files, caches, old logs (keeping newest 5), and old inactive engines—while **always protecting** the active engine, rollback backup, incomplete transactions, and translated PDFs.
- **Diagnostics:** Checks OS x64, WebView2 Runtime, VC++ x64 Runtime, app files, Windows registration, active engine, port 7860, write permissions/free space, update transaction state, and GitHub API reachability. Supports copying a **sanitized report** with your Windows username stripped (`<USER>`).
- **Safe Uninstall (3 Modes):**
  1. **App Only (Default):** Removes app binaries, shortcuts, and Windows Installed Apps registration. Preserves translation engine, user config, and translated PDFs.
  2. **App + Engine:** Safely copies any translated PDFs out of `runtime\...\pdf2zh_files` to a timestamped folder in `Documents` (verifying every file) before removing the engine.
  3. **Custom Full:** Individual checkboxes for engine, backups, cache, logs, WebView2 profile, and engine-folder PDFs. Shared `%USERPROFILE%\.config\pdf2zh\` is **never** auto-deleted.
