# Translation Engine Update, Compatibility & Rollback Guide

## 1. Version Management Architecture

Starting in **v1.1.0**, PDFMathTranslate Desktop tracks four versions independently:

| Version | Source | Description |
|---|---|---|
| **Desktop App Version** | `engine-manifest.json` / `VERSION` | Version of `PDFMathTranslate-Desktop.exe` (currently `v1.1.0`). |
| **Installed Engine Version** | `runtime/active-engine.json` & runtime `METADATA` | Active `pdf2zh-next` + `BabelDOC` installed on this PC. |
| **Stable Engine Version** | `engine-manifest.json` | Recommended version verified for compatibility (`v2.10.2 / BabelDOC v0.7.1`). |
| **Latest Engine Version** | Official GitHub Releases API (cached 24h) | Latest non-draft, non-prerelease upstream release with a compatible Windows x64 `with-assets` archive. |

Installed engines live in versioned subdirectories under `%LOCALAPPDATA%\PDFMathTranslate-Desktop\runtime\versions\<tag>\pdf2zh\`, while `runtime\active-engine.json` records the active engine and previous known-good version for rollback.

## 2. Compatibility Policy

| Status | Meaning |
|---|---|
| **Compatible** | Explicitly verified against PDFMathTranslate Desktop in `engine-manifest.json`. Recommended default. |
| **Unverified** | Newer or older official upstream release not yet fully validated against this desktop release. Shown with a warning before installation; still probed on an isolated port before activation. |
| **Incompatible** | Known breaking changes with this desktop version. |

A simple server startup probe does **not** automatically promote an `Unverified` version to `Compatible`.

## 3. Safe Update & Rollback Procedure

1. Open **Translation Engine → Version Info & Management (`번역 엔진 → 버전 정보 및 관리…`)**.
2. Click **Check for Updates (`업데이트 확인`)** to fetch official releases.
3. Choose **Install Stable (`안정 버전 설치`)**, **Install Latest (`최신 버전 설치`)**, or pick a specific version from the dropdown.
4. During installation, the app:
   - Blocks updates if a PDF download is active or if attached to an external `pdf2zh` server.
   - Downloads into `updates/staging-*`, verifies the official **SHA-256** digest (aborts if missing or mismatched), and validates ZIP paths against traversal.
   - Launches the candidate engine on an **isolated temporary localhost port** to verify `/config` readiness before touching your active server.
   - Preserves the previous engine directory and updates `runtime/active-engine.json`.
   - Automatically rolls back to the previous engine if startup fails.
5. **Manual Rollback:** Click **Restore Previous Version (`이전 버전 복구`)** at any time to switch back to the preserved previous engine.
6. **Disk Space Cleanup:** Click **Clean Up Old Engines (`오래된 엔진 정리`)** to delete older cached versions while preserving both the active and previous known-good versions.

## 4. Upgrading from v1.0.0 to v1.1.0

1. Fully exit PDFMathTranslate Desktop v1.0.0 (**App → Exit…**).
2. Extract `PDFMathTranslate-Desktop-v1.1.0-win64.zip` and double-click `Install.cmd` (or run `.\Install.ps1 -Upgrade -NonInteractive`).
3. The installer detects your existing `v1.0.0` installation, migrates `runtime\pdf2zh` into `runtime\versions\v2.10.2\pdf2zh`, writes `runtime\active-engine.json`, and updates the desktop executable without deleting your translated PDFs (`pdf2zh_files`), logs, WebView2 profile, or `%USERPROFILE%\.config\pdf2zh\config.v3.toml`.
