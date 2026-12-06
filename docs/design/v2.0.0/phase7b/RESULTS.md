# Phase 7b 검증 결과 — 앱 내 엔진·업데이트·유지보수·레거시 WebUI 통합

- 작성일: 2026-12-06
- 기준 커밋: `4882c1b` (Phase 7a 승인본)
- 대상 브랜치: `develop/v2.0.0` (원격 `main`, 운영 태그, 운영 Release 무변경)
- 현재 상태: **Phase 7b 구현 및 필수 검증(`UI-09`, `UI-10`, `LEG-07`, `MIG-04`/`05`, 전체 자동화 스위트, 패키지 실증) 완료**

---

## 1. 구현 산출물 요약

### 1.1 수명주기 통합 계층 (`src/Infrastructure/Lifecycle/`, `src/Core/Domain/`)
- `IDesktopLifecycleFacade` / `LifecycleFacade` (`src/Infrastructure/Lifecycle/LifecycleFacade.cs`):
  - 공유 `Lifecycle` 라이브러리(`EngineManager`, `AppUpdateManager`, `StorageManager`, `EnvironmentDiagnostics`, `UpdateCoordinator`, `IActivityGate`)를 테스트 가능한 단일 파사드로 통합.
  - 설치·롤백·정리 전 `IActivityGate.EnsureIdle()` 강제, 설치·롤백 후 브리지 `GetCapabilitiesAsync(refresh: true)` 기반 **"자체 UI 호환(브리지)"** 진단 제공.
  - `PDFMathTranslate-Updater.exe`의 `--maintenance` / `--repair` / `--diagnostics` / `--storage` 외부 실행 래핑.
- `UpdateHandshakeWriter` (`src/Infrastructure/Lifecycle/UpdateHandshakeWriter.cs`):
  - `--verify-update` 핸드셰이크 파일(`OK|<version>` / 단일 행 마스킹 `FAIL|<reason>`)의 원자적 쓰기(`File.Replace`) 전담 및 `App.xaml.cs` 연동.
- `AppActivityTracker` (`src/Infrastructure/Lifecycle/AppActivityTracker.cs`):
  - 번역 작업 목록(`JobCoordinator`)과 레거시 WebUI 활성 상태(`legacyWebUiActive`)를 단일 스레드 안전 객체에서 합성해 `ActivityRegistry`에 반영(어느 한쪽이 다른 쪽 상태를 덮어쓰지 않도록 보장).
- `LegacyWebUiHost` (`src/Infrastructure/Lifecycle/LegacyWebUiHost.cs`):
  - 공유 `Backend`(`JobObjectProcess`)로 원본 Gradio WebUI 서버를 요청 시에만 기동·종료하고, 실행 중 `AppActivityTracker.SetLegacyWebUiActive(true)`를 유지해 업데이트·엔진 변경·제거를 안전하게 차단.
  - `IsAllowedLegacyNavigationUri(uri, port)` 보안 정책: 설정된 포트의 `http://localhost` / `127.0.0.1` / `[::1]` 및 `about:blank`만 허용.
- `AdvancedSettings.LegacyWebUiConsentAccepted` (`src/Core/Domain/SettingsModels.cs`):
  - 레거시 WebUI 최초 실행 동의 상태 영속화(기본값 `false`).

### 1.2 v2 WPF 화면 통합 (`src/App/Views/`, `src/App/ViewModels/`)
- **`EnginePage` / `EngineViewModel`** (`NavEngineItem` 연결):
  - 설치된 엔진 버전, BabelDOC 버전, 호환성 분류, **자체 UI 호환(브리지)** 상태, 권장 안정 버전, 정식 릴리스 목록, 특정 태그 설치, 이전 버전 롤백, 비활성 구 버전 정리(D-02 `pdf2zh_files` 보존 이관).
  - 변경 전 `TranslationQueueService.PauseQueue()` → `EnsureIdle()` 차단(`ACTIVITY_BUSY`) → 작업 완료 후 대기열 복원 및 `ShellViewModel` 상태 표시줄 갱신.
- **`AppUpdatePage` / `AppUpdateViewModel`** (`MaintenancePage` 1번 탭 내장):
  - `EngineManager.DesktopRepo` 기반 GitHub Releases 조회, 릴리스 노트, SHA-256 검증 표시, 다운로드 진행률·취소, 대기열 일시중지 + `EnsureIdle()` 재검증 후 `PDFMathTranslate-Updater.exe` 핸드오프 및 앱 종료, 이전 버전 백업(`v1.3.0` 포함) 수동 롤백, 업데이트 로그 열기.
