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
| **`UI-10`** | 유지보수 관리자 실행 (`PDFMathTranslate-Updater.exe --maintenance` 외 `--repair`/`--diagnostics`/`--storage`) 및 저장공간·진단 표시 | **PASS** | `Phase7bLifecycleUiTests.UI_10_MaintenanceViewModel_*`, `LifecycleIntegrationTests.LifecycleFacade_StorageDiagnostics_AndMaintenanceLaunchArgs` |
| **`LEG-07`** | 레거시 WebUI 실번역 (`tests/legacy/Test-TranslationSmoke.py --submit`, 실제 `v2.10.2` 엔진, SiliconFlowFree, 격리 포트 `39647`) | **PASS** | Mono(`177,495 bytes`, `Pages=2`, `Hangul=True`, `English=True`) 및 Dual(`177,495 bytes`, `Pages=2`, `Hangul=True`, `English=True`) 생성·HTTP 다운로드·PyMuPDF 한글 추출 검증 통과. 전후 `config.v3.toml` SHA-256 `ABD93A9F8A671C749C760795DADDA0526775FDED4312F1E39813761D3F4DACDC` **100% 불변**. |
| **`MIG-04`** | 핸드셰이크 실패 시 자동 롤백(`v1.3.0` 복원·재실행 + `dotnet\`/`app\2.0.0\` 보존) 및 `UpdateHandshakeWriter` `FAIL\|...` 기록 | **PASS** (자체 빌드 격리 자동화) | `UpdaterMigrationTests.MIG_04_SelfBuilt_HandshakeFailure_AutoRollbacksAndKeepsDotnet` (`net48` + `net10.0-windows`) + `LifecycleIntegrationTests.UpdateHandshakeWriter_WritesAtomicOkAndSingleLineFail` 통과. *(실 GitHub 테스트 저장소에 의도적 핸드셰이크 실패용 테스트 릴리스를 올릴지 여부는 게시 전 사용자 승인 대기)* |
| **`MIG-05`** | v2 UI 수동 롤백(`v2.0.0 → v1.3.0`) 및 복구 후 `v1.3.0` 실행 | **PASS** | Phase 7a Windows Sandbox 실증 PASS (`2026-12-06 20:00`, `v2.0.0-migtest.3`, Auto=PASS/User=PASS) + Phase 7b `AppUpdateViewModel.RollbackToPreviousVersion` (`UI_09_AppUpdateViewModel_*`) + `UpdaterMigrationTests.IT_LC_02_*` (`net48` + `net10.0-windows`) |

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
| `scripts/Package.ps1` (`MIG-02`) | **PASS** | `files=475`, 압축 `9 MB`, 비압축 `23.47 MB` / 100 MB 한도, ZIP SHA-256 `ecc9024e45ca19ebda70040f3828092e5d137b740f744954aee597cbf0836cf3` |
| 패키지 설치본 `--probe-pages` (용어 0개) | **PASS** | `ViewerPage → GlossaryPage → QueuePage → HistoryPage → SettingsPage → EnginePage → MaintenancePage → LegacyWebUiPage → TranslatePage → ViewerPage → GlossaryPage` `STATUS=OK`, 로그 Error/Critical 0건 |
| 보호 기준선 (`config.v3.toml`, `%LOCALAPPDATA%\PDFMathTranslate-Desktop`) | **불변** | `config.v3.toml` SHA-256 불변, 운영 설치본 항목 `18`개 불변 |

---

## 4. 테스트 릴리스 안내
- 현 시점에서는 `july0718/PDFMathTranslate-Desktop-MigrationTest`에 새 테스트 릴리스(`v2.0.0-migtest.4` 등)를 게시하지 않았습니다.
- 만약 (a) Phase 7b UI가 반영된 패키지(`ecc9024e...`)로 Sandbox 수동 시연을 원하시거나, (b) `MIG-04`를 실제 GitHub 테스트 저장소 경유로 별도 Sandbox에서 재검증(의도적 핸드셰이크 실패 빌드 게시)하고자 하시면 지시해 주세요. 지시 시에만 테스트 저장소에 게시하겠습니다.
