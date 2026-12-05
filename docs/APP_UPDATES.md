# Desktop App Self-Update & Recovery Guide (v1.2.0+)

## 1. Desktop App Update vs. Translation Engine Update

PDFMathTranslate Desktop manages **two independent update channels**:

| Channel | Menu | What Gets Replaced | What Is Preserved |
|---|---|---|---|
| **Desktop App Update** (`v1.2.0+`) | **Help → Check Desktop App Updates** | `PDFMathTranslate-Desktop.exe`, `PDFMathTranslate-Updater.exe`, WebView2 DLLs, `engine-manifest.json`, licenses & docs | `runtime/versions/`, `active-engine.json`, translated PDFs, WebView2 profile, logs, shortcuts, `%USERPROFILE%\.config\pdf2zh\config.v3.toml` |
| **Translation Engine Update** (`v1.1.0+`) | **Translation Engine → Version Info & Management** | Versioned `pdf2zh-next` / `BabelDOC` under `runtime/versions/<tag>/` | Desktop App EXE, previous engine version, user config, WebView2 profile |

Updating the Desktop App **never** automatically replaces your installed translation engine.

## 2. How Self-Update Works

1. The app checks official `july0718/PDFMathTranslate-Desktop` GitHub Releases in the background (24-hour cache; Draft and Pre-release builds are excluded) and notifies you if a newer version is available.
2. No download or installation occurs without your explicit confirmation.
3. When you click **Download and Update (`다운로드 및 업데이트`)**:
   - Checks for active downloads, active Gradio translations, external servers, or concurrent updates (`UpdateLock` mutex).
   - Downloads the official Windows x64 ZIP over HTTPS, verifies file size and mandatory **SHA-256** checksum (from GitHub Asset Digest or `.sha256` companion asset), extracts safely with path-traversal and size limits, and validates required files and EXE `FileVersion`.
   - Copies `PDFMathTranslate-Updater.exe` to a temporary runner (`updates/app/runner/`) so the running updater never overwrites itself in-place.
   - Exits the desktop app and owned backend cleanly (`ExitForAppUpdate`).
   - `PDFMathTranslate-Updater.exe` backs up the existing app files to `backups/app/v<prev>/`, writes persistent transaction state (`updates/app/update-state.json`), replaces only the explicit app file list, updates `desktop-install.json` while preserving engine metadata, and launches the new app with `--verify-update`.
   - The new app writes a startup handshake (`OK|<version>`) after single-instance, WebView2, and backend initialization. Only then is the update committed.

> **Security Note:** SHA-256 verifies file integrity against the official GitHub Release. It does **not** replace Authenticode code signing.

## 3. Automatic Rollback & Manual Recovery

- **Automatic Rollback:** If file replacement, process launch, or startup handshake verification fails, `PDFMathTranslate-Updater.exe` automatically restores all backed-up files from `backups/app/v<prev>/` and relaunches the previous version.
- **Crash / Power-Loss Recovery:** If the PC restarts or the updater is terminated mid-update (`State = Replacing` or `Verifying`), the next startup of `PDFMathTranslate-Desktop.exe` detects the incomplete transaction in `updates/app/update-state.json` and automatically restores from `backups/app/v<prev>/`.
- **Manual Rollback:** Open **Help → Check Desktop App Updates** and click **Restore Previous Version (`이전 버전 복구`)**.
- **Independent CLI Recovery (if `PDFMathTranslate-Desktop.exe` itself is missing or damaged):**
  Run from PowerShell or Command Prompt:
  ```powershell
  & "$env:LOCALAPPDATA\PDFMathTranslate-Desktop\PDFMathTranslate-Updater.exe" --recover --install-root "$env:LOCALAPPDATA\PDFMathTranslate-Desktop"
  ```
- **Manual Recovery (if auto-recovery fails):**
  1. Exit any running `PDFMathTranslate-Desktop.exe`.
  2. Open `%LOCALAPPDATA%\PDFMathTranslate-Desktop\backups\app\v<prev>\`.
  3. Copy its files back into `%LOCALAPPDATA%\PDFMathTranslate-Desktop\`.
  4. Check `%LOCALAPPDATA%\PDFMathTranslate-Desktop\logs\app-updates.log` for details.

## 4. Upgrading from v1.0.0 or v1.1.0 to v1.2.0

Because `v1.0.0` and `v1.1.0` did not include `PDFMathTranslate-Updater.exe`, upgrading to `v1.2.0` requires one manual upgrade via the installer:

1. Exit PDFMathTranslate Desktop completely (**File → Exit…**).
2. Download and extract `PDFMathTranslate-Desktop-v1.2.0-win64.zip`.
3. Double-click `Install.cmd` and confirm the upgrade (or run `.\Install.ps1 -Upgrade -NonInteractive`).
4. Starting from `v1.2.0`, future desktop app updates can be installed directly from inside the app.
