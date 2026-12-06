# 01. 기존 시스템(v1.3.0) 분석

- 분석 기준: `develop/v2.0.0` 브랜치 = `main` = 태그 `v1.3.0` (커밋 `600ac7f`)
- 분석 방법: 소스 전체 정적 분석 + 개인 PC 설치본(`%LOCALAPPDATA%\PDFMathTranslate-Desktop`) 읽기 전용 확인
- 이 문서에서 "확인됨"은 소스/설치본에서 직접 확인한 사실, "추정"은 코드로부터의 추론이다.

## 1. 저장소 구조

```text
PDFMathTranslate-Desktop/
├── .github/workflows/release.yml   # windows-latest, 빌드·테스트·패키징·Release 게시
├── assets/desktop.ico
├── docs/ (APP_UPDATES, ENGINE_UPDATES, INSTALL, MAINTENANCE)
├── installer/Install.ps1 (759줄), Install.cmd
├── scripts/Build.ps1 (csc.exe 직접 호출), Package.ps1 (ZIP + Setup.exe + .sha256)
├── src/  (총 약 5,900줄, 11개 .cs, 단일 네임스페이스 없음)
├── tests/ (C# 테스트 하네스 + PowerShell 러너 + Python 번역 스모크)
├── vendor/webview2-1.0.3537.50/ (Core/WinForms DLL, Loader, LICENSE)
├── engine-manifest.json, VERSION(1.3.0), CHANGELOG, README(_ko), LICENSE(AGPL-3.0), THIRD_PARTY_NOTICES
```

빌드 산출물(3개 EXE, 모두 .NET Framework 4.x, x64, `winexe`):

| 산출물 | 포함 소스 | 비고 |
|---|---|---|
| `PDFMathTranslate-Desktop.exe` | Desktop, Backend, UpdateCoordinator, EngineManager, EngineDialog, AppUpdateManager, AppUpdateDialog, MaintenanceCore, MaintenanceDialog | WebView2 WinForms 참조 |
| `PDFMathTranslate-Updater.exe` | Updater, UpdateCoordinator, Backend, EngineManager, AppUpdateManager, MaintenanceCore, MaintenanceDialog | 프레임워크 어셈블리만 참조 → **단일 파일로 복사·실행 가능** |
| `PDFMathTranslate-Desktop-Setup-v*-win64.exe` | SetupApp + Maintenance/Update/Engine 코어 | 릴리스 ZIP을 `payload.zip` 리소스로 내장 |

> 공통 코드는 프로젝트/어셈블리가 아니라 **소스 파일을 여러 EXE에 중복 컴파일**하는 방식이다.

## 2. 설치 레이아웃 (개인 PC에서 확인됨)

```text
%LOCALAPPDATA%\PDFMathTranslate-Desktop\
├── PDFMathTranslate-Desktop.exe / -Updater.exe / engine-manifest.json
├── Microsoft.Web.WebView2.Core.dll / .WinForms.dll / WebView2Loader.dll / WebView2-LICENSE.txt
├── LICENSE, README.md, README_ko.md, THIRD_PARTY_NOTICES.md
├── PDFMathTranslate-Desktop.exe.bak        # 출처 불명 잔여 파일 (위험 R-EX-09)
├── desktop-install.json                    # {"product","format":2,"appVersion":"1.3.0","previousAppVersion":"1.2.0","activeTag","release","updatedAt"}
├── WebView2\                               # WebView2 사용자 데이터 폴더
├── logs\  (desktop-*.log, server-*.log, app-updates.log, engine 업데이트 로그)
├── backups\app\v<이전버전>\                # 앱 파일 백업(1세대만 유지)
├── updates\ (engine-release-cache.json, app\{cache,staging,runner,update-state.json})
└── runtime\
    ├── active-engine.json                  # {"format":1,"activeTag","babelDocVersion","activeExePath"(상대),"previousTag","previousExePath"}
    └── versions\v2.10.2\pdf2zh\
        ├── pdf2zh.exe (PyStand 런처), _pystand_static.int (런처 스크립트)
        ├── runtime\ (임베디드 CPython 3.13: python.exe, pythonw.exe, python313._pth …)
        ├── site-packages\ (pdf2zh_next 2.10.2, babeldoc 0.7.1, gradio 5.35.0, fastapi, uvicorn, pydantic 2.11 …)
        ├── offline_assets_<sha>\ (+ .zip)
        └── pdf2zh_files\                   # ★ WebUI 번역 결과물이 엔진 버전 폴더 안에 저장됨
```

