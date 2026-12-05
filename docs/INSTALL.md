# Installation Guide

## Quick Install (Recommended)

1. Extract all files from `PDFMathTranslate-Desktop-v1.0.0-win64.zip`.
2. Double-click `Install.cmd`.
3. If no local `pdf2zh-v2.10.2-BabelDOC-v0.7.1-with-assets-win64` distribution is found, press **Enter** (`D`) to automatically download and verify the official release from GitHub.

## Command-Line Options (`Install.ps1`)

| Parameter | Description |
|---|---|
| `-SourcePath <path>` | Path to an existing `pdf2zh.exe`, extracted `pdf2zh` folder, or `with-assets-win64.zip`. |
| `-AutoDownload` | Automatically download the official upstream release when `-NonInteractive` is used and no local source is found. |
| `-InstallRoot <path>` | Custom installation folder (default: `%LOCALAPPDATA%\PDFMathTranslate-Desktop`). |
| `-DesktopDirectory <path>` | Custom Desktop shortcut directory. |
| `-StartMenuDirectory <path>` | Custom Start Menu Programs shortcut directory. |
| `-NonInteractive` | Disable interactive prompts and file dialogs (for scripted installs / CI). |
| `-SkipWebView2Check` | Skip checking the Windows Registry for WebView2 Runtime. |

## Integrity Verification

When downloading automatically, `Install.ps1` downloads from the official upstream GitHub Release URL:

- **Release:** `PDFMathTranslate-next/PDFMathTranslate-next` tag `v2.10.2`
- **Asset:** `pdf2zh-v2.10.2-BabelDOC-v0.7.1-with-assets-win64.zip`
- **Official SHA-256:** `7ac1811b0f82078a86bcce88e185efff75fc55a3752c7f9c015186e5214b3c0b`

If the computed SHA-256 hash does not match, the downloaded file is deleted immediately and installation aborts.
