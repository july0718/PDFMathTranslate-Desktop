# PDFMathTranslate Desktop

[한국어 문서 (README_ko.md)](README_ko.md)

> **Unofficial Project Notice:** **PDFMathTranslate Desktop** is an **unofficial** Windows desktop client for [PDFMathTranslate-next](https://github.com/PDFMathTranslate-next/PDFMathTranslate-next) and [BabelDOC](https://github.com/funstory-ai/BabelDOC). It is not affiliated with, endorsed by, or maintained by the upstream authors. This project does not reimplement or modify the upstream translation engine—it wraps and launches the official engine and WebUI cleanly on Windows.

---

## Overview

PDFMathTranslate Desktop turns the command-line + browser-based `pdf2zh` WebUI into a standalone Windows desktop application using WinForms and Microsoft Edge WebView2. You can launch it from your Desktop or Start Menu without keeping a console window open, without manually starting or stopping the local server, and without worrying about accidentally closing an active translation.

## Key Features

- **Standalone WebView2 Desktop Window:** Runs the official PDFMathTranslate WebUI in a dedicated desktop app window (no extra browser tabs or console windows).
- **Automatic Backend Management:** Automatically launches `pdf2zh.exe --gui --server-port 7860` hidden in the background and waits until the server is ready.
- **Safe Process Ownership:** Uses unnamed Windows Job Objects so exiting the app terminates **only** the backend server tree it started. If you already had a separate `pdf2zh` server running on port 7860, the app attaches to it and leaves it running when you exit. Unrelated services on port 7860 are never terminated.
- **Single-Instance Enforcement:** Launching the shortcut again restores and focuses the existing app window instead of starting duplicates.
- **Tray Protection During Translation:** Clicking the window's `X` button hides the window to the system tray so ongoing translations and downloads continue safely. Explicit exit (`App -> Exit…` or `Ctrl+Shift+Q`, or tray menu) asks for confirmation with **No** as the default.
- **Native File Upload & Download:** Preserves WebView2's native file picker and Windows `Downloads` folder handling, plus a quick **Downloads** menu item.
- **Automatic Logging:** Saves desktop session logs (`desktop-*.log`) and backend stdout/stderr logs (`server-*.log`) for easy troubleshooting.
- **Engine Version Management & Rollback (v1.1.0):** Independently tracks Desktop App, Installed Engine, Recommended Stable (`v2.10.2 / BabelDOC v0.7.1`), and Latest upstream versions. Checks official GitHub Releases automatically (24h cache) without auto-replacing your engine, verifies SHA-256 and probes new engines on an isolated port before activation, and supports automatic & manual rollback.
- **Single-File Setup Wizard & Unified Maintenance Manager (v1.3.0):** New users can install with a single `PDFMathTranslate-Desktop-Setup-v1.3.0-win64.exe` (8-step GUI wizard, no admin rights required). After installation, manage Updates, Repair, Storage Cleanup, Environment Diagnostics, and Safe Uninstall (3 modes) from inside the app, Windows Settings → Installed Apps, or `PDFMathTranslate-Updater.exe --maintenance`.
- **Desktop App Self-Update & Rollback (v1.2.0):** Checks `july0718/PDFMathTranslate-Desktop` releases from **Help → Check Desktop App Updates**, downloads and verifies SHA-256, backs up the existing app, safely replaces only app files via standalone `PDFMathTranslate-Updater.exe`, verifies startup via handshake, and automatically rolls back on failure—while preserving your translation engine, translated PDFs, and settings.
- **Streamlined Installer:** Installs per-user under `%LOCALAPPDATA%` (no administrator rights required), supports choosing Stable / Latest / Specific engine versions or reusing local files, safely migrates existing v1.0.0/v1.1.0 installations, and detects WebView2 Runtime.

## Supported OS & System Requirements

- **OS:** Windows 10 (x64) or Windows 11 (x64)
- **Runtime:**
  - .NET Framework 4.6.2 or later (built into Windows 10/11)
  - [Microsoft Edge WebView2 Runtime](https://developer.microsoft.com/en-us/microsoft-edge/webview2/) (pre-installed on Windows 11 and most updated Windows 10 PCs)
  - Microsoft Visual C++ Redistributable 2015–2022 (x64) — required by the upstream Python/native engine if not already installed ([official Microsoft download](https://aka.ms/vs/17/release/vc_redist.x64.exe))
- **Disk Space:** ~1.5 GB free space (for the downloaded `with-assets` engine archive, extraction, fonts, and layout model)
- **Compatible Upstream Engine:** `PDFMathTranslate-next v2.10.2` with `BabelDOC v0.7.1` (`pdf2zh-v2.10.2-BabelDOC-v0.7.1-with-assets-win64.zip`)

## Download & Installation

### Option A: Single-File Setup Wizard (Recommended for New Users)
1. Download **`PDFMathTranslate-Desktop-Setup-v1.3.0-win64.exe`** from the [Releases](../../releases) page (and optionally verify its `.sha256` checksum).
2. Double-click the Setup EXE and follow the 8-step installation wizard. No administrator privileges are required.
   *(Note: This open-source build is not Authenticode code-signed, so Windows SmartScreen may show a warning on first run.)*

### Option B: Portable ZIP / Scripted Install (Also Used by In-App Self-Update)
1. Download `PDFMathTranslate-Desktop-v1.3.0-win64.zip` from the [Releases](../../releases) page.
2. Extract the entire ZIP archive to a temporary folder.
3. Double-click **`Install.cmd`** (or run `installer\Install.ps1` in PowerShell).
4. Choose your preferred installation mode (Recommended Stable is default; Latest, Specific tag, local reuse, and local ZIP are also supported). No administrator privileges are required.
5. Once finished, launch **PDFMathTranslate Desktop** from your Desktop or Start Menu.

### Automatic Download Mode (Recommended for New Users)

If you do not already have the upstream `pdf2zh` release on your PC:
- `Install.cmd` will ask whether to automatically download the official `pdf2zh-v2.10.2-BabelDOC-v0.7.1-with-assets-win64.zip` (~579 MB) from the official [PDFMathTranslate-next GitHub Release](https://github.com/PDFMathTranslate-next/PDFMathTranslate-next/releases/tag/v2.10.2).
- Press Enter (or `D`) to download automatically. The installer shows progress, retries on transient network errors, verifies the official **SHA-256** checksum, extracts safely, installs to `%LOCALAPPDATA%\PDFMathTranslate-Desktop`, and cleans up temporary download files.
- For unattended PowerShell installation:
  ```powershell
  .\Install.ps1 -AutoDownload -NonInteractive
  ```

### Reusing an Existing Upstream Distribution

If you already downloaded `pdf2zh-v2.10.2-BabelDOC-v0.7.1-with-assets-win64` (extracted folder or `.zip`):
- The installer automatically checks:
  1. The same folder as `Install.ps1`
  2. `%USERPROFILE%\Desktop\pdf2zh-v2.10.2-BabelDOC-v0.7.1-with-assets-win64\pdf2zh\pdf2zh.exe`
  3. `%USERPROFILE%\Downloads\pdf2zh-v2.10.2-BabelDOC-v0.7.1-with-assets-win64` (folder or `.zip`)
- If found, it reuses your local copy without re-downloading.
- You can also specify a custom path explicitly:
  ```powershell
  .\Install.ps1 -SourcePath "C:\path\to\pdf2zh-v2.10.2-BabelDOC-v0.7.1-with-assets-win64.zip"
  ```
  or select `B` in the interactive prompt to pick `pdf2zh.exe` or the `.zip` file via File Explorer.

For detailed installer options, see [docs/INSTALL.md](docs/INSTALL.md).

## Translation Engine & SiliconFlowFree Usage

### Configuring Translation Services
- Open **PDFMathTranslate Desktop** and choose your preferred translation service in the WebUI **Service** dropdown (e.g., `SiliconFlowFree`, `OpenAI`, `DeepL`, `Google`, `Ollama`, etc.).
- Settings and API keys configured in the WebUI are managed by `pdf2zh-next` in your standard user configuration file (`%USERPROFILE%\.config\pdf2zh\config.v3.toml`) and are preserved across app restarts.

### Using `SiliconFlowFree`
- Select **`SiliconFlowFree`** as the translation service in the WebUI, choose source language (e.g., `English`) and target language (e.g., `Korean`), upload a PDF file, and click **Translate**.
- No separate API key setup is required for `SiliconFlowFree`.

> **Important Notice on External Translation Services:**
> - When using cloud-based translation services (including `SiliconFlowFree`, OpenAI, DeepL, etc.), extracted text from your PDF is sent to the selected external service over the internet. Do not upload confidential or restricted documents to third-party cloud translators unless permitted by your organization's policy.
> - Free services such as `SiliconFlowFree` are operated by third parties and may enforce rate limits, concurrency caps, or experience temporary downtime. **Unlimited free usage or guaranteed completion of very large PDFs is not guaranteed.**

### Mono PDF vs. Dual (Bilingual) PDF Output

When translating a PDF (for example, English -> Korean), PDFMathTranslate produces two output files:
- **Mono PDF (`*.mono.pdf`) — Korean-Only PDF:** Replaces the original text with the translated Korean text while preserving the document layout, figures, and mathematical formulas. Ideal for clean reading.
- **Dual PDF (`*.dual.pdf`) — English-Korean Bilingual PDF:** Places original English pages and translated Korean pages side-by-side or interleaved so you can cross-check formulas, terminology, and original phrasing directly.

Both outputs can be downloaded directly from the WebUI to your Windows `Downloads` folder (accessible via **App -> Downloads** in the menu bar).

## User Configuration & Log Paths

| Item | Default Path |
|---|---|
| Application & Runtime Install Dir | `%LOCALAPPDATA%\PDFMathTranslate-Desktop` |
| Desktop & Backend Logs | `%LOCALAPPDATA%\PDFMathTranslate-Desktop\logs\` |
| WebView2 Browser Profile | `%LOCALAPPDATA%\PDFMathTranslate-Desktop\WebView2\` |
| Upstream `pdf2zh` User Config | `%USERPROFILE%\.config\pdf2zh\config.v3.toml` |
| Translation Cache | Managed by `pdf2zh` under `%USERPROFILE%\.cache\babeldoc` / `%USERPROFILE%\.config\pdf2zh` |

You can also open the logs folder directly from the app menu: **App -> Open Log Folder (`로그 폴더 열기`)**.

## Updating, Maintenance & Uninstalling

- **Unified Maintenance Manager (v1.3.0+):** Open **File → Installation & Maintenance Manager** (or Windows Settings → Installed Apps → **PDFMathTranslate Desktop (Unofficial)**) to manage updates, repair damaged files, inspect diagnostics, free disk space, or uninstall safely. See [docs/MAINTENANCE.md](docs/MAINTENANCE.md).
- **Existing v1.2.0 Users:** Update directly inside the app via **Help → Check Desktop App Updates** (or run `Setup.exe` / `Install.ps1 -Upgrade`).
- **Existing v1.0.0 / v1.1.0 Users:** Exit the app, then run `Setup.exe` or `Install.cmd` (`-Upgrade`) once; your engine, translated PDFs, logs, WebView2 profile, and `config.v3.toml` are preserved automatically.

## Uninstalling

1. Fully exit **PDFMathTranslate Desktop** (**App -> Exit…**).
2. Delete the installation folder:
   `%LOCALAPPDATA%\PDFMathTranslate-Desktop`
3. Delete the shortcuts from your Desktop (`PDFMathTranslate Desktop.lnk`) and Start Menu (`%APPDATA%\Microsoft\Windows\Start Menu\Programs\PDFMathTranslate Desktop.lnk`).
4. *(Optional)* If you also want to remove saved `pdf2zh` preferences and caches, delete `%USERPROFILE%\.config\pdf2zh` and `%USERPROFILE%\.cache\babeldoc`.

## Troubleshooting

- **"Microsoft Edge WebView2 Runtime is required"**: Install the official [Evergreen WebView2 Runtime](https://go.microsoft.com/fwlink/p/?LinkId=2124703), then click **App -> Reconnect (`다시 연결`)**.
- **Server fails to start (`pdf2zh.exe` exits immediately)**:
  - Check the latest `server-*.log` in **App -> Open Log Folder**.
  - Install Microsoft Visual C++ Redistributable x64 ([vc_redist.x64.exe](https://aka.ms/vs/17/release/vc_redist.x64.exe)).
- **Port 7860 is occupied by another program**: Close the other application using TCP port `7860`, then click **App -> Reconnect (`다시 연결`)**.
- **Download fails during installation**: Check your network/proxy settings or manually download `pdf2zh-v2.10.2-BabelDOC-v0.7.1-with-assets-win64.zip` from the [official upstream release](https://github.com/PDFMathTranslate-next/PDFMathTranslate-next/releases/tag/v2.10.2) and pass it with `Install.ps1 -SourcePath`.
- **First startup is slow**: The first launch of `pdf2zh` unpacks offline assets and initializes the layout model, which can take 30–120 seconds. Subsequent launches are much faster.

## Verification Status & Known Limitations

- **Verified (Real & Automated):**
  - Windows x64 build (`PDFMathTranslate-Desktop.exe` + `PDFMathTranslate-Updater.exe`), version consistency check, and release packaging.
  - Full automated test suites: `Run-BackendTests.ps1`, `Run-EngineManagerTests.ps1` (19/19), `Run-AppUpdateTests.ps1` (SemVer, Draft/Pre-release & Source code exclusion, `.sha256` resolution, rate-limit/offline, cancellation, SHA-256 & ZIP traversal rejection, concurrency lock, mock `v1.2.0 → v1.2.1` self-update + handshake + updater self-replacement, automatic rollback on broken `v1.2.2`, manual rollback, interrupted-update crash recovery), and `Test-Installer.ps1` (`v1.0.0 → v1.2.0` & `v1.1.0 → v1.2.0` migration).
- **Unverified in v1.2.0:**
  - End-to-end installation on a completely fresh (clean) Windows 10/11 PC or VM without pre-installed WebView2 Runtime or VC++ Redistributable.
  - Live end-to-end self-update against a future public GitHub Release newer than `v1.2.0` (verified against a local mock GitHub Release API and mock `v1.2.1` package).
  - Live upgrade against a future upstream `PDFMathTranslate-next` release newer than `v2.10.2`.

## Building from Source

Requirements: Windows x64 with .NET Framework 4.x (`csc.exe` included with Windows) and PowerShell 5.1+ or PowerShell 7+.

```powershell
# 1. Build PDFMathTranslate-Desktop.exe (automatically downloads Microsoft.Web.WebView2 NuGet package)
.\scripts\Build.ps1

# 2. Run automated backend & installer tests (isolated from your real installation)
.\tests\Run-BackendTests.ps1
.\tests\Test-Installer.ps1

# 3. Create the release ZIP and SHA-256 checksum in dist\
.\scripts\Package.ps1
```

## License & Upstream Credits

- **PDFMathTranslate Desktop** is licensed under the **GNU Affero General Public License v3.0 (AGPL-3.0)**. See [LICENSE](LICENSE).
- Third-party components and licenses are detailed in [THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md).
- **Upstream Projects:**
  - [PDFMathTranslate-next](https://github.com/PDFMathTranslate-next/PDFMathTranslate-next) (AGPL-3.0)
  - [BabelDOC](https://github.com/funstory-ai/BabelDOC) (AGPL-3.0)
  - [Microsoft Edge WebView2 SDK](https://www.nuget.org/packages/Microsoft.Web.WebView2) (BSD-3-Clause)
