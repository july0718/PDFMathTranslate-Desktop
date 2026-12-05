# Phase 4 — 작업 관리(Job Management) 검증 결과

- 작성일: 2026-12-06
- 브랜치: `develop/v2.0.0`
- 개발 루트: `<repo>\.devenv` (`.NET SDK 10.0.404`, 앱 전용 런타임 `.NET 10.0.15`, 격리 엔진 `v2.10.2`, 격리 홈 `.devenv\home`)
- 제품 버전: `1.3.0` 유지 (`VERSION` / `desktopAppVersion` 무변경, Phase 7a에서 `2.0.0`으로 상향 예정)

## 1. 커밋 목록

| 순서 | 커밋 | 요약 |
|---|---|---|
| 1 | `d8e936f` | `[v2 Phase 4] fix engine resolution to use EngineManager active engine and CompareSemver` |
| 2 | `01da09c` | `[v2 Phase 4] implement ActivityRegistry (dedicated owner thread, abandoned recovery) and UT-ACT-01` |
| 3 | `29ec3e0` | `[v2 Phase 4] implement JobStateMachine, ProgressEstimator, UT-SM-01/02, and UT-PR-01` |
| 4 | `c72d1bd` | `[v2 Phase 4] implement JobCoordinator, TranslationQueueService, HistoryService, RedactedJobEventLog, and UT-Q-01~03` |
| 5 | `248f9a2` | `[v2 Phase 4] implement SqliteJobStore, JobRecovery, IT-ST-01 (process kill), and IT-BR-05 recovery` |
| 6 | `0a11271` | `[v2 Phase 4] implement QueuePage, HistoryPage, multi-doc enqueue, and UT-VM-02` |
| 7 | *(본 커밋)* | `[v2 Phase 4] docs: record Phase 4 verification results and manual demo guide` |

## 2. 구현 요약 및 사용자 조건 반영

1. **엔진 선택 결함 수정 (`d8e936f`)**
   - `Bootstrapper.ResolveIsolatedEngine`에서 문자열 정렬(`v2.9` > `v2.10`)을 제거.
   - 우선순위: (1) 명시적 `PMT_ENGINE_ROOT` → (2) `Lifecycle.EngineManager.GetInstalledEngine()` 활성 엔진 기록 사용(`active-engine.json` 직접 파싱 금지) → (3) 활성 기록이 없을 때만 `UpdateCoordinator.CompareSemver`로 최신 버전 선택.
   - 운영 설치본(`%LOCALAPPDATA%\PDFMathTranslate-Desktop`) 폴백 금지 유지.
   - 다중 버전(`v2.9.0`, `v2.10.2`) 공존 및 활성 엔진 우선 선택 테스트 추가(`tests/App.Tests/EngineResolutionTests.cs`).

2. **작업 활성 레지스트리 (`01da09c`)**
   - `src/Lifecycle/Activity/ActivityRegistry.cs`: `net48` + `net10.0-windows` 이중 타깃, NuGet 0개, C# 5 문법 준수.
   - Mutex 획득/해제를 전용 소유 스레드(`PmtActivityMutexOwner`)에서만 수행하여 `async` 문맥의 교차 스레드 `ReleaseMutex` `ApplicationException`을 원천 차단.
   - `EnsureIdle`: `AbandonedMutexException` 시 소유자 비정상 종료로 판단해 즉시 해제 후 유휴(`true`) 반환; 고아 `activity.json`(Mutex 미보유)은 유휴 처리; 그 외 예외 및 판정 불가 시 fail-closed(`false`, 차단) 반환.
   - `src/Infrastructure/Lifecycle/ActivityGate.cs`: `IActivityGate` 어댑터.

3. **상태 기계 및 진행률/ETA 추정기 (`29ec3e0`)**
   - `src/Core/Services/JobStateMachine.cs`: `06_JOB_MANAGEMENT.md` 전이표 검증, 단말 상태 역전이 차단, 취소 경합(`CancelRequested` 중 `result` 도착 시 `Completed` + `CompletedDespiteCancelRequest = true`로 산출물 보존).
   - `src/Core/Services/ProgressEstimator.cs`: 단조 증가 진행률, 지수이동평균(EMA) 기반 잔여 시간 추정, `IClock`(`FakeClock`) 주입으로 테스트에서 `Task.Delay`/`Thread.Sleep` 0건.

4. **작업 조율기, 대기열, 이력, 작업별 마스킹 로그 (`c72d1bd`)**
   - `src/Core/Services/JobCoordinator.cs`, `TranslationQueueService.cs`, `HistoryService.cs`: 단일 워커 순차 실행, 대기열 일시중지/재개(개별 작업 일시정지 UI 없음), 대기 작업 취소/상단 이동, 실패·중단 작업 `"다시 번역(처음부터)"` 지원.
   - `src/Infrastructure/Logging/RedactedJobEventLog.cs`: `userdata\jobs\<jobId>\events.log`에 시작/단계 전환/진행률(10% 단위 또는 단계 변경)/취소/완료/오류를 `LogRedactor` 통과 후 UTF-8(BOM 없음)로 기록(비밀번호·API 키 평문 기록 금지).

