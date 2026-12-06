# Installation Guide (v2.0.0)

## Option A: Single-File Setup Wizard (Recommended)

1. Download **`PDFMathTranslate-Desktop-Setup-v2.0.0-win64.exe`** (and optionally verify its `.sha256` checksum).
2. Double-click the executable and follow the 8-step installation wizard.
   - No administrator privileges are required (installs per-user under `%LOCALAPPDATA%\PDFMathTranslate-Desktop`).
   - App-local **.NET 10.0.15 Windows Desktop Runtime** (`dotnet\`) is downloaded and verified by SHA-512 automatically during setup.
   - If an existing installation is detected, Setup opens the **Maintenance Manager** instead of overwriting it.

## Option B: ZIP / Scripted Installation

1. Extract all files from **`PDFMathTranslate-Desktop-v2.0.0-win64.zip`**.
2. Double-click **`Install.cmd`** (or run `.\Install.ps1` in PowerShell).
3. If no local `pdf2zh-v2.10.2-BabelDOC-v0.7.1-with-assets-win64` distribution is found, press **Enter** (`D`) to automatically download and verify the official upstream engine from GitHub.

## Command-Line Options (`Install.ps1`)

| Parameter | Description |
|---|---|
| `-EngineChannel <Stable\|Latest\|Specific>` | Engine version channel (`Stable` is default). |
| `-EngineVersion <tag>` | Specific upstream tag to install (e.g., `v2.10.2`). |
| `-Upgrade` | Safely upgrade an existing v1.x installation in-place, preserving user files, `userdata\`, and versioned engines. |
| `-SourcePath <path>` | Path to an existing `pdf2zh.exe`, extracted `pdf2zh` folder, or `with-assets-win64.zip`. |
| `-AutoDownload` | Automatically download from GitHub when `-NonInteractive` is used and no local source is found. |
| `-InstallRoot <path>` | Custom installation folder (default: `%LOCALAPPDATA%\PDFMathTranslate-Desktop`). |
| `-DesktopDirectory <path>` | Custom Desktop shortcut directory. |
| `-StartMenuDirectory <path>` | Custom Start Menu Programs shortcut directory. |
| `-NonInteractive` | Disable interactive prompts and file dialogs (for scripted installs / CI). |
| `-SkipWebView2Check` | Skip checking the Windows Registry for WebView2 Runtime. |

## Silent Setup CLI (`PDFMathTranslate-Desktop-Setup-v2.0.0-win64.exe`)

```powershell
# Silent fresh install (with optional local engine ZIP/folder)
.\PDFMathTranslate-Desktop-Setup-v2.0.0-win64.exe --silent --install-root "$env:LOCALAPPDATA\PDFMathTranslate-Desktop"

# Silent repair / uninstall
.\PDFMathTranslate-Desktop-Setup-v2.0.0-win64.exe --silent --repair --install-root "$env:LOCALAPPDATA\PDFMathTranslate-Desktop"
.\PDFMathTranslate-Desktop-Setup-v2.0.0-win64.exe --silent --uninstall --install-root "$env:LOCALAPPDATA\PDFMathTranslate-Desktop"
```

## Integrity Verification

- **Desktop Release:** Verified via official `.sha256` checksum files and internal `app-files.json` per-file SHA-256 manifest.
- **App-Local .NET 10.0.15 Runtime:** Downloaded from `https://builds.dotnet.microsoft.com` and verified against SHA-512 hashes pinned in `engine-manifest.json`.
- **Upstream Translation Engine (`v2.10.2` / `BabelDOC v0.7.1`):**
  - **Release:** `PDFMathTranslate-next/PDFMathTranslate-next` tag `v2.10.2`
  - **Asset:** `pdf2zh-v2.10.2-BabelDOC-v0.7.1-with-assets-win64.zip`
  - **Official SHA-256:** `7ac1811b0f82078a86bcce88e185efff75fc55a3752c7f9c015186e5214b3c0b`

If any checksum fails to match, the downloaded file is deleted immediately and installation aborts.
