# Translation Engine Update, Compatibility & Rollback Guide (v2.0.0)

## 1. Version Management Architecture

PDFMathTranslate Desktop tracks four versions independently:

| Version | Source | Description |
|---|---|---|
| **Desktop App Version** | `engine-manifest.json` / `VERSION` | Version of the desktop app (`v2.0.0`). |
| **Installed Engine Version** | `runtime\active-engine.json` & runtime `METADATA` | Active `pdf2zh-next` + `BabelDOC` installed on this PC. |
| **Stable Engine Version** | `engine-manifest.json` | Recommended version verified for compatibility (`v2.10.2 / BabelDOC v0.7.1`). |
| **Latest Engine Version** | Official GitHub Releases API (cached 24h) | Latest non-draft, non-prerelease upstream release with a compatible Windows x64 `with-assets` archive. |

Installed engines live in versioned subdirectories under `%LOCALAPPDATA%\PDFMathTranslate-Desktop\runtime\versions\<tag>\pdf2zh\`, while `runtime\active-engine.json` records the active engine and previous known-good version for rollback.

## 2. Compatibility Policy & Native UI Bridge Check

| Status | Meaning |
|---|---|
| **Compatible** | Explicitly verified against PDFMathTranslate Desktop in `engine-manifest.json`. Recommended default. |
| **Unverified** | Newer or older official upstream release not yet validated against this desktop release. Shown with a warning before installation; still probed before activation. |
| **Incompatible** | Known breaking changes with this desktop version. |

In **v2.0.0**, the **Engine (`번역 엔진`)** page also displays **Native UI Bridge Compatibility (`자체 UI 호환(브리지)`)** via `pmt_bridge.py --mode selftest` / `describe`. If a future upstream engine breaks native bridge compatibility, you can either roll back to the previous engine or temporarily use the opt-in **Legacy WebUI** screen.

## 3. Safe Update, Rollback & Cleanup Procedure

1. Open **Engine (`번역 엔진`)** in the left navigation bar.
2. Click **Check for Updates (`업데이트 확인`)** to fetch official releases.
3. Choose **Install Recommended Stable (`권장 안정 버전 설치`)**, **Install Latest (`최신 정식 설치`)**, or select a specific tag.
4. During installation, the app:
   - Pauses the queue and enforces `IActivityGate.EnsureIdle()` + `UpdateLock` (blocking if a translation job or Legacy WebUI session is active).
   - Downloads into `updates\staging-*`, verifies the official **SHA-256** digest (aborts if missing or mismatched), and validates ZIP paths against traversal.
   - Probes the candidate engine before switching, preserves the previous engine directory, atomically updates `runtime\active-engine.json`, and automatically rolls back if activation fails.
5. **Manual Rollback:** Click **Restore Previous Engine (`이전 엔진으로 복구`)** to switch back to the preserved previous engine.
6. **Disk Space Cleanup:** Click **Clean Up Old Engines (`구 버전 정리`)** to remove older inactive engine folders while preserving both the active and previous known-good versions and safely migrating any `pdf2zh_files` outputs beforehand.
