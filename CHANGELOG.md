# Changelog

All notable changes to **PDFMathTranslate Desktop** will be documented in this file.

## [1.0.0] - 2026-12-05

### Added
- Standalone Windows x64 WinForms + Microsoft Edge WebView2 desktop client (`PDFMathTranslate-Desktop.exe`).
- Automatic hidden-console backend lifecycle management (`pdf2zh.exe --gui --server-port 7860`) using unnamed Windows Job Objects.
- Safe process ownership: reuses an already running `pdf2zh` server without taking ownership, rejects unrelated services on port 7860 without terminating them, and terminates only the server tree started by this app.
- Single-instance enforcement: launching the app again restores and focuses the existing window.
- Close-to-tray behavior (`X` button hides window to preserve active translations) and explicit exit confirmation (`No` as default).
- Session and backend logging (`logs/desktop-*.log` and `logs/server-*.log`).
- Automated Windows installer (`Install.cmd` / `Install.ps1`) supporting:
  - Automatic reuse of existing local `pdf2zh-v2.10.2-BabelDOC-v0.7.1-with-assets-win64` folder or ZIP.
  - Automatic download of the official `PDFMathTranslate-next` `v2.10.2` release from GitHub with progress display, retry logic, and SHA-256 integrity verification.
  - Safe ZIP extraction with path-traversal protection and atomic installation into `%LOCALAPPDATA%\PDFMathTranslate-Desktop` (no administrator privileges required).
  - Microsoft Edge WebView2 Runtime detection and official installation guidance.
  - Desktop and Start Menu shortcut creation without overwriting unrelated shortcuts.
- Reproducible build (`scripts/Build.ps1`), release packaging (`scripts/Package.ps1`), automated tests (`tests/`), and GitHub Actions workflow (`.github/workflows/release.yml`).
