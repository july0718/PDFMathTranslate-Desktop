# PDFMathTranslate Desktop

[한국어 문서 (README_ko.md)](README_ko.md)

> **Unofficial Project Notice:** **PDFMathTranslate Desktop** is an **unofficial** Windows desktop client for [PDFMathTranslate-next](https://github.com/PDFMathTranslate-next/PDFMathTranslate-next) and [BabelDOC](https://github.com/funstory-ai/BabelDOC). It is not affiliated with, endorsed by, or maintained by the upstream authors. This project does not modify the upstream translation engine—it invokes the official engine cleanly on Windows with a native desktop UI.

---

## Overview

**PDFMathTranslate Desktop v2.0.0** provides a native Windows fluent desktop interface (WPF + WPF-UI on an app-local `.NET 10.0.15` runtime) for `pdf2zh-next` and `BabelDOC`. It replaces the embedded Gradio web page with a direct stdio bridge, multi-document translation queue, built-in high-performance PDF viewer, encrypted DPAPI API-key storage, CSV glossary manager, and unified in-app engine/update/maintenance tools—while preserving seamless `v1.3.0 → v2.0.0` in-place upgrades, rollback back to `v1.3.0`, and an opt-in Legacy WebUI mode.

## Key Features (v2.0.0)

- **Native Windows Desktop UI (WPF + WPF-UI):** Dedicated screens for **Translate**, **Queue**, **History**, **PDF Viewer**, **Glossary**, **Settings**, **Engine**, **Updates & Maintenance**, and opt-in **Legacy WebUI**—with zero console popups (`RE-06`) and keyboard shortcut support (`Ctrl+Enter` to start translation).
- **Direct Python Stdio Bridge (Zero Open Network Ports by Default):** Drives the official `pdf2zh-next` / `BabelDOC` engine over anonymous stdio pipes inside a `KILL_ON_JOB_CLOSE` Windows Job Object. Avoids default `0.0.0.0:7860` LAN binding and never modifies `%USERPROFILE%\.config\pdf2zh\config.v3.toml`.
- **Multi-Document Queue, SQLite History & Crash Recovery:** Drag-and-drop multiple PDFs or folders, reorder priorities, pause/cancel/retry jobs, persist job history and glossary references in `userdata\jobs.db`, and recover interrupted jobs cleanly.
- **Built-in PDF Viewer (PDF.js 6.5.438 + WebView2):** Single-document and side-by-side comparison views with synchronized scrolling, full-text search, zoom presets, instant Source/Mono/Dual switching, strict CSP, and an isolated viewer profile (`userdata\WebView2Viewer`).
- **24-Provider Dynamic Settings & DPAPI Secret Protection:** Auto-discovers all 24 engine providers (`--mode describe`), encrypts API keys via Windows DPAPI (`userdata\secrets.dat`), redacts secrets (`sk-`, `AIza`, `Bearer`, KV/query/registered keys) and `<USER>` paths in logs, and supports opt-in read-only import from `config.v3.toml`.
- **Glossary Manager & Advanced Options:** Create, edit, validate, and attach CSV glossaries per job, and configure all supported BabelDOC/pdf2zh-next options (rate limiting, compatibility mode, OCR/layout/formula controls).
- **Unified Engine, App Update & Maintenance Lifecycle:** Manage engine versions, app updates, storage cleanup, sanitized diagnostics, and safe uninstall inside the app or via the independent `net48` `PDFMathTranslate-Updater.exe`. Cross-process `ActivityRegistry` (`EnsureIdle`) blocks updates/uninstalls while translations or Legacy WebUI are active.
- **Seamless `v1.3.0 → v2.0.0` Upgrade & Rollback:** Existing `v1.3.0` users can update in-place with automatic SHA-512-verified `.NET 10.0.15` runtime provisioning, automatic rollback on handshake failure, and one-click manual rollback back to `v1.3.0`.
- **Opt-In Legacy WebUI Mode:** Launch the original Gradio WebUI on demand in a separate window (isolated `WebView2` profile) with explicit network-binding consent and immediate server teardown when closed.

## Supported OS & System Requirements

- **OS:** Windows 10 (x64) or Windows 11 (x64)
- **Runtime:**
  - **.NET 10.0.15 Windows Desktop Runtime:** Provisioned automatically as a private app-local runtime (`<installRoot>\dotnet\`) verified by SHA-512—no global .NET installation or admin rights required.
  - **.NET Framework 4.8** (built into Windows 10/11 — powers the root launcher stub, Setup wizard, and independent Updater/Maintenance tool).
  - [Microsoft Edge WebView2 Runtime](https://developer.microsoft.com/en-us/microsoft-edge/webview2/) (pre-installed on Windows 11 and most updated Windows 10 PCs; used by the built-in PDF viewer and optional Legacy WebUI).
  - Microsoft Visual C++ Redistributable 2015–2022 (x64) — required by the upstream Python/native engine ([official Microsoft download](https://aka.ms/vs/17/release/vc_redist.x64.exe)).
- **Disk Space:** ~1.7 GB free space (app + private `.NET 10` runtime + official `with-assets` engine archive, fonts, and layout model).
- **Compatible Upstream Engine:** `PDFMathTranslate-next v2.10.2` with `BabelDOC v0.7.1` (`pdf2zh-v2.10.2-BabelDOC-v0.7.1-with-assets-win64.zip`).

## Download & Installation

### Option A: Single-File Setup Wizard (Recommended for New Users)
1. Download **`PDFMathTranslate-Desktop-Setup-v2.0.0-win64.exe`** from the [Releases](../../releases) page (and verify its `.sha256` checksum).
2. Double-click the Setup EXE and follow the 8-step installation wizard. No administrator privileges are required.
   *(Note: This open-source build is not Authenticode code-signed, so Windows SmartScreen may show a warning on first run.)*

### Option B: In-App Update for Existing `v1.2.0` / `v1.3.0` Users
1. Open **Help → Check Desktop App Updates** inside your installed `v1.2.0`/`v1.3.0` app.
2. Confirm the update to `v2.0.0`. Your translation engine, translated PDFs, `WebView2` profile, logs, and `config.v3.toml` are preserved automatically, and a `v1.3.0` rollback backup is retained.

### Option C: Portable ZIP / Scripted Install
1. Download **`PDFMathTranslate-Desktop-v2.0.0-win64.zip`** from [Releases](../../releases) and extract all files to a temporary folder.
2. Double-click **`Install.cmd`** (or run `.\Install.ps1 -AutoDownload -NonInteractive`).

For detailed installer and CLI options, see [docs/INSTALL.md](docs/INSTALL.md).

## Translation Services & `SiliconFlowFree`

- **Default Quick Start:** `SiliconFlowFree` is pre-configured as the default profile—select source/target languages (e.g., `English` → `Korean`), drop a PDF file, and click **Start Translation** (or press `Ctrl+Enter`). No API key is required.
- **Additional Providers (24 Services):** Add profiles for `OpenAI`, `DeepL`, `Gemini`, `DeepSeek`, `Ollama`, `OpenAICompatible`, etc. under **Settings → Translation Services**. Keys are encrypted locally with Windows DPAPI (`userdata\secrets.dat`).
- **Importing Legacy Settings:** Under **Settings → Import Legacy Settings**, you can preview and selectively import non-secret fields and checked API keys from `%USERPROFILE%\.config\pdf2zh\config.v3.toml` without modifying the original file.

> **Important Notice on External Translation Services:**
> - Cloud services (`SiliconFlowFree`, OpenAI, DeepL, Gemini, etc.) send extracted PDF text over the internet. Use a local engine (e.g., Ollama) for confidential documents.
> - Free services such as `SiliconFlowFree` are third-party operated and subject to rate limits or downtime; unlimited usage or completion of very large PDFs is not guaranteed.

### Mono PDF vs. Dual (Bilingual) PDF Output
- **Mono PDF (`*.mono.pdf`):** Replaces original text with translated text while preserving layout, figures, and mathematical formulas.
- **Dual PDF (`*.dual.pdf`):** Places original and translated pages side-by-side or interleaved for cross-checking formulas and terminology.

## User Configuration & Data Paths

| Item | Default Path |
|---|---|
| Application & Runtime Install Dir | `%LOCALAPPDATA%\PDFMathTranslate-Desktop` |
| v2 App Binaries & PDF.js Viewer | `%LOCALAPPDATA%\PDFMathTranslate-Desktop\app\2.0.0\` |
| Private App-Local `.NET 10` Runtime | `%LOCALAPPDATA%\PDFMathTranslate-Desktop\dotnet\` |
| Versioned Translation Engines | `%LOCALAPPDATA%\PDFMathTranslate-Desktop\runtime\versions\<tag>\pdf2zh\` |
| v2 User Data (`settings.json`, `secrets.dat`, `jobs.db`, `glossaries\`, `logs\`, `WebView2Viewer\`) | `%LOCALAPPDATA%\PDFMathTranslate-Desktop\userdata\` |
| Lifecycle / Updater Logs | `%LOCALAPPDATA%\PDFMathTranslate-Desktop\logs\` |
| Legacy WebUI Profile (opt-in only) | `%LOCALAPPDATA%\PDFMathTranslate-Desktop\WebView2\` |
| Upstream `pdf2zh` Legacy Config (read-only in v2) | `%USERPROFILE%\.config\pdf2zh\config.v3.toml` |

## Updating, Maintenance & Uninstalling

- **Updates & Rollback:** Open **Updates & Maintenance (`업데이트·유지보수`)** inside the app, or see [docs/APP_UPDATES.md](docs/APP_UPDATES.md) and [docs/ENGINE_UPDATES.md](docs/ENGINE_UPDATES.md).
- **Repair, Storage, Diagnostics & Safe Uninstall (3 Modes):** Use **Updates & Maintenance → Maintenance · Storage · Diagnostics**, Windows Settings → **Installed Apps**, or run `PDFMathTranslate-Updater.exe --maintenance`. See [docs/MAINTENANCE.md](docs/MAINTENANCE.md).

## Verification Status & Known Limitations (v2.0.0)

- **Verified:**
  - Full Windows x64 build (0 warnings / 0 errors), version consistency, `MIG-02` package rules (`23.47 MB` uncompressed / `100 MB` limit), and CI smoke tests.
  - Automated suites: `.NET` xUnit (`229/229`), Python bridge (`12/12`), legacy suites (`LEG-01`–`LEG-06` + `HkcuGuard`), and zero-console verification (`RE-06`).
  - Profile-isolated real-engine bridge tests (`IT-BR-02`–`09`, `RE-01`, `RE-04` invalid key, `RE-05` userdata preservation across update/rollback) with host `config.v3.toml` SHA-256 unchanged.
  - Performance measurements: 1,000-page PDF first render `206 ms` (`PT-01`), page jump `184.4 ms` (`PT-02`), compare-mode WebView2 memory `479.9 MB` private (`PT-03`), cold start avg `2,264.7 ms` / max `2,789 ms` (`PT-04`).
  - Isolated packaged UI verification (`UI-10`, `MIG-05` rollback to `v1.3.0` + live `LEG-07` legacy translation) and Windows Sandbox migration tests (`MIG-01/03/05/07`).
- **Partial / Unverified Limitations:**
  - **`UI-12` (Localization — Partial):** Runtime `ko`/`en` resource switching (`Strings.{ko,en}.resx`, zero missing keys) updates all 9 main navigation items live; interior static labels/descriptions on sub-pages remain in Korean in `v2.0.0` and will expand to full English in a follow-up minor release.
  - **`RE-02` (300–500 page large-document real translation):** Not executed due to free external API limits and runtime duration.
  - **`RE-03` (≥ 60-minute continuous UI soak test):** Not executed as a 60-minute live soak run.
  - **RC Pre-Release Final Checks (`MIG-01` final package, `RE-07` clean Windows Sandbox fresh `Setup.exe` install + translation, `RE-08` real GitHub-hosted failure rollback):** Executed during RC validation prior to final `v2.0.0` release.

## Building from Source

Requirements: Windows x64, `.NET 10 SDK` (see `global.json`), `.NET Framework 4.8` targeting pack, PowerShell 5.1+ or PowerShell 7+, and Python 3.13 (for bridge unit tests).

```powershell
# 1. Build all projects (net48 tools + net10 WPF app + PDF.js restore)
.\scripts\Build.ps1

# 2. Run automated .NET, Python bridge, and legacy test suites
dotnet test PDFMathTranslate-Desktop.sln -c Release --no-build --filter "Category!=RealEngine"
python -I -X utf8 -B -m unittest discover -s tests/Bridge.Tests -v
.\tests\legacy\Run-AppUpdateTests.ps1

# 3. Create verified release ZIP, Setup.exe, and SHA-256 checksums in dist\
.\scripts\Package.ps1
```

## License & Upstream Credits

- **PDFMathTranslate Desktop** is licensed under the **GNU Affero General Public License v3.0 (AGPL-3.0)**. See [LICENSE](LICENSE).
- All bundled and downloaded third-party components and licenses are detailed in [THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md).
- **Upstream Projects:**
  - [PDFMathTranslate-next](https://github.com/PDFMathTranslate-next/PDFMathTranslate-next) (AGPL-3.0)
  - [BabelDOC](https://github.com/funstory-ai/BabelDOC) (AGPL-3.0)
  - [PDF.js](https://github.com/mozilla/pdf.js) (Apache-2.0)
  - [WPF UI](https://github.com/lepoco/wpfui) (MIT) & [Microsoft Edge WebView2 SDK](https://www.nuget.org/packages/Microsoft.Web.WebView2) (BSD-3-Clause)