- **`MaintenancePage` / `MaintenanceViewModel`** (`NavMaintenanceItem` 연결):
  - 1번 탭: `AppUpdatePage`(앱 업데이트·복구) 내장.
  - 2번 탭: WPF 내 읽기 전용 `StorageBreakdown` 표, `EnvironmentDiagnostics` 결과 및 마스킹 보고서 클립보드 복사, 독립 유지보수 실행기(`--maintenance`, `--repair`, `--diagnostics`, `--storage`) 실행 버튼.
- **`LegacyWebUiPage` / `LegacyWebUiViewModel` / `LegacyWebUiWindow`** (`NavLegacyWebUiItem` 연결):
  - 네트워크 바인딩(`0.0.0.0`) 및 설정 분리(`config.v3.toml`) 경고 + 명시적 동의 체크박스.
  - 별도 WPF `Window`(`LegacyWebUiWindow`)에서 `installRoot\WebView2` 프로필(뷰어의 `userdata\WebView2Viewer`와 완전 분리)로 WebView2 실행, 외부 링크는 시스템 브라우저로 위임, 다운로드 경로는 `settings.Translation.OutputFolder`로 지정, 창 종료 시 소유 서버 즉시 종료.
- **`ShellViewModel` / `MainWindow.xaml` / `Bootstrapper.cs`**:
  - 하단 상태 표시줄에 `"레거시 세션 활성"` 표시 및 엔진 상태 실시간 갱신 연동, 앱 종료 시 `ILegacyWebUiHost.Dispose()` 정리.

---

## 2. 필수 검증 결과 (`UI-09`, `UI-10`, `LEG-07`, `MIG-04/05`)

