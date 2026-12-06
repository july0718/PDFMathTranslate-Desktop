# Desktop App Self-Update & Recovery Guide (v2.0.0)

## 1. Desktop App Update vs. Translation Engine Update

PDFMathTranslate Desktop manages **two independent update channels**:

| Channel | Where in v2.0.0 UI | What Gets Replaced | What Is Preserved |
|---|---|---|---|
| **Desktop App Update** | **Updates & Maintenance → App Updates & Recovery** (`업데이트·유지보수 → 앱 업데이트 · 복구`) | Root launcher stub (`PDFMathTranslate-Desktop.exe`), `PDFMathTranslate-Updater.exe`, `app\<version>\` WPF binaries & PDF.js viewer, `engine-manifest.json`, `app-files.json`, root compatibility WebView2 DLLs, licenses & docs | `runtime\versions\`, `active-engine.json`, `dotnet\`, `userdata\` (`settings.json`, `secrets.dat`, `jobs.db`, `glossaries\`, `WebView2Viewer\`), translated PDFs, legacy `WebView2\`, logs, shortcuts, `%USERPROFILE%\.config\pdf2zh\config.v3.toml` |
| **Translation Engine Update** | **Engine** (`번역 엔진`) | Versioned `pdf2zh-next` / `BabelDOC` under `runtime\versions\<tag>\` | Desktop App binaries, previous engine version, `userdata\`, user config, WebView2 profiles |

Updating the Desktop App **never** automatically replaces your installed translation engine.

## 2. Upgrading from v1.3.0 to v2.0.0

Existing `v1.2.0` and `v1.3.0` users can upgrade directly inside the app (**Help → Check Desktop App Updates**):

1. `v1.3.0` downloads `PDFMathTranslate-Desktop-v2.0.0-win64.zip`, verifies its mandatory SHA-256 checksum, validates size (`< 100 MB` uncompressed) and ZIP safety rules, and hands off to the staged `PDFMathTranslate-Updater.exe` runner.
2. `PDFMathTranslate-Updater.exe` verifies `app-files.json`, downloads and SHA-512-verifies the private **.NET 10.0.15 Desktop Runtime** into `dotnet\` (if offline or download fails, your `v1.3.0` installation remains 100% untouched), backs up `v1.3.0` to `backups\app\v1.3.0\`, deploys `app\2.0.0\` and the root stub, and writes a format-3 `desktop-install.json`.
3. The new `v2.0.0` app starts with `--verify-update` and writes an atomic startup handshake (`OK|2.0.0`) only after single-instance and shell initialization succeed.
4. Your existing translation engine, translated PDFs, `WebView2` profile, logs, and `%USERPROFILE%\.config\pdf2zh\config.v3.toml` remain intact.

> **Important:** Pre-release RC tags (`v2.0.0-rc.*`) are marked as GitHub **Pre-release** and are excluded from `v1.3.0` automatic update checks.

## 3. Concurrency Protection (`ActivityRegistry` + `UpdateLock`)

Before starting an app update, engine swap, repair, or uninstall in `v2.0.0`:
- The app pauses the translation queue and calls `IActivityGate.EnsureIdle()` (checking the named mutex `Local\PDFMathTranslateDesktop.Activity.<installRootHash>` and `userdata\run\activity.json`) alongside `UpdateLock`.
- Active translation jobs or an open Legacy WebUI session block updates safely with `ACTIVITY_BUSY` until finished or cancelled.

## 4. Automatic Rollback & Manual Recovery (Including v2.0.0 → v1.3.0)

- **Automatic Rollback (`MIG-04`):** If file replacement, runtime setup, process launch, or `--verify-update` handshake fails, `PDFMathTranslate-Updater.exe` automatically restores all backed-up files from `backups\app\v<prev>\` (including `v1.3.0`) and relaunches the previous version while retaining `dotnet\` for faster retries.
- **Crash / Power-Loss Recovery (`MIG-06`):** If the PC restarts or the updater stops mid-update (`State = Replacing` or `Verifying`), the next startup of `PDFMathTranslate-Desktop.exe` detects the incomplete transaction in `updates\app\update-state.json` and automatically invokes `PDFMathTranslate-Updater.exe --recover`.
- **Manual Rollback (`MIG-05`):** Open **Updates & Maintenance → App Updates & Recovery** (`업데이트·유지보수 → 앱 업데이트 · 복구`) and click **Restore Previous Version (`이전 버전으로 복구`)**. Rolling back from `v2.0.0` to `v1.3.0` restores the format-2 receipt and v1.3.0 binaries so legacy translation works immediately, while preserving `userdata\`, `dotnet\`, engines, and translated PDFs.
- **Independent CLI Recovery (works even if `PDFMathTranslate-Desktop.exe` or `.NET 10` is damaged):**
  ```powershell
  & "$env:LOCALAPPDATA\PDFMathTranslate-Desktop\PDFMathTranslate-Updater.exe" --recover --install-root "$env:LOCALAPPDATA\PDFMathTranslate-Desktop"
  ```
- **Update Logs:** Check `%LOCALAPPDATA%\PDFMathTranslate-Desktop\logs\app-updates.log` and `%LOCALAPPDATA%\PDFMathTranslate-Desktop\userdata\logs\app-*.log`.

> **Security Note:** SHA-256 and SHA-512 verify file integrity against official GitHub and Microsoft builds. They do **not** replace Authenticode code signing.
