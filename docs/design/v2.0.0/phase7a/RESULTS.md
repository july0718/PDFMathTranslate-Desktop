# Phase 7a 검증 결과 (전체 완료 — Windows Sandbox MIG-01·03·05·07 포함)

- 작성일: 2026-12-06
- 대상 브랜치: `develop/v2.0.0` (원격 `main`, 태그, 정식 Release 무변경)
- 현재 상태: **Phase 7a 전체 구현·자동화 스위트·실제 v1.3.0 Windows Sandbox `MIG-01`·`MIG-03`·`MIG-05`·`MIG-07` 검증 완료 (ALL PASS)**

---

## 1. 구현 커밋 요약 (Phase 7a)

| 단계 | 커밋 | 주요 변경 내용 |
|------|------|----------------|
| Commit 1 | `aefac19` | `VERSION=2.0.0`, `engine-manifest.json` v2 (`appPackage`, `dotnetRuntime` 10.0.15 공식 URL·SHA-512), `PackageManifest.cs` (`UT-PKG-01`), `scripts/Test-PackageRules.ps1` (`MIG-02`), `scripts/Package.ps1` v2 앱 패키징(`app\2.0.0\`) + `app-files.json`, `SetupApp.cs`/`AppUpdateTests.cs` HKCU 격리 수정 |
| Commit 2 | `581bde8` | `src/Lifecycle/Runtime/RuntimeManager.cs` (SHA-512 선검증 + 원자 배치 + 재사용 + 오프라인 지원), `EngineManager`/`MaintenanceCore`에 `ActivityRegistry.EnsureIdle` 연동, `IT-RT-01` 테스트 |
| Commit 3 | `1633ac6` | 레거시 v1.3.0 WinForms WebView2 셸 제거 및 경량 `net48` 런처 스텁 `src/Launcher/LauncherProgram.cs` (R-2 런타임 사전 검사·복구 UI·중단 트랜잭션 자동 `--recover` 위임), WPF App `--verify-update` 핸드셰이크, `LauncherStubTests` |
| Commit 4 | `2536553` | `UpdateCoordinator` format 3 영수증 및 D-04 `File.Replace` 원자 교체, `src/Updater/MigrationTransaction.cs`, `UpdaterProgram.cs` v2 마이그레이션 트랜잭션(`Preparing` → `Replacing` → `Verifying` → `Committed`, `--provision-runtime`, 자동/수동 롤백, `--recover`), 격리 `IT-LC-02` 및 자체 빌드 `MIG-03`/`04`/`06` 테스트 |
| Commit 5 | `3d4ac47` | `EngineManager` D-02(`CleanupOldVersions` 시 `pdf2zh_files`를 `userdata\legacy-results\<ver>\`로 사전 이관) 및 D-04(`WriteActiveEngineState` 원자 교체), `MaintenanceCore` v2 디렉터리 인식(`app\`, `dotnet\`, `userdata\`), `Install.ps1`/`SetupApp.cs` v2 및 런타임 프로비저닝 대응, Windows Sandbox `.wsb` 스크립트 초안 |
| Commit 6 | `e7518e3` | 호스트 HKCU 손상 사실 정정 보고 및 `tests/legacy/HkcuGuard.ps1` 전 LEG 스크립트 강제 가드 추가, `RuntimeManager` 허용 도메인 `builds.dotnet.microsoft.com` 단일화, v2 설정 화면 `업데이트 · 유지보수` 탭(`[이전 버전 복구]`) 추가, `--target-version "2.0.0-migtest.1"` 동작 고정 테스트, `Run-Mig01-Sandbox.ps1` v1.3.0/v2 실제 UI 기반 MIG-01·05·07 재작성 |
| Commit 7~9 | `14a7a53`, `fdff889`, `aabc503` | HKCU 복구 시각 보완, 클린 CI 러너 `HkcuGuard.ps1` 빈 배열 JSON 수정, Windows PowerShell 5.1 `.sha256` `-OutFile`·UTF-8 BOM 수정 및 사전 검증 |
| Commit 10 | `76018c9` | Sandbox MIG-01 1차 실패 원인(`v1.3.0` 후행 `\` 이스케이프 버그) 규명 및 `UpdaterProgram.ParseArgsWithV130Compat` 복구 구현, `Updater` 진입/미처리예외/`%TEMP%\pmt-updater-<pid>.log` 폴백 진단 로깅, 살아 있는 부모 PID 대기·타임아웃 안전 중단 테스트, `.wsb`에 실제 엔진(`.devenv\runtime\versions\v2.10.2\pdf2zh`) 읽기 전용 마운트 반영 |
| Commit 11 | `55eba8e` | `v1.3.0:src/Desktop.cs:506` 종료 시 `Dispose(NullReferenceException)` 대화상자 안전 자동 닫기(`IDOK`), `Replacing` 직전 2차 프로세스 대기 게이트, SHA-256 동일 루트 파일 덮어쓰기 생략, Sandbox VC++ 2015–2022 x64 런타임 자동 설치 |
| Commit 12 | `0a0a6e8` | `GlossaryPage.xaml:64` `ListViewItem` `StaticResource` 예외 수정, `--verify-update` 대화형 세션 예외 처리 전환, `PageXamlLoadTests` 및 패키지 설치본 `--probe-pages` 검증, `MIG-01`·`05`·`07` Sandbox PASS 반영 |
| Commit 13 | `cd9f823` | `MIG-03` 전용 별도 Sandbox 스크립트·`.wsb` 번들(`Run-Mig03-Sandbox.ps1`, `Prepare-Mig03-Sandbox.ps1`, `Mig03-Sandbox.template.wsb`) 작성 및 `RESULTS.md` 상단·요약 수치 현행화 |
| Commit 14 | (본 커밋) | 별도 Sandbox `MIG-03` 실증 PASS 기록(`State=Failed`/`Phase=PreparingFailed`, 루트 파일 8건 SHA-256 100% 불변, `v1.3.0` UI 자동 재실행) 및 Phase 7a 전체 완료 반영 |

---

## 2. 테스트 실행 결과

### 2.1 자동화 스위트 (Release 빌드: 경고 0, 오류 0)

| 스위트 | 결과 | HKCU Guard (`PDFMathTranslate-Desktop*`) | 비고 |
|--------|------|------------------------------------------|------|
| `PDFMathTranslate.Core.Tests` (`net10.0`) | **64/64 PASS** | N/A | |
| `PDFMathTranslate.App.Tests` (`net10.0`) | **20/20 PASS** | N/A | `PageXamlLoadTests` 포함 |
| `PDFMathTranslate.Infrastructure.Tests` (`net10.0`) | **43/43 PASS** | N/A | |
| `PDFMathTranslate.Lifecycle.Tests` (`net10.0`) | **44/44 PASS** | 테스트 내부 전후 비교 PASS | `UT-PKG-01`, `IT-RT-01`, Launcher 스텁, `IT-LC-02`, 자체 빌드 `MIG-01(접미사·후행\·생존부모·교체직전게이트·동일DLL·v1.3.0 NRE)/03/04/06`, `%TEMP%` 폴백 로그, `D-02`, v2 제거 |
| `PDFMathTranslate.Lifecycle.Tests` (`net48`) | **44/44 PASS** | 테스트 내부 전후 비교 PASS | 위 동일 항목 `net48` 교차 검증 |
| **xUnit 합계 (`Category!=RealEngine`)** | **215/215 PASS** | **불변** | |
| Python `Bridge.Tests` (`unittest`) | **12/12 PASS** | N/A | 페이크 엔진 프로토콜 검증 |
| `LEG-01` (`Run-BackendTests.ps1`) | **PASS** | **PASS (`HkcuGuard.ps1`)** | 격리 포트 `39641` |
| `LEG-02` (`Run-EngineManagerTests.ps1`) | **PASS** | **PASS (`HkcuGuard.ps1`)** | |
| `LEG-03` (`Run-AppUpdateTests.ps1`) | **PASS** | **PASS (`HkcuGuard.ps1`)** | `--skip-registry` 격리 적용 |
| `LEG-04` (`Run-MaintenanceTests.ps1`) | **PASS** | **PASS (`HkcuGuard.ps1`)** | |
| `LEG-05a` (`Test-Installer.ps1`) | **PASS** | **PASS (`HkcuGuard.ps1`)** | |
| `LEG-05b` (`Test-Setup.ps1`) | **PASS** | **PASS (`HkcuGuard.ps1`)** | `--reg-subkey` 격리 검증 |
| `LEG-06` (`Test-NoConsoleWindows.ps1`) | **PASS** | **PASS (`HkcuGuard.ps1`)** | 콘솔 창 팝업 0건 |

### 2.2 Phase 7a 항목별 검증 매트릭스

| 테스트 ID | 범위 | 결과 | 근거 / 비고 |
|-----------|------|------|-------------|
| `UT-PKG-01` | `app-files.json` 생성·SHA-256 변조·누락·예기치 않은 추가 파일·경로 탈출 차단 | **PASS** | `PackageManifestTests` (`net48` + `net10.0-windows`) |
| `MIG-02` | 패키징 정적 규칙 (`UnsafeZipRegex`, 필수 루트 파일, 100 MB 비압축 한도, `FileVersion`, `app-files.json`) | **PASS** | `scripts/Test-PackageRules.ps1`: `files=475`, 압축 **8.96 MB**, 비압축 **23.36 MB** (경고 90 MB / 실패 100 MB 한도 대비 여유 충분) |
| `IT-RT-01` | .NET 10.0.15 런타임 다운로드·SHA-512 검증·원자 배치·재사용·손상 ZIP 차단·비허용 도메인(`dotnetcli.azureedge.net` 포함) 차단·오프라인 폴더 | **PASS** | `RuntimeManagerTests`: 로컬 `HttpListener`로 `.devenv\downloads\`의 공식 ZIP 2종(외부 네트워크 0회) 서빙 및 검증 완료 |
| `IT-LC-02` | v2.0.0 → v2.0.1 로컬 HTTP 업데이트 및 v2.0.0 수동 롤백 (`--reg-subkey` 격리 + 호스트 HKCU 전후 불변) | **PASS** | `UpdaterMigrationTests.IT_LC_02_*` (`net48` + `net10.0-windows`) |
| `MIG-01` (접미사 고정 테스트) | v1.3.0이 넘기는 `--target-version "2.0.0-migtest.1"`(`--verify-update-exit` 미포함) 처리 고정 | **PASS** | `UpdaterMigrationTests.MIG_01_SelfBuilt_SuffixedTargetVersion_200Migtest1_BehaviorPinned` (상세 동작은 §2.3 참조) |
| `MIG-03` (자체 빌드) | `Preparing` 단계 런타임 다운로드 실패 시 v1.3.0 루트 파일 0건 변경 | **PASS** | `UpdaterMigrationTests.MIG_03_SelfBuilt_*` |
| `MIG-04` (자체 빌드) | v1.3.0 → v2.0.0 핸드셰이크 실패 시 자동 롤백(`v1.3.0` 복구 + `dotnet\`·`app\2.0.0\` 보존) | **PASS** | `UpdaterMigrationTests.MIG_04_SelfBuilt_*` |
| `MIG-06` (자체 빌드) | `Replacing` 중단 상태 → `Updater --recover` 및 Launcher 자동 복구 | **PASS** | `UpdaterMigrationTests.MIG_06_SelfBuilt_*`, `LauncherStubTests` |
| `D-02` / `D-04` | 구 엔진 정리 시 `pdf2zh_files` → `userdata\legacy-results\<ver>\` 이관 / `File.Replace` 원자 교체 | **PASS** | `MaintenanceV2Tests.D02_*`, `UpdateCoordinator.ReplaceFileWithRetry` |
| **`MIG-01`** | **실제 공개 `v1.3.0`(SHA-256 검증 설치) → v1.3.0 UI 업데이트 → `v2.0.0-migtest.3`** | **PASS** | Windows Sandbox 실증 완료 (`2026-12-06 19:58`, Auto=PASS / User=PASS): `format=3`, `appVersion=2.0.0-migtest.3`, `activeAppDir=app/2.0.0`, HKCU `DisplayVersion=2.0.0-migtest.3`, `.NET 10.0.15` 설치, PDF·`config.v3.toml` 불변 |
| **`MIG-03`** | **실제 공개 `v1.3.0` 별도 Sandbox → ZIP 검증·스테이징 통과 후 `.NET` 런타임 다운로드(`builds.dotnet.microsoft.com`)만 차단 → 루트 파일 보존 및 `v1.3.0` UI 자동 재실행** | **PASS** | 별도 Windows Sandbox 실증 완료 (`2026-12-06 20:36`, Auto=PASS / User=PASS, `v2.0.0-migtest.3`): `State=Failed`/`Phase=PreparingFailed`, 설치 루트 파일 8건 SHA-256 100% 불변, `format=2`, HKCU `DisplayVersion=1.3.0`, `dotnet\`·`app\` 미생성, `v1.3.0` UI 자동 재실행, PDF·`config.v3.toml` 불변 |
| **`MIG-05`** | **실제 v2 UI `[설정] → [업데이트 · 유지보수] → [이전 버전 복구]` → `v1.3.0` 재실행** | **PASS** | Windows Sandbox 실증 완료 (`2026-12-06 20:00`, Auto=PASS / User=PASS): `format=2`, `appVersion=1.3.0`, `FileVersion=1.3.0.0`, HKCU `DisplayVersion=1.3.0`, `dotnet\` 유지, PDF·`config.v3.toml` 불변 |
| **`MIG-07`** | **복구된 v1.3.0 UI 재업데이트 → `dotnet\` 재사용(재다운로드 0회)** | **PASS** | Windows Sandbox 실증 완료 (`2026-12-06 20:00`, Auto=PASS / User=PASS): `format=3`, `appVersion=2.0.0-migtest.3`, `dotnet\` 재사용=True, 런타임 재다운로드=0회 |

### 2.3 `--target-version "2.0.0-migtest.1"` 처리 동작 (테스트 고정 결과)
v1.3.0 `AppUpdateManager`는 릴리스 태그 `v2.0.0-migtest.1`에서 접두사 `v`만 제거해 `--target-version "2.0.0-migtest.1"`을 v2 `Updater`로 전달한다(`--verify-update-exit` 미전달). `UpdaterMigrationTests.MIG_01_SelfBuilt_SuffixedTargetVersion_200Migtest1_BehaviorPinned`로 고정된 v2 `Updater`의 처리 결과는 다음과 같다:
- 스테이징 디렉터리 해석: `app\2.0.0-migtest.1`이 없으면 `app\*`에서 `PDFMathTranslate.App.exe`를 찾아 `activeAppDir = "app/2.0.0"`으로 해석한다.
- 핸드셰이크 검증: v2 WPF 앱이 기록한 `OK|2.0.0`과 `2.0.0-migtest.1`을 `UpdateCoordinator.CompareSemver`로 비교해 주요·부·패치 버전 일치(`0`)로 통과시킨다.
- `desktop-install.json` (format 3): `appVersion = "2.0.0-migtest.1"` (접미사 보존), `previousAppVersion = "1.3.0"`, `activeAppDir = "app/2.0.0"`, `activeTag = "v2.10.2"` 기록.
- HKCU Uninstall `DisplayVersion`: `"2.0.0-migtest.1"` (접미사 보존) 기록.
- 메이저 마이그레이션 판정: `IsMajorMigration("1.3.0", "2.0.0-migtest.1") == true` → 기본 핸드셰이크 타임아웃 120초 적용 및 `backups\app\v1.3.0\.migration-keep` 보호 마커 생성.

### 2.4 Sandbox MIG-01 1차 실패 원인 규명 및 알려진 v1.3.0 위험 기록
1. **1차 실행에서 v2 Updater가 로그 없이 종료된 직접 원인 (`v1.3.0` 후행 백슬래시 이스케이프 버그)**:
   - 이미 배포된 `v1.3.0`의 `Desktop.cs:50`이 `AppDomain.CurrentDomain.BaseDirectory`(항상 후행 `\` 포함)를 `AppUpdateManager`에 전달하고, `AppUpdateManager.cs:84,405`가 이를 `.TrimEnd('\\')` 없이 `--install-root "C:\...\PDFMathTranslate-Desktop\" --staging-dir "..." ...` 형식으로 `Updater`에 넘겼다.
   - Windows `CommandLineToArgvW`는 닫는 따옴표 직전의 `\"`를 리터럴 따옴표 이스케이프로 해석하여 `--staging-dir` 이하 모든 인자를 `args[1]` 하나로 병합했고, `UpdaterProgram.Main`의 `Path.GetFullPath(installRoot)`가 `"` 문자로 `ArgumentException`을 던진 뒤 `logs\app-updates.log`에 기록하지 못하고 `return 2`로 즉시 종료되었다.
   - **해결**: v2 `UpdaterProgram.ParseArgsWithV130Compat`에서 `Environment.CommandLine`의 `\" ` 패턴을 감지해 안전 재토큰화(`MIG_01_V130TrailingBackslashArgs_ParsedAndCommittedCleanly`로 고정)하고, `Main` 진입 즉시 PID·부모 PID·CWD·전체 명령줄을 `app-updates.log`(실패 시 `%TEMP%\pmt-updater-<pid>.log`)에 기록하며 `AppDomain.UnhandledException` 및 모든 조기 종료 경로에 사유를 남기도록 보강했다. v2 `AppUpdateManager`도 `rootDir.TrimEnd('\\', '/')`로 정규화했다.
2. **18:25:42 v1.3.0 재실행 주체 코드 확인**:
   - `v1.3.0`(`Desktop.cs`, `AppUpdateDialog.cs`, `AppUpdateManager.cs`), v2 `UpdaterProgram.cs`, `Run-Mig01-Sandbox.ps1` 전체의 `Process.Start` 경로를 점검한 결과, `v1.3.0` 앱 코드와 `Run-Mig01-Sandbox.ps1`(18:23:18 1회 실행 후 폴링만 수행)에는 `PDFMathTranslate-Desktop.exe` 재실행 경로가 없고, v2 `Updater`의 재실행 경로는 `app-updates.log`와 `update-state.json`을 먼저 기록한 뒤에만 도달한다(18:25:11~42 사이 기록 0건). 따라서 18:25:42의 `PID 2492`는 코드가 아니라 외부 실행(사용자 바로가기 실행 또는 OS 측 재시작)으로 확인된다.
3. **알려진 위험 — 엔진 손상 상태의 v1.3.0에서 업데이트 시 종료 오류(NRE)**:
   - 가짜/손상 엔진(`pdf2zh.exe` 실행 실패) 상태에서 `v1.3.0` UI로 업데이트를 진행하면, `v1.3.0`의 종료 경로에서 `NullReferenceException` 메시지박스가 떠서 부모 프로세스가 즉시 종료되지 않을 수 있다(이미 배포된 `v1.3.0` 결함으로 수정 불가).
   - **안전성 검증 (`MIG_01_LiveParentProcess_WaitsThenFailsSafelyOrSucceedsOnExit`)**: v2 `Updater`는 `--parent-pid`가 살아 있는 동안 기본 45초(`--wait-parent-timeout` 조정 가능) 동안 10초 간격으로 로그를 남기며 대기한다. 제한 시간 내 사용자가 대화상자를 닫아 `v1.3.0`이 종료되면 업데이트를 정상 완료하고, 끝내 종료되지 않으면 루트 파일·영수증을 **단 1바이트도 수정하지 않은 채** `update-state.json`(`State=Failed`, `Phase=ParentExitTimeout`)과 상세 로그를 기록하고 안전 종료한다(기존 프로세스가 살아 있으면 중복 실행도 생략).
   - 또한 Sandbox MIG 테스트 환경(`.wsb`)은 호스트의 실제 엔진(`.devenv\runtime\versions\v2.10.2\pdf2zh`)을 읽기 전용(`C:\MigTest\engine\pdf2zh`)으로 매핑해 정상 작동하는 `v1.3.0` 환경에서 MIG-01·05·07을 검증하도록 개선했다.

### 2.5 Sandbox MIG-01 2차 실패 원인 규명 (`diag\` 분석) 및 근본 수정
2차 Sandbox 실행(`v2.0.0-migtest.2`, `.devenv\work\mig01-sandbox\out\diag\`)에서는 1차 수정(`recoveredTrailingSlash=True`)이 정상 작동하여 `Updater`가 `.NET 10.0.15` 런타임 다운로드·설치까지 완료했으나, 아래 3가지 원인으로 실패했다:

1. **`v1.3.0` 업데이트 클릭 후 종료 시 발생하는 예외의 정확한 위치 (`v1.3.0:src/Desktop.cs:506` → `Desktop.cs:62-64`)**:
   - `AppUpdateDialog.RunDownloadAndUpdateAsync()`(`src/AppUpdateDialog.cs:254-256`)가 `ExitForAppUpdate()`(`src/Desktop.cs:346-356`)를 호출하고, `ExitForAppUpdate()`가 `backend.StopOwned()` 및 종료 로그 기록 후 `Close()`(`Desktop.cs:355`)를 호출한다.
   - 비모달 WinForms `Form.Close()`가 **1차 `DesktopWindow.Dispose(true)`**를 실행하면, `Desktop.cs:506`의 `tray.Dispose()`가 .NET Framework 4.8 `NotifyIcon` 내부에서 `tray.ContextMenuStrip`을 `null`로 초기화한다.
   - 직후 `Application.Run(form)`이 반환되고 `DesktopApp.Main`의 `using (var form = new DesktopWindow(...))`(`Desktop.cs:50`) 블록 종료 시 **2차 `DesktopWindow.Dispose(true)`**가 호출되면서, `readonly` 필드 `tray != null` 조건을 통과한 `Desktop.cs:506`이 `tray.ContextMenuStrip.Dispose()`를 `null` 참조로 호출해 `NullReferenceException`을 던진다.
   - 이 예외는 `Application.Run` 바깥(`using` 종료)에서 발생하므로 `DesktopApp.Main`의 `catch (Exception ex)`(`Desktop.cs:62-64`)가 잡아 모달 오류 메시지박스를 띄우며, 백엔드 정리와 메인 창 종료가 이미 끝난 상태에서도 `v1.3.0` 프로세스(1차 `PID 9912`, 2차 `PID 4040`)의 종료를 차단한다(엔진 정상 여부와 무관하게 배포된 `v1.3.0` 바이너리에서 항상 발생).
   - **해결**: v2 `UpdaterProgram.TryDismissKnownV130DisposeErrorDialog` 추가 — `fromVersion < 2.0.0`이고 대상 `PID`가 설치 경로의 `PDFMathTranslate-Desktop.exe`이며 `WindowsForms10.Window.*` 메인 창이 이미 모두 소멸(0개)되었고, 보이는 `#32770` `"PDFMathTranslate Desktop"` 대화상자의 자식 텍스트가 `NullReferenceException`(`"Object reference not set"` 또는 `"개체 참조"`)과 일치할 때만 로그를 남기고 `WM_COMMAND(IDOK)`를 전송해 `v1.3.0`이 `finally { instance.ReleaseMutex(); }`를 거쳐 정상 종료되도록 처리했다(`MIG_01_V130DisposeNullRefDialog_DismissedCleanlyAndOtherDialogsPreserved`로 정상 닫기 및 무관한 대화상자 미닫기 회귀 검증).

2. **`19:13:45` 데스크톱 `PID 11236`의 실행 경위 및 `Microsoft.Web.WebView2.Core.dll` 점유**:
   - 타임라인: `19:13:43.4`에 `PID 9912`가 종료된 직후 `Updater(PID 10812)`가 `.NET 10.0.15` 런타임을 백그라운드에서 다운로드·압축 해제(`19:13:43.468`~`19:13:46.263`, 화면 UI 없음)하는 도중인 `19:13:45.657`에 `PDFMathTranslate-Desktop.exe(PID 11236)`가 새로 시작되었다. `v1.3.0` 코드, `Updater`, `Run-Mig01-Sandbox.ps1` 전체의 `Process.Start` 경로에는 이 시점에 데스크톱을 실행하는 코드가 없으므로 외부 실행(창이 닫힌 뒤 바로가기 재실행 등)으로 확인된다.
   - `PID 11236`은 `DesktopWindow` 생성 및 `Connect()` JIT 컴파일 과정에서 `Microsoft.Web.WebView2.Core.dll`을 이미지 섹션으로 로드해 파일 잠금을 유지했다.
   - 그러나 기존 `UpdaterProgram.RunUpdate`는 `WaitForDesktopExit`를 **Step 1(`Preparing` 이전)에서만 1회 호출**하고 `Replacing` 직전에는 재검사하지 않았기 때문에, `19:13:46.291`에 `Replacing`으로 진입해 `Microsoft.Web.WebView2.Core.dll` 덮어쓰기를 20회 재시도(약 3초)한 뒤 `IOException`으로 자동 롤백했다(`19:13:49.591`, 롤백 중 `KillInstalledAppProcesses`가 `PID 11236`을 종료하고 `PID 4040` 재실행).
   - **해결**:
     - `UpdaterProgram.RunUpdate`의 `CreateAppBackup` 직후이자 `Replacing` 진입(`replacementStarted = true`) **직전**에 **2차 `WaitForDesktopExit` 게이트(`"파일 교체 직전"`)**를 추가하고, 감지된 설치 경로 프로세스의 `PID`·프로세스명을 로그에 명시하도록 보강했다(`MIG_01_DesktopLaunchedDuringPreparing_PreReplacingGateWaitsOrFailsSafely`).
     - 루트 파일 교체(Step 6) 시 대상 파일과 스테이징 파일의 크기·SHA-256이 동일하면 불필요한 덮어쓰기를 건너뛰어(`"동일 루트 파일 유지(SHA-256 일치)"`) 변경 없는 WebView2 DLL 잠금 충돌을 원천 회피하도록 개선했다(`MIG_01_IdenticalWebView2DllLockedReadOnly_SkippedSafelyWhenSha256Matches`).

3. **클린 Windows Sandbox 내 VC++ 2015–2022 x64 런타임 부재 (`pymupdf._extra` ImportError)**:
   - `server-*.log` 확인 결과 클린 Sandbox에 VC++ 2015–2022 x64 재배포 패키지가 없어 `pdf2zh.exe`가 `ImportError: DLL load failed while importing _extra`로 즉시 종료되었다.
   - **해결**: `scripts/Run-Mig01-Sandbox.ps1`에서 Sandbox 내부(WDAG 가드 이후) 시작 시 `HKLM:\SOFTWARE\Microsoft\VisualStudio\14.0\VC\Runtimes\x64` 설치 여부를 점검하고, 미설치 시 마운트된 엔진 폴더(`C:\MigTest\engine\pdf2zh`)의 번들 `vc_redist17.x64.exe`를 무인 설치(`/install /quiet /norestart`)한 뒤 `v1.3.0`을 설치·실행하도록 보강했다. 또한 매 실행 시작 시 `$OutDir\diag`를 초기화해 직전 실행 로그가 섞이지 않도록 정리했다.

### 2.6 Sandbox MIG-01·05·07 통과 (`v2.0.0-migtest.3`) 및 용어집 XAML 오류 수정
1. **Windows Sandbox MIG-01·05·07 최종 통과 (`2026-12-06 20:00`, `v2.0.0-migtest.3`, 커밋 `55eba8e`)**:
   - `MIG-01`: `19:58:27` `v1.3.0` 종료 NRE 대화상자 자동 닫기(`IDOK`) → `.NET 10.0.15` 런타임 설치 → 동일 WebView2 DLL 유지 → `19:58:36` `Committed` (Auto=PASS, User=PASS).
   - `MIG-05`: `20:00:03` v2 UI 수동 롤백 → `20:00:16` `v1.3.0` 복구 및 재실행 (Auto=PASS, User=PASS).
   - `MIG-07`: `20:00:34` `v1.3.0` UI 재업그레이드 → `dotnet\` 런타임 재사용(재다운로드 0회) → `20:00:43` `Committed` (Auto=PASS, User=PASS).
2. **용어집(`GlossaryPage`) 진입 시 `StaticResourceExtension` 예외 원인 및 수정**:
   - **원인 (`app-20261206.log`)**: `GlossaryPage.xaml:64`의 `<Style TargetType="ListViewItem" BasedOn="{StaticResource {x:Type ListViewItem}}">`가 `Application.Resources`(WPF-UI `ThemesDictionary`/`ControlsDictionary`)에 `System.Windows.Controls.ListViewItem` 키가 없어 `XamlParseException` (`이름이 'System.Windows.Controls.ListViewItem'인 리소스를 찾을 수 없습니다`)을 발생시켰다.
   - **연계 결함 (`App.xaml.cs`)**: `Updater`가 `--verify-update`로 띄운 대화형 세션(`--verify-update-exit` 미지정)에서 핸드셰이크 완료 후에도 `_isHeadlessProbe = true`가 유지되어 첫 `DispatcherUnhandledException`이 처리되지 않고 앱이 종료되는 문제도 함께 확인·수정했다(핸드셰이크 완료 후 `_isHeadlessProbe = false` 전환 및 `e.Handled = true` 선행 설정).
   - **수정 및 회귀 검증**:
     - `src/App/Views/GlossaryPage.xaml`: `BasedOn="{StaticResource {x:Type ListViewItem}}"` 제거 (`<Style TargetType="ListViewItem">`로 기본 테마 스타일 상속).
     - `tests/App.Tests/PageXamlLoadTests.cs`: 용어 0개 상태에서 WPF STA 실제 로드(`GlossaryPage_LoadsWithZeroGlossaries_AndAfterRefresh`) 및 `StaticResource {x:Type` 금지 검증 추가 (구 XAML에서 실패·수정본에서 통과 확인).
     - 패키지 설치본 검증: `dist\PDFMathTranslate-Desktop-v2.0.0-win64.zip`을 격리 폴더에 풀어 `.NET 10.0.15` 런타임 배치 후, 용어 0개(`GLOSSARY_COUNT=0`) 빈 `--userdata`로 `PDFMathTranslate-Desktop.exe --probe-pages` 실행 → `ViewerPage → GlossaryPage → 전체 페이지 → ViewerPage → GlossaryPage` 전환 `STATUS=OK`, `app*.log` Error/Critical 0건 확인.

### 2.7 별도 Windows Sandbox `MIG-03` 실증 통과 (`2026-12-06 20:36`, `v2.0.0-migtest.3`)
- **검증 환경**: 별도 Windows Sandbox (`.devenv\work\mig03-sandbox\Mig03-Sandbox.wsb`, `scripts/Run-Mig03-Sandbox.ps1`). 공개 `v1.3.0` Setup(SHA-256 `D44F64EF058C...`) + 실제 엔진(`v2.10.2`) 설치 후, Sandbox 내부 `hosts`에서 `builds.dotnet.microsoft.com`만 `127.0.0.1` / `::1`로 차단.
- **실행 타임라인 (`diag\app-updates.log`)**:
  - `20:36:19.025`: `v1.3.0` UI에서 `v2.0.0-migtest.3` ZIP 다운로드·SHA-256 검증(`09238141B9CD...`)·스테이징 정상 완료 → 독립 업데이트 실행기 시작 (`PID 7892`, `recoveredTrailingSlash=True`).
  - `20:36:21.410`: `v1.3.0` 종료 중 알려진 `Dispose(NullReferenceException)` 대화상자 감지(`PID 5400`) → `IDOK` 전송으로 정상 종료.
  - `20:36:22.511` → `20:36:38.050`: `Preparing` 단계에서 `.NET 10.0.15` 런타임 다운로드(`windowsdesktop-runtime-10.0.15-win-x64.zip`) 3회 시도 후 차단 실패(`Unable to connect to the remote server`).
  - `20:36:38.055`: 루트 파일을 전혀 수정하지 않은 채 `update-state.json`(`state="Failed"`, `phase="PreparingFailed"`) 기록 후 `PDFMathTranslate-Desktop.exe`(`v1.3.0`) 자동 재실행.
- **자동·사용자 검증 결과 (`mig03-sandbox-report.md`: Auto=PASS / User=PASS)**:
  - 업데이트 전 스냅샷한 설치 루트 파일 **8건**(`PDFMathTranslate-Desktop.exe`, `PDFMathTranslate-Updater.exe`, `engine-manifest.json`, `Microsoft.Web.WebView2.Core.dll`, `Microsoft.Web.WebView2.WinForms.dll`, `WebView2Loader.dll`, `WebView2-LICENSE.txt`, `desktop-install.json`) **SHA-256 100% 불변** (변경 0건).
  - `desktop-install.json`: `format=2`, `appVersion="1.3.0"`, `activeTag="v2.10.2"` 유지.
  - HKCU `DisplayVersion=1.3.0` 유지, `dotnet\` 미생성, `app\` 미생성, `v130-output.dual.pdf` 및 `config.v3.toml` SHA-256 불변.
  - 실제 `v1.3.0` UI 창 자동 재실행 확인(사용자 확인 PASS).

---

## 3. 보안·호환성 조건 준수 기록 (조건 A~E)

### 조건 C: `VERSION=2.0.0` 변경이 운영 `v1.3.0` 사용자에게 영향을 주지 않는 근거
- 운영 `v1.3.0`의 `AppUpdateManager.CheckForUpdates` (`src/Lifecycle/Update/AppUpdateManager.cs:197-222`)는 GitHub API `GET /repos/july0718/PDFMathTranslate-Desktop/releases?per_page=10`만 조회하며, **`draft == false && prerelease == false`인 정식 GitHub Release**의 자산(`PDFMathTranslate-Desktop-v*-win64.zip`)만 후보로 채택한다.
- `VERSION`과 `engine-manifest.json`의 `2.0.0` 상향은 `develop/v2.0.0` 브랜치 커밋에만 존재하며, `.github/workflows/release.yml`의 `Publish GitHub Release` 단계는 `refs/tags/v*` 태그 푸시에서만 실행되고 브랜치 푸시에서는 건너뛴다(`skipped`).
- 따라서 `main` 브랜치, 태그, 운영 저장소의 GitHub Releases를 변경하지 않는 한 운영 `v1.3.0` 설치본에는 어떠한 영향도 없다.

### 조건 D: `RuntimeManager` 허용 도메인 (최소 허용 원칙) 및 고정 SHA-512
- 허용 다운로드 도메인 (HTTPS 전용, `src/Lifecycle/Runtime/RuntimeManager.cs` `AllowedRuntimeHosts`):
  1. `builds.dotnet.microsoft.com` *(최소 허용 원칙에 따라 `dotnetcli.azureedge.net` 제거 및 차단 테스트 추가)*
  - (`127.0.0.1` / `localhost` HTTP는 자동화 테스트에서 `allowLocalHttp == true`를 명시한 경우에만 허용되며, 프로덕션 기본값은 `false`이다.)
- 고정 `.NET 10.0.15` 공식 패키지 및 검증된 SHA-512:
  - `windowsdesktop-runtime-10.0.15-win-x64.zip` (`39,170,881` bytes)
    - URL: `https://builds.dotnet.microsoft.com/dotnet/WindowsDesktop/10.0.15/windowsdesktop-runtime-10.0.15-win-x64.zip`
    - SHA-512: `d82ee2e70f0c1ee7af3a908a944541993782aa80a3fd2b2e02a3fdf27edc81c0ad946f14a3fe34bae295f1b7a23f5d35a466239726e4457bb200de0344e077c4`
  - `dotnet-runtime-10.0.15-win-x64.zip` (`36,980,907` bytes)
    - URL: `https://builds.dotnet.microsoft.com/dotnet/Runtime/10.0.15/dotnet-runtime-10.0.15-win-x64.zip`
    - SHA-512: `06f0bedd59ae4ac722ada805a6d6bbf605bcdc790c71f59b7003878072902b5cde5dec8c40c0baa81192660d4748e9d79afdbdcb0c0ea9d6b821d0a044c4c6dd`

### 조건 E: 보호 대상 기준선 검증 및 호스트 HKCU 손상 사고·복구·재발 방지 기록
- `%USERPROFILE%\.config\pdf2zh\config.v3.toml` SHA-256:
  - Phase 7a 시작 전: `ABD93A9F8A671C749C760795DADDA0526775FDED4312F1E39813761D3F4DACDC`
  - Commit 1~6 완료 후: `ABD93A9F8A671C749C760795DADDA0526775FDED4312F1E39813761D3F4DACDC` (**불변**)
- `%LOCALAPPDATA%\PDFMathTranslate-Desktop`:
  - 최상위 항목 수 `18`개 전 커밋 **불변** (호스트 운영 설치 무접촉).
- **호스트 `HKCU\Software\Microsoft\Windows\CurrentVersion\Uninstall\PDFMathTranslate-Desktop` 손상 사고 및 재발 방지**:
  - **손상 사실**: 격리 수정 이전의 레거시 테스트 실행으로 인해 호스트 운영 HKCU Uninstall 키가 삭제된 임시 폴더를 가리키도록 덮어써져 있었다.
    1. Phase 7a 착수 전(Phase 1~3 등 이전 `LEG-05`/`LEG-06` 실행 시점으로 추정): `SetupApp.cs`가 `--reg-subkey`를 하위 `Install.ps1`에 전달하지 않아 `DisplayVersion=1.3.0`, `InstallLocation=%TEMP%\pmt-noconsole-818d98e7\installed`로 덮어씀.
    2. Phase 7a Commit 1의 최초 `LEG-03` (`Run-AppUpdateTests.ps1`) 실행 시점(이전 Phase 1~3 `LEG-03`에서도 동일 결함 존재): `AppUpdateTests.cs`가 `Updater.exe` 호출 시 `--skip-registry`를 생략해 `DisplayVersion=1.2.1`, `InstallLocation=%TEMP%\pmt-appupdate-test-e8862d4d\installed`(삭제된 임시 폴더)로 덮어씀.
  - **복구**: 에이전트는 호스트 레지스트리를 직접 수정하지 않았으며, 사용자가 **2026-12-06 17:19**에 운영 `1.3.0` 값으로 직접 복구하였고 이후 정상 유지 중이다(Commit 6 검증 실행은 복구 직전에 수행되었으며 실행 전후 불변 확인). 초기 예비 보고서에서 손상 사실 대신 "보존"으로만 기재했던 보고 누락을 본 문서에서 정정한다.
  - **근본 수정 및 재발 방지**:
    - `src/Setup/SetupApp.cs`: `-SkipRegistry` / `-RegistrySubKey`를 `Install.ps1`에 전달하도록 수정 (`aefac19`).
    - `tests/legacy/AppUpdateTests.cs`: 업데이트 및 수동 롤백 `Updater.exe` 호출에 `--skip-registry` 추가 (`aefac19`, `2536553`).
    - `tests/legacy/HkcuGuard.ps1` 신설 및 7개 LEG 스크립트 전체(`Run-BackendTests`, `Run-EngineManagerTests`, `Run-AppUpdateTests`, `Run-MaintenanceTests`, `Test-Installer`, `Test-Setup`, `Test-NoConsoleWindows`)에 강제 연동: 실행 전후 `HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\PDFMathTranslate-Desktop*` 전체 키·값을 스냅샷 비교해 1개라도 변경되면 즉시 **FAIL** 처리한다.