5. **SQLite WAL 영속화 및 재시작 복구 (`248f9a2`)**
   - `src/Infrastructure/Persistence/SqliteJobStore.cs`: `userdata\jobs.db`에 `PRAGMA journal_mode=WAL; PRAGMA synchronous=NORMAL; PRAGMA busy_timeout=5000;` 적용, 손상 DB 감지 시 `.corrupt-<timestamp>` 백업 후 정상 스키마 재생성.
   - `src/Core/Services/JobRecovery.cs`: 앱 재시작 시 `Starting`/`Running`/`CancelRequested` → `Interrupted`, `Finalizing` → 최종 산출물 존재 시 `Completed` / 미존재 시 `Interrupted`, 미실행 `Queued`가 있으면 대기열 일시중지 상태로 복원.

6. **작업 대기열/번역 기록 UI 및 갱신 코얼레싱 (`0a11271`)**
   - `src/App/Services/UiRefreshTimer.cs`: `IUiRefreshTimer` + `WpfDispatcherRefreshTimer`(250ms, 초당 4회 상한).
   - `src/App/ViewModels/QueueViewModel.cs`: 진행 이벤트 수신 시 dirty 플래그만 세우고 250ms 타이머 틱에서 스냅샷을 일괄 반영. 진행률은 단계명 + 퍼센트(+ ETA)로만 표시(`"페이지 n"` 표기 및 개별 작업 일시정지 UI 없음).
   - `src/App/ViewModels/HistoryViewModel.cs`, `src/App/Views/QueuePage.xaml`, `src/App/Views/HistoryPage.xaml`, `src/App/Views/MainWindow.xaml` 라우팅 및 `TranslateViewModel` 다중 문서 대기열 등록 연동.

## 3. 자동 테스트 결과

### 3.1 빌드 (`.\scripts\Build.ps1`)
- 결과: **PASS** (경고 0개, 오류 0개)
- 산출물: `build\PDFMathTranslate-Desktop.exe` (v1.3.0.0), `build\PDFMathTranslate-Updater.exe` (v1.3.0.0), 전 프로젝트 Release 빌드 통과.

### 3.2 .NET 단위·통합 테스트 (`dotnet test PDFMathTranslate-Desktop.sln -c Release --no-build --filter "Category!=RealEngine"`)
- 총 **107건 / 107건 PASS** (실패 0, 건너뜀 0)

| 프로젝트 | 타깃 | 통과/전체 | Phase 4 핵심 검증 ID |
|---|---|---:|---|
| `PDFMathTranslate.Lifecycle.Tests` | `net10.0-windows` | 17 / 17 | `UT-ACT-01` (전용 스레드 획득/해제, 고아 파일, `AbandonedMutexException`, fail-closed), `UT-VER-01`, `JsonCompat` |
| `PDFMathTranslate.Lifecycle.Tests` | `net48` | 17 / 17 | `UT-ACT-01` (`net48` 동일 검증), `UT-VER-01`, `JsonCompat` 교차 호환 |
| `PDFMathTranslate.Core.Tests` | `net10.0` | 53 / 53 | `UT-SM-01`, `UT-SM-02` (취소 경합), `UT-PR-01` (`FakeClock` sleep 0), `UT-Q-01~03` (대기열/이력/로그 마스킹), `UT-ERR-01`, `UT-SEC-01`, `UT-OPT-01/02` |
| `PDFMathTranslate.Infrastructure.Tests` | `net10.0-windows` | 13 / 13 | **`IT-ST-01`** (실제 자식 프로세스 WAL 쓰기 도중 `Kill(entireProcessTree: true)` → `PRAGMA integrity_check = ok` 및 마지막 커밋 상태 보존), **`IT-BR-05`** (재시작 시 `Interrupted`/`Finalizing` 복구), `IT-BR-01`, `UT-SET-01/02`, `IT-SEC-01` |
| `PDFMathTranslate.App.Tests` | `net10.0-windows` | 7 / 7 | **`UT-VM-02`** (1,000건 폭주 이벤트, `FakeClock` + `ManualRefreshTimer`, sleep 0, 초당 갱신 ≤ 4회 및 최종값 정확), `UT-VM-01`, 다중 버전 엔진 선택(`v2.9.0` vs `v2.10.2` & 활성 엔진 우선) |

### 3.3 Python 브리지 테스트 (`tests/Bridge.Tests`)
- 명령: `.devenv\runtime\versions\v2.10.2\pdf2zh\runtime\python.exe -m unittest discover -s tests/Bridge.Tests -v`
- 결과: **8건 / 8건 PASS** (3.413s)

### 3.4 레거시 회귀 테스트 (`LEG-01~06`)
- `Run-BackendTests.ps1`: **PASS**
- `Run-EngineManagerTests.ps1`: **PASS**
- `Run-AppUpdateTests.ps1`: **PASS**
- `Run-MaintenanceTests.ps1`: **PASS**
- `Test-Installer.ps1`: **PASS**
- `scripts\Package.ps1`: **PASS** (`dist\PDFMathTranslate-Desktop-v1.3.0-win64.zip`, `dist\PDFMathTranslate-Desktop-Setup-v1.3.0-win64.exe`)
- `Test-Setup.ps1`: **PASS**
- `Test-NoConsoleWindows.ps1`: **PASS** (콘솔 창 0건)