원본 사용자 설정: `%USERPROFILE%\.config\pdf2zh\config.v3.toml` (+ `default\<버전>.toml`, `config.fake.pdf`). 확인된 섹션: `[basic] [translation] [pdf] [gui_settings]` 및 서비스별 `[<service>_detail]`, `[term_<service>_detail]`. **API 키가 평문으로 저장되는 구조**이다(원본 엔진의 설계).

## 3. 파일·클래스별 역할 및 주요 함수

### 3.1 `src/Backend.cs` — 번역 서버(Gradio) 프로세스 관리
- `Backend(exePath, logDir, port=7860)`
- `EnsureReady(status, cancel)`: 포트별 named mutex(`Local\PDFMathTranslateDesktop.ServerStart.<port>`) 획득 후 `WaitForServer`.
- `WaitForServer`: 포트 리스닝 여부(`GetActiveTcpListeners`, 실패 시 TCP connect) → `GET /config`의 `title == "PDFMathTranslate - PDF Translation with preserved formats"` 이고 `components`,`dependencies` 존재 시 "Product"로 판정 → **외부 서버 재사용**. 다른 응답이면 실패. 미리스닝이면 `StartOwned()`. 최대 5분.
- `StartOwned()`: `pdf2zh.exe --gui --server-port <port>`를 `ServerJob.Start`로 실행, 로그 `logs\server-*.log`.
- `ServerJob`: 이름 없는 **Job Object** 생성 → `CreateProcess(CREATE_SUSPENDED | CREATE_NO_WINDOW)` → Job에 할당 → Resume. 표준입력 NUL, stdout/stderr → 로그 파일. 환경변수 `BROWSER="./runtime/pythonw.exe" -c pass %s`(Gradio의 브라우저 자동 열기 무력화), `PYTHONUNBUFFERED=1`, `PYTHONIOENCODING=utf-8`. 종료는 `TerminateJobObject`만 사용(PID/이름 kill 금지).
- `IsTranslationBusy()`: `GET /gradio_api/queue/status`의 `queue_size > 0`. 예외 시 `false`.
- `OwnsServer`: Job의 ActiveProcesses ≠ 0.

### 3.2 `src/Desktop.cs` — WinForms 메인 창
- `DesktopApp.Main`: DPI aware, `--verify-update <file>` 인자 처리, 사용자 SID 기반 단일 인스턴스 mutex + Activate 이벤트.
- `DesktopWindow`: 메뉴(파일/번역 엔진/도움말), 트레이 아이콘(닫기 = 트레이로 숨김), `Connect()`에서 `Backend.EnsureReady` → WebView2 환경 생성(`root\WebView2`) → `http://localhost:7860/` 표시.
- 네비게이션 제한: `localhost/127.0.0.1/[::1]:7860` 외 URL은 차단, 사용자 클릭 시 외부 브라우저(http/https만).
- 다운로드는 WebView2 기본 UI 사용, `activeDownloads` 카운트.
- **업데이트 핸드셰이크**: `NavigationCompleted` 성공 시 `OK|<version>`, 실패 시 `FAIL|...`를 `--verify-update` 파일에 기록.
- `CanModifyEngine()`: UpdateLock 프로브, 다운로드 중, 연결 중, 외부 서버 연결, `IsTranslationBusy()` 순으로 차단.
- 백그라운드 엔진/앱 업데이트 확인 → 트레이 풍선 알림.