| 테스트 ID | 범위 | 결과 | 근거 / 비고 |
|-----------|------|------|-------------|
| **`UI-09`** | 엔진·앱 업데이트 화면 표시, 설치·롤백·정리 흐름, 활성 작업/레거시 WebUI 중 차단 메시지 | **PASS** | `Phase7bLifecycleUiTests.UI_09_EngineViewModel_*`, `UI_09_AppUpdateViewModel_*`, `Phase7bPages_LoadCleanlyInWpfSta_*` + 패키지 앱 `--probe-pages` 실증 (`EnginePage`, `MaintenancePage`, `LegacyWebUiPage` 포함 전 화면 전환 오류 0건) |
| **`UI-10`** | 유지보수 관리자 실행 (`PDFMathTranslate-Updater.exe --maintenance` 외 `--repair`/`--diagnostics`/`--storage`) 및 저장공간·진단 표시 | **PASS** (단위 + **최종 패키지 실증**) | `Phase7bLifecycleUiTests.UI_10_MaintenanceViewModel_*`, `LifecycleIntegrationTests.LifecycleFacade_StorageDiagnostics_AndMaintenanceLaunchArgs` + **패키지 앱 격리 실행 실증 PASS** (`MaintenancePage` → `[유지보수 관리자 열기 (--maintenance)]` → 실제 `PDFMathTranslate-Updater.exe` WinForms 창 `PDFMathTranslate Desktop — 설치 및 유지보수 관리자` 표시 확인, 아래 4절 참조) |
| **`LEG-07`** | 레거시 WebUI 실번역 (`tests/legacy/Test-TranslationSmoke.py --submit`, 실제 `v2.10.2` 엔진, SiliconFlowFree, 격리 포트 `39647`) | **PASS** | Mono(`177,495 bytes`, `Pages=2`, `Hangul=True`, `English=True`) 및 Dual(`177,495 bytes`, `Pages=2`, `Hangul=True`, `English=True`) 생성·HTTP 다운로드·PyMuPDF 한글 추출 검증 통과. 전후 `config.v3.toml` SHA-256 `ABD93A9F8A671C749C760795DADDA0526775FDED4312F1E39813761D3F4DACDC` **100% 불변**. |
| **`MIG-04`** | 핸드셰이크 실패 시 자동 롤백(`v1.3.0` 복원·재실행 + `dotnet\`/`app\2.0.0\` 보존) 및 `UpdateHandshakeWriter` `FAIL\|...` 기록 | **PASS** (자체 빌드 격리 자동화) | `UpdaterMigrationTests.MIG_04_SelfBuilt_HandshakeFailure_AutoRollbacksAndKeepsDotnet` (`net48` + `net10.0-windows`) + `LifecycleIntegrationTests.UpdateHandshakeWriter_WritesAtomicOkAndSingleLineFail` 통과. *(실 GitHub 테스트 저장소에 의도적 핸드셰이크 실패용 테스트 릴리스를 올릴지 여부는 게시 전 사용자 승인 대기)* |
| **`MIG-05`** | v2 새 업데이트 화면에서 수동 롤백(`v2.0.0 → v1.3.0`) 및 복구된 `v1.3.0` 레거시 실번역 | **PASS** (Sandbox + **최종 패키지 실증**) | Phase 7a Windows Sandbox 실증 PASS(`v2.0.0-migtest.3`) + **Phase 7b 최종 패키지 격리 실증 PASS**: 새 `AppUpdatePage`에서 `[이전 버전으로 복구]` → `예(&Y)` → `v1.3.0` 복원·자동 재기동(`format=2`, `FileVersion=1.3.0.0`, `dotnet\` 보존) → 복구된 `v1.3.0` Gradio 서버(포트 `7860`)에서 `Test-TranslationSmoke.py --submit` 실번역(`Hangul=True`) PASS (아래 4절 참조) |

---

## 3. 전체 회귀 및 패키징 검증 요약

| 스위트 / 검증 항목 | 결과 | 비고 |
|--------------------|------|------|
| `scripts/Build.ps1` (Release) | **PASS** | 경고 0개, 오류 0개 |
| `PDFMathTranslate.Core.Tests` (`net10.0`) | **64/64 PASS** | |
| `PDFMathTranslate.App.Tests` (`net10.0`) | **25/25 PASS** | `Phase7bLifecycleUiTests` 5건 추가, 전 `src/App/Views/*.xaml` `StaticResource {x:Type` 차단 포함 |
| `PDFMathTranslate.Infrastructure.Tests` (`net10.0`) | **47/47 PASS** | `LifecycleIntegrationTests` 4건 추가 |
| `PDFMathTranslate.Lifecycle.Tests` (`net10.0` / `net48`) | **44/44 + 44/44 PASS** | `MIG-01/03/04/06`, `IT-LC-02`, `IT-RT-01`, `UT-PKG-01` |
| **xUnit 합계 (`Category!=RealEngine`)** | **224/224 PASS** | |
| Python `Bridge.Tests` | **12/12 PASS** | |
| 레거시 스위트 `LEG-01`~`LEG-06` (7개 스크립트) | **ALL PASS** | 전 스크립트 `HkcuGuard.ps1` 통과 |
| `scripts/Package.ps1` (`MIG-02`) | **PASS** | `files=475`, 압축 `9 MB`, 비압축 `23.47 MB` / 100 MB 한도, 최신 ZIP SHA-256 `b2d4191d83d571c07d3f2592c318f9a21978aa87d53a95e5a93850e90cef54b8` |
| 패키지 설치본 `--probe-pages` (용어 0개) | **PASS** | `ViewerPage → GlossaryPage → QueuePage → HistoryPage → SettingsPage → EnginePage → MaintenancePage → LegacyWebUiPage → TranslatePage → ViewerPage → GlossaryPage` `STATUS=OK`, 로그 Error/Critical 0건 |
| 패키지 설치본 격리 UI 실증 (`UI-10` + `MIG-05`) | **PASS** | 실제 `MaintenanceDialog` 창 오픈 + 새 `AppUpdatePage`에서 `v1.3.0` 복구 + 복구된 `v1.3.0` 레거시 실번역 PASS (4절 상세) |
| 보호 기준선 (`HKCU Uninstall`, `%LOCALAPPDATA%\PDFMathTranslate-Desktop`) | **불변** | `HkcuGuard.ps1` 전 회 통과, 운영 설치본 항목 `18`개 불변 (`config.v3.toml`은 4.3절 참고) |

---

## 4. 최종 패키지 격리 환경 실증 (`UI-10` & `MIG-05`, 2026-12-06 21:47~21:49)

### 4.1 격리 실행 환경 및 구성
- 대상 패키지: `dist/PDFMathTranslate-Desktop-v2.0.0-win64.zip` (SHA-256 `b2d4191d83d571c07d3f2592c318f9a21978aa87d53a95e5a93850e90cef54b8`)
- 격리 경로: `%TEMP%\pmt-p7b-e2e-e19935ab\inst` (테스트 종료 시 전체 삭제)
- 사전 준비:
  1. 최종 v2 패키지 ZIP 전개 + `PDFMathTranslate-Updater.exe --provision-runtime --local-runtime-dir .devenv\downloads`로 `.NET 10.0.15` 앱 전용 런타임 로컬 설치.
  2. 실제 `v2.10.2` / `BabelDOC v0.7.1` 엔진을 격리 폴더 `runtime\versions\v2.10.2\pdf2zh`에 복사.
  3. 공식 `v1.3.0` ZIP(`https://github.com/july0718/PDFMathTranslate-Desktop/releases/download/v1.3.0/PDFMathTranslate-Desktop-v1.3.0-win64.zip`, SHA-256 `7F51FDF0EBDE...` 검증)을 `backups\app\v1.3.0`에 배치하고 format=3 영수증(`previousAppVersion=1.3.0`) 시드.
  4. `PMT_UPDATER_SKIP_REGISTRY=1` 설정으로 호스트 `HKCU:\...\Uninstall\PDFMathTranslate-Desktop` 무변경 보장.
- 테스트 지원용 소규모 보강(호환성 무영향):
  - `src/Updater/UpdaterProgram.cs`: `PMT_UPDATER_SKIP_REGISTRY` / `PMT_UPDATER_REG_SUBKEY` 환경변수 지원(C# 5 호환).
  - `src/App/Bootstrapper.cs`, `src/App/App.xaml.cs`, `src/App/Views/MainWindow.xaml.cs`: `--start-page <name>` 시작 화면 지정 옵션 추가.

### 4.2 실증 결과
1. **`UI-10` — 실제 유지보수 관리자 창 오픈 (`PASS`)**
   - `PDFMathTranslate-Desktop.exe --start-page maintenance`로 패키지 v2 앱 기동(`PDFMathTranslate.App` PID `33340`, 창 제목 `PDFMathTranslate Desktop`).
   - UIA로 `유지보수 · 저장공간 · 진단` 탭 선택 후 `유지보수 관리자 열기 (--maintenance)` 버튼 실행.
   - 실제 독립 `PDFMathTranslate-Updater.exe` WinForms 창(PID `42000`, 제목 `PDFMathTranslate Desktop — 설치 및 유지보수 관리자`)이 정상 표시됨을 확인:
     - 표시 컨트롤 확인: `개요 / 업데이트`, `설치 경로`, `데스크톱 앱 버전: v2.0.0`, `설치된 번역 엔진: v2.10.2 / BabelDOC v0.7.1`, `권장 안정 엔진: v2.10.2 / BabelDOC v0.7.1`, `전체 저장공간: 1.65 GB`, `설치 상태: 설치됨`, `데스크톱 앱 실행`, `데스크톱 앱 업데이트…`, `설치 폴더 열기`, `새로고침`.
   - 창 종료 후 `PDFMathTranslate-Updater.exe` 프로세스 정상 종료 확인.
2. **`MIG-05` — 새 Phase 7b 업데이트 화면에서 `v1.3.0` 복구 + 레거시 실번역 (`PASS`)**
   - 동일 패키지 v2 앱에서 `앱 업데이트 · 복구` 탭(`AppUpdatePage`)으로 전환 → `[이전 버전으로 복구]` 클릭 → 확인 대화상자(`이전 버전으로 복구`)에서 `예(&Y)` 승인.
   - `app-updates.log` 기준 `21:48:50` 수동 롤백 시작 → `21:49:09` 완료(약 19초):
     - `updates\app\update-state.json`: `state=RolledBack`, `phase=ManualRollback`
     - `desktop-install.json`: `format=2`, `appVersion=1.3.0`
     - `PDFMathTranslate-Desktop.exe`: `FileVersion=1.3.0.0`
     - `dotnet\host\fxr\10.0.15\hostfxr.dll`: **보존(`True`)**
   - 복구된 `v1.3.0` `PDFMathTranslate-Desktop.exe`(PID `13844`)가 자동 재기동되고 자체 Gradio WebUI 서버(`http://127.0.0.1:7860`, 리스너 PID `47656`)가 정상 대기 상태 도달.
   - 복구된 `v1.3.0` 실서버에 대해 `tests/legacy/Test-TranslationSmoke.py --port 7860 --pid 47656 --submit` 실행:
     - 영→한 번역(`SiliconFlowFree`) 완료, 다운로드 PDF 검증(`177,495 bytes`, `Pages=2`, `Hangul=True`, `English=True`, `PASS: Both Korean-only (mono) and bilingual (dual) PDFs verified.`).

### 4.3 호스트 보호 기준선 확인 및 사용자 프로필 완전 격리 재검증 (2026-12-06 22:03~22:06)
- **1차 실증(21:47~21:49) 참고 사항**:
  - `HKCU:\...\Uninstall\PDFMathTranslate-Desktop*` 및 `%LOCALAPPDATA%\PDFMathTranslate-Desktop`(18개)는 불변이었으나, `USERPROFILE`을 분리하지 않은 상태에서 복구된 `v1.3.0`의 `pdf2zh --gui`가 실번역 후 자동 저장(`disable_config_auto_save = false`)을 수행해 호스트 `%USERPROFILE%\.config\pdf2zh\config.v3.toml`의 해시가 `ABD93A9F...` → `4D28C6C4...`로 갱신됨(기존 API 키 및 상세 설정은 불변).
  - 기존 백업 검색 결과 `ABD93A9F8A671C749C760795DADDA0526775FDED4312F1E39813761D3F4DACDC`와 일치하는 백업 파일은 호스트 내에 없어(검색 범위: `.config\pdf2zh`, `%LOCALAPPDATA%\PDFMathTranslate-Desktop`, 저장소, `%APPDATA%`, `C:\MigTest`, `Desktop`, `Documents`), 사용자 지침에 따라 현재 호스트 `config.v3.toml`을 덮어쓰지 않고 그대로 유지함.
- **2차 사용자 프로필 완전 격리 재검증(22:03~22:06, `EXIT=0`)**:
  - 격리 프로필: `%TEMP%\pmt-p7b-e2e-0837dc0e\profile` (`USERPROFILE`, `HOME`, `HOMEDRIVE`, `HOMEPATH`, `APPDATA`, `LOCALAPPDATA`, `XDG_CONFIG_HOME`, `XDG_CACHE_HOME` 전면 격리 + `PMT_UPDATER_SKIP_REGISTRY=1`).
  - **`UI-10` PASS**: 패키지 v2 앱(PID `59168`) → `MaintenancePage` → 실제 `MaintenanceDialog`(PID `34096`, `PDFMathTranslate Desktop — 설치 및 유지보수 관리자`) 표시 및 정상 종료.
  - **`MIG-05` + 레거시 실번역 PASS**: 새 `AppUpdatePage`에서 `[이전 버전으로 복구]` → `예(&Y)` → `v2.0.0 → v1.3.0` 롤백 완료(`22:05:31`~`22:05:53`, `format=2`, `FileVersion=1.3.0.0`, `dotnet\` 보존) → 복구된 `v1.3.0`(PID `51776`) Gradio 서버(포트 `7860`, 리스너 PID `42324`)에서 `Test-TranslationSmoke.py --submit` 실번역 통과(`178,174 bytes`, `Pages=1`, `Hangul=True`, `English=True`, `sha256=0fd83f64...`).
  - **격리 및 호스트 해시 일치 확인**:
    - 격리 프로필 내부 `config.v3.toml` 생성 확인: `True` (`%TEMP%\pmt-p7b-e2e-0837dc0e\profile\.config\pdf2zh\config.v3.toml`, 종료 시 임시 폴더와 함께 정리)
    - 호스트 `config.v3.toml` 시험 전 SHA-256: `4D28C6C498E987B346C4849BE89F20AAFB6C04A9CD605746722F846F43EF1F2A`
    - 호스트 `config.v3.toml` 시험 후 SHA-256: `4D28C6C498E987B346C4849BE89F20AAFB6C04A9CD605746722F846F43EF1F2A` (**`unchanged=True`, 100% 일치**)
    - `HkcuGuard.ps1`: `HKCU:\...\Uninstall\PDFMathTranslate-Desktop*` **PASS (불변)**
    - `%LOCALAPPDATA%\PDFMathTranslate-Desktop`: 항목 **`18`개 불변 (`unchanged=True`)**

---

## 5. 테스트 릴리스 안내
- 현 시점에서는 `july0718/PDFMathTranslate-Desktop-MigrationTest`에 새 테스트 릴리스(`v2.0.0-migtest.4` 등)를 게시하지 않았습니다.
- 로컬 최종 패키지로 `UI-10`과 `MIG-05` 격리 실증을 모두 완료했으므로, 사용자 승인 시 바로 Phase 8로 진행할 수 있습니다.