### 3.5 앱 전용 런타임 스모크 프로브 (`--probe-shell`)
- 발행 경로: `.devenv\rt-test\app\1.3.0-phase4` (실행 후 임시 폴더 정리)
- 실행: `--probe-shell .devenv\work\phase4-probe.txt --install-root .devenv\work\phase4-installroot --userdata .devenv\work\phase4-userdata`
- 결과: **PASS** (종료 코드 `0`, `STATUS=OK`, `FRAMEWORK=.NET 10.0.15`, 사설 런타임 `.devenv\rt-test\dotnet` 사용, `jobs.db` WAL 생성 및 시작 복구 완료, `logs\app-20261206.log` 기록)

### 3.6 보호 기준선 무결성
- `%USERPROFILE%\.config\pdf2zh\config.v3.toml` SHA-256:
  - 전/후 동일: `abd93a9f8a671c749c760795dadda0526775fded4312f1e39813761d3f4dacdc`
- 운영 설치본 `%LOCALAPPDATA%\PDFMathTranslate-Desktop\` 미접촉.

## 4. 미실행 항목 (정직 기록)

| 항목 | 상태 | 사유 / 예정 |
|---|---|---|
| 원격 GitHub Actions CI | 미실행 | 사용자 push 승인 후 실행 및 결과 보고 예정 |
| 실엔진 기반 다중 작업·강제 종료 수동 시연 (`RE-02`/`IT-BR-05` GUI 확인) | 미실행 | 아래 §5 절차에 따라 사용자 환경에서 수동 확인 가능 |
| `RealEngine` 자동 테스트 (`IT-BR-02~09`) 재실행 | Phase 2에서 6/6 PASS (Phase 4에서 브리지/실엔진 경로 무변경) | 필요 시 `dotnet test --filter "Category=RealEngine"`로 재검증 가능 |

## 5. Phase 4 수동 시연 절차 (격리 환경, 숨겨진 테스트 스위치 없음)

1. 열려 있는 이전 `rt-test\app\1.3.0\PDFMathTranslate.App.exe` 창이 있다면 닫고, 최신 앱을 `.devenv\rt-test\app\1.3.0`에 발행합니다:
   ```powershell
   $dev = "C:\Users\july0\Desktop\PDFMathTranslate-Desktop\.devenv"
   $env:DOTNET_CLI_HOME = "$dev\clihome"
   $env:NUGET_PACKAGES  = "$dev\nuget"
   & "$dev\sdk\dotnet.exe" publish src\App\PDFMathTranslate.App.csproj -c Release -r win-x64 --self-contained false -o "$dev\rt-test\app\1.3.0"
   ```
2. 격리된 `userdata`와 `PMT_BRIDGE_HOME`으로 앱을 실행합니다:
   ```powershell
   $env:PMT_ENGINE_ROOT = "$dev\runtime\versions\v2.10.2\pdf2zh"
   $env:PMT_BRIDGE_HOME = "$dev\home"
   & "$dev\rt-test\app\1.3.0\PDFMathTranslate.App.exe" --userdata "$dev\work\re04-userdata"
   ```
3. **다중 문서 대기열 및 취소 확인**:
   - `번역` 화면에서 PDF 2개 이상을 추가하고 출력 폴더를 `.devenv\work\re04-out`으로 지정한 뒤 `번역 시작`을 클릭합니다.
   - `작업 대기열` 화면에서 실행 중인 작업은 단계명 + 퍼센트(+ ETA)로 표시되고, 대기 중인 작업은 `상단 이동` / `취소`가 동작하는지 확인합니다.
   - `.devenv\work\re04-userdata\jobs\<jobId>\events.log`에 시작/단계 전환/종료 로그가 기록되며 API 키가 평문으로 노출되지 않는지 확인합니다.
4. **강제 종료 후 잔존 프로세스 0개 및 `Interrupted` 복구 확인 (`IT-BR-05` GUI 확인)**:
   - 번역 진행 중 작업 관리자 또는 `Stop-Process -Name PDFMathTranslate.App -Force`로 앱을 강제 종료합니다.
   - `Get-Process python,pythonw -ErrorAction SilentlyContinue`로 잔존 Python 프로세스가 **0개**인지 확인합니다(Job Object `KILL_ON_JOB_CLOSE`).
   - 2단계 명령으로 앱을 다시 실행한 뒤 `작업 대기열` 및 `번역 기록` 화면에서 이전 실행 중이던 작업이 **`Interrupted`(중단됨)** 상태로 표시되고, **`다시 번역(처음부터)`** 버튼으로 재시도할 수 있는지 확인합니다.
5. **기준선 무결성 확인**:
   - `(Get-FileHash "$env:USERPROFILE\.config\pdf2zh\config.v3.toml" -Algorithm SHA256).Hash.ToLower()` 값이 `abd93a9f8a671c749c760795dadda0526775fded4312f1e39813761d3f4dacdc`인지 확인합니다.