### 3.3 `src/EngineManager.cs` — 번역 엔진 버전 관리 (1,187줄)
- 매니페스트 로드(`engine-manifest.json`, 내장 기본값 fallback), 호환성(`Compatible/Unverified/...`).
- `GetInstalledEngine()`: `runtime\active-engine.json` 우선, 없으면 v1.0 레거시 `runtime\pdf2zh\pdf2zh.exe`.
- `CheckEngineUpdates(force)`: GitHub API + 캐시(`updates\engine-release-cache.json`).
- `SelectCompatibleWindowsAsset`, `ExtractBabelDocVersion`, `ParseSha256Digest`.
- `DownloadWithRetry`(3회, SHA-256 검증), `ExtractZipSafely`(위험 경로 정규식), `ValidateEngineDirectory`.
- `ProbeEngine`: 빈 포트에서 `Backend`로 격리 기동 확인(최대 3분) 후 종료.
- `InstallOrUpdateEngine`: UpdateLock → 다운로드 → 검증 → 프로브 → `runtime\versions\<tag>`로 이동 → 기존 서버 정지 → `active-engine.json` 갱신 → 재시작 실패 시 자동 롤백.
- `RollbackToPrevious`, `CleanupOldVersions`, `WriteActiveEngineState`.

### 3.4 `src/EngineDialog.cs` — 엔진 관리 WinForms 대화상자 (UI 전용, 로직은 EngineManager)

### 3.5 `src/AppUpdateManager.cs` — 앱 자체 업데이트
- `CheckForUpdates`: `GET /repos/<desktopRepo>/releases?per_page=10`, **draft/prerelease 제외**, 첫 번째로 자산명 정규식 `^PDFMathTranslate-Desktop-v\d+\.\d+\.\d+.*-win64\.zip$`에 맞는 릴리스 선택. SHA-256은 asset `digest` 또는 `.sha256` 자산.
- `IsAllowedDownloadUrl`: github 계열 호스트만 허용(테스트용 localhost 옵션).
- `DownloadAndStageUpdate`: 크기·SHA-256 검증 → `ExtractAppZipSafely`(**총 압축 해제 100MB 상한**, 위험 경로 정규식) → `ValidateStagedAppDirectory`(필수 파일, `engine-manifest.json`의 `desktopAppVersion` == 목표, Desktop.exe `FileVersion` == 목표).
- `LaunchUpdaterForStagedUpdate`: **스테이징된(신규 버전의) Updater.exe를 우선 사용**하여 `updates\app\runner\`로 복사 후 실행. 인자: `--install-root --staging-dir --target-version --from-version --parent-pid`.
- `RecoverInterruptedUpdateIfNeeded`: 상태가 `Replacing/Verifying`이고 락이 비어 있으면 백업에서 ExplicitAppFiles(Desktop.exe 제외) 복원.

### 3.6 `src/AppUpdateDialog.cs` — 앱 업데이트 WinForms UI

### 3.7 `src/UpdateCoordinator.cs` — 공통 업데이트 규약
- `ExplicitAppFiles`(11개) / `RequiredAppFiles`(8개) 허용 목록.
- `UpdateLock`: 설치 경로 해시 기반 named mutex `Local\PDFMathTranslateDesktop.UpdateLock.<hash>` + 프로세스 내 중복 방지.
- 트랜잭션 상태 파일 `updates\app\update-state.json` (Idle/Staged/Replacing/Verifying/Committed/RolledBack/Failed).
- `AssertNotReparsePoint`, `AssertValidInstallRoot`, 재시도 복사/교체, 영수증(`desktop-install.json`) 버전 갱신, SemVer 비교(`^v?(\d+)\.(\d+)(?:\.(\d+))?` → 4자리 FileVersion도 비교 가능).

### 3.8 `src/Updater.cs` — 독립 업데이트/유지보수 실행기
- 모드: `--maintenance|--repair|--diagnostics|--storage`(MaintenanceDialog), `--uninstall`(TEMP로 자기 복사 후 실행), `--rollback`, `--recover`, 기본(업데이트).
- `RunUpdate`: 부모 종료 대기 → ExplicitAppFiles 백업 → `Replacing` → **ExplicitAppFiles 중 스테이징에 있는 파일만** 복사 → 영수증 갱신 → `Verifying` → 신규 Desktop.exe `--verify-update` 실행 → 핸드셰이크 `OK|<ver>` 대기(기본 45초) → `Committed` + HKCU 등록 → 스테이징 삭제 → **이전 백업 전부 삭제(1세대 유지)**. 실패 시 자동 롤백 후 이전 앱 재실행.

### 3.9 `src/MaintenanceCore.cs` / `src/MaintenanceDialog.cs` — 유지보수
- `InstallRegistry`(HKCU Uninstall 키), `RuntimeEnvironmentCheck`(WebView2, VC++, 포트, 시스템 경로), `ShortcutHelper`, `StorageManager`(분석/정리), `EnvironmentDiagnostics`(+ 사용자명 마스킹 보고서), `RepairManager`, `UninstallManager`(3모드, 허용 목록 기반 삭제, 엔진 폴더의 `pdf2zh_files` 보존 복사).

### 3.10 `src/SetupApp.cs` — 단일 Setup.exe
- `payload.zip` 추출 → 기존 설치(영수증) 있으면 MaintenanceDialog, 없으면 8단계 마법사. 실제 설치는 숨김 PowerShell로 `Install.ps1` 실행. `--silent` 설치/복구/제거 지원.

### 3.11 `installer/Install.ps1`
- 엔진 채널(Stable/Latest/Specific), 로컬 소스 탐색 또는 자동 다운로드, SHA-256 검증, 엔진 검증, 앱 파일(`$appFiles` 7개) 복사, 바로가기, 영수증, HKCU 등록.

## 4. 모듈 간 의존성

```mermaid
graph LR
  Desktop --> Backend
  Desktop --> EngineManager
  Desktop --> AppUpdateManager
  Desktop --> EngineDialog --> EngineManager
  Desktop --> AppUpdateDialog --> AppUpdateManager
  Desktop --> MaintenanceDialog --> MaintenanceCore
  EngineManager --> Backend
  EngineManager --> UpdateCoordinator
  AppUpdateManager --> UpdateCoordinator
  AppUpdateManager --> EngineManager
  MaintenanceCore --> EngineManager
  MaintenanceCore --> UpdateCoordinator
  Updater --> UpdateCoordinator
  Updater --> MaintenanceDialog
  Updater --> MaintenanceCore
  SetupApp --> MaintenanceDialog
  SetupApp --> AppUpdateManager
  SetupApp -. "숨김 PowerShell" .-> InstallPs1[Install.ps1]
```

UI 코드(WinForms)와 로직이 대체로 분리되어 있어 **로직 클래스는 재사용 가능**하나, JSON 처리에 `System.Web.Extensions.JavaScriptSerializer`(.NET Framework 전용)를 사용한다.

## 5. 주제별 동작 요약

| 주제 | 현재 방식 |
|---|---|
| 번역 백엔드 실행/종료 | `pdf2zh.exe --gui --server-port 7860`, Job Object 소유, `TerminateJobObject` 종료 |
| 외부 서버 재사용 | 7860에서 `/config` title 일치 시 재사용(소유하지 않음) |
| WebView2 | 런타임은 설치 시 점검(Install.ps1 `Test-WebView2Runtime`), SDK DLL은 NuGet에서 빌드 시 복원, 사용자 데이터 `root\WebView2` |
| 사용자 설정 | 앱 자체 설정 없음. 번역 설정은 전부 원본 WebUI → `config.v3.toml` |
| 결과물 | WebUI가 엔진 cwd 기준 `pdf2zh_files\`에 생성, WebView2 다운로드로 Downloads 폴더에 저장 |
| 엔진 버전 관리 | `runtime\versions\<tag>` + `active-engine.json`(활성/이전 1세대) |
| 앱 업데이트 | GitHub Release ZIP → 스테이징 → 스테이징된 Updater가 허용 목록 파일 교체 → 핸드셰이크 |
| 설치/복구 | Setup.exe(마법사) → Install.ps1, RepairManager |
| 유지보수 | Updater.exe에 통합된 MaintenanceDialog |
| 테스트 | csc로 테스트 하네스 컴파일 후 실행(PowerShell 러너), Python 스모크(Gradio HTTP) |
| CI | windows-latest 단일 잡, 태그 시 `softprops/action-gh-release@v2`로 게시 |

## 6. 재사용 매트릭스 (Reuse / Refactor / Replace / Deprecate)

| 대상 | 분류 | v2.0.0 처리 | 근거 |
|---|---|---|---|
| `Backend.ServerJob` (Job Object 실행) | **Refactor** | `JobObjectProcess`로 추출, Python 브리지·레거시 WebUI 양쪽에서 사용. `JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE` 옵션 추가 | 검증된 무콘솔·소유권 모델 |
| `Backend` (Gradio 서버 대기/식별) | **Refactor** | `LegacyWebUiHost`로 축소: 레거시 WebUI 모드 전용 | 기본 번역 경로가 아님 |
| `Backend.IsTranslationBusy` | **Deprecate** | 자체 `JobActivityRegistry`로 대체. 레거시 모드에서는 "레거시 세션 활성"으로 보수 판단 | 대기열만 감지(결함 D-03) |
| `Desktop.cs` (WinForms 창, 메뉴, 트레이, WebView2 호스팅) | **Replace** | WPF `MainWindow`/Shell, 트레이, 단일 인스턴스, 핸드셰이크 로직은 개념 재사용 | UI 전면 교체 |
| `Desktop.cs` 단일 인스턴스·핸드셰이크·네비게이션 제한 로직 | **Refactor** | `SingleInstanceService`, `UpdateHandshakeWriter`, `WebViewSecurityPolicy`로 이식 | 검증된 동작 보존 |
| `EngineManager` | **Refactor** | 다중 타깃(net48 + net10) 공유 소스, JSON 계층만 shim으로 교체, 원자적 상태 쓰기 수정 | 핵심 기능 유지 |
| `EngineManager.ProbeEngine` | **Refactor** | Gradio 기동 프로브 + **브리지 `hello/selftest` 프로브** 추가 | v2 연동 방식 검증 필요 |
| `EngineDialog` | **Replace** | WPF `EngineManagementPage` | UI 교체 |
| `AppUpdateManager` | **Refactor** | 다중 타깃, v2 패키지 검증 규칙(앱 디렉터리 트리) 추가, 허용 목록 → 매니페스트 기반 | v2 레이아웃 |
| `AppUpdateDialog` | **Replace** | WPF `AppUpdatePage` | UI 교체 |
| `UpdateCoordinator` | **Refactor** | 상태 스키마 v2(필드 추가, 하위 호환), 허용 목록을 `app-files.json`(패키지 매니페스트)로 확장 | 레이아웃 확장 |
| `Updater.cs` | **Refactor** | net48 단일 파일 유지. v1.3.0 레거시 인자 호환 + v2 마이그레이션 트랜잭션 + 런타임 프로비저닝 + 진행 창 | v1.3.0이 스테이징 Updater를 실행하므로 핵심 브리지 |
| `MaintenanceCore` | **Refactor** | 신규 디렉터리(`app\`, `dotnet\`, `userdata\`) 인식, 활동 레지스트리 확인, 결과물 보존 범위 확장 | 레이아웃 확장 |
| `MaintenanceDialog` | **Reuse** (소폭 Refactor) | WinForms 유지(Updater.exe 내 독립 실행). 탭 내용만 확장 | 앱 손상 시에도 동작해야 함 |
| `SetupApp` | **Refactor** | 페이로드에 v2 앱 트리 포함, .NET 런타임 단계 추가, 마법사 단계 갱신 | |
| `installer/Install.ps1` | **Refactor** | `$appFiles` → 패키지 매니페스트 기반 복사, 런타임 프로비저닝 호출(Updater.exe `--provision-runtime`) | |
| `scripts/Build.ps1` | **Replace** | `dotnet build/publish` 오케스트레이터(솔루션) | csc 직접 호출 불가(WPF/XAML) |
| `scripts/Package.ps1` | **Refactor** | 트리 패키징, 100MB/경로 규칙 사전 검증, 매니페스트·SHA-256 생성 | |
| `.github/workflows/release.yml` | **Refactor** | `setup-dotnet`(10.0.x), 단계 추가, 릴리스 본문 템플릿화, v2 태그는 prerelease → 정식 단계적 게시 | |
| `tests/*.cs` + `Run-*.ps1` | **Reuse** | net48 코드 회귀 테스트로 유지(대상 경로만 수정) | |
| `tests/Test-TranslationSmoke.py` | **Reuse** | 레거시 WebUI 회귀용으로 유지, 브리지 스모크 신규 추가 | |
| `tests/Test-NoConsoleWindows.ps1` | **Reuse/확장** | 브리지·런타임 경로 추가 | |
| `vendor/webview2-*` | **Refactor** | NuGet 패키지 참조로 이전. 단 루트에 Core/WinForms/Loader DLL은 **v1.3.0 검증 통과용으로 계속 배포** | 마이그레이션 제약 |
| 원본 Gradio WebUI 표시 | **Deprecate → Legacy** | "레거시 WebUI 모드"(명시적 실행) | |

## 7. 발견된 결함 및 설계 위험 (이번 단계에서 수정하지 않음)

| ID | 위치 | 내용 | 영향 | v2 대응 |
|---|---|---|---|---|
| D-01 | 원본 `gui.py` `demo.launch(server_name="0.0.0.0")` | 레거시 서버가 **모든 인터페이스에 바인딩** → 같은 네트워크에서 접근 가능, 방화벽 프롬프트 가능 | 보안(중) | 기본 경로는 포트를 열지 않는 stdio 브리지. 레거시 모드는 명시적 실행+경고+종료 시 즉시 중지 |
| D-02 | `EngineManager.CleanupOldVersions` | 비활성 엔진 폴더를 통째로 삭제 → 해당 폴더의 `pdf2zh_files\`(사용자 번역 결과) **동반 삭제** | 데이터 손실(높음) | v2에서 정리 전 보존 이동, 결과물을 엔진 폴더 밖에 저장 |
| D-03 | `Backend.IsTranslationBusy` | `queue_size`는 대기 이벤트 수로, **처리 중인 작업은 포함되지 않을 가능성이 높음**(미검증). 예외 시 `false`(fail-open) | 번역 중 업데이트 허용 위험 | 자체 작업 레지스트리 기반 차단, fail-closed |
| D-04 | `EngineManager.WriteActiveEngineState` | `Delete` 후 `Move`(비원자적) → 중간 크래시 시 활성 엔진 정보 소실(레거시 경로로 fallback) | 중 | `File.Replace` 사용 |
| D-05 | `Updater.RunManualRollback` | `WaitForHandshake` 결과를 무시하고 `RolledBack` 기록 | 낮음 | 결과 반영 |
| D-06 | `Updater.PruneOldAppBackups` | 커밋 시 다른 백업을 전부 삭제 → 롤백 1세대만 가능 | 낮음(의도적일 수 있음) | v2→v1.3.0 롤백용 백업은 "마이그레이션 백업"으로 별도 보존 |
| D-07 | `Updater.ParseArgs` | `--` 로 시작하는 값 처리 불가, 인자 재조합 시 공백만 고려한 인용 | 낮음 | `CommandLineToArgv` 호환 인용 함수 |
| D-08 | `UninstallManager` 실행 중 검사 | `MainModule` 접근 예외를 무시(fail-open) | 낮음 | 활동 mutex 확인 추가 |
| D-09 | 설치본 | 루트에 `PDFMathTranslate-Desktop.exe.bak` 잔존(코드상 생성 경로 미확인) | 낮음 | 진단 항목으로 표시만, 자동 삭제 금지 |
| D-10 | `Backend.CheckIdentity` | 서버 식별을 UI 제목 문자열에 의존 → 원본 버전에서 제목 변경 시 연결 실패 | 중(레거시 한정) | 레거시 모드에서만 사용, 실패 시 명확한 오류 |
| D-11 | 결과물 저장 | 결과가 엔진 버전 폴더(`pdf2zh_files`)와 Downloads에 분산 | 중 | v2는 사용자 지정 출력 폴더 + 기록 DB |
| D-12 | 원본 엔진 | `config.v3.toml`에 API 키 평문 저장, WebUI 저장 시 자동 기록 | 보안(중) | v2는 DPAPI 저장소를 기준으로 하고 원본 파일에 쓰지 않음 |
