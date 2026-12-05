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
| 7 | `69483d1` | `[v2 Phase 4] docs: record Phase 4 verification results and manual demo guide` |
| 8 | `bd702c0` | `[v2 Phase 4] fix GUI feedback, duplicate enqueue, wizard default, recovery log, and activity states` |
| 9 | `2654104` | `[v2 Phase 4] restore persisted options, provider config, and secret refs on recovered job retry` |
| 10 | *(본 커밋)* | `[v2 Phase 4] preserve job.log on retry, clean out/ only, add queue pause/resume logs and UT-Q-04/05` |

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
- 총 **115건 / 115건 PASS** (실패 0, 건너뜀 0)

| 프로젝트 | 타깃 | 통과/전체 | Phase 4 핵심 검증 ID |
|---|---|---:|---|
| `PDFMathTranslate.Lifecycle.Tests` | `net10.0-windows` | 17 / 17 | `UT-ACT-01` (전용 스레드 획득/해제, 고아 파일, `AbandonedMutexException`, fail-closed), `UT-VER-01`, `JsonCompat` |
| `PDFMathTranslate.Lifecycle.Tests` | `net48` | 17 / 17 | `UT-ACT-01` (`net48` 동일 검증), `UT-VER-01`, `JsonCompat` 교차 호환 |
| `PDFMathTranslate.Core.Tests` | `net10.0` | 56 / 56 | `UT-SM-01`, `UT-SM-02` (취소 경합), `UT-PR-01` (`FakeClock` sleep 0), `UT-Q-01~03`, **`UT-Q-04`** (3개 순차 자동 진행 + `Queue paused (reason=user|recovery)` / `Queue resumed` 로그), **`UT-Q-05`** (재시도 시 `out\`만 정리하고 `job.log`의 1회차·`Recovered` 기록 보존 + 2회차 append), `JobCoordinator` 상태 전이별 activity 갱신, `UT-ERR-01`, `UT-SEC-01`, `UT-OPT-01/02` |
| `PDFMathTranslate.Infrastructure.Tests` | `net10.0-windows` | 15 / 15 | **`IT-ST-01`** (실제 자식 프로세스 WAL 쓰기 도중 `Kill(entireProcessTree: true)` → `PRAGMA integrity_check = ok` 및 마지막 커밋 상태 보존), **`IT-ST-02`** (재시작 복구 후 `[다시 번역]` 시 원래 `Options`·`Provider`·`SecretRefs`/`Secrets` 복원 및 `options_json` 평문 비밀 미저장, 프로필 삭제 시 재시도 차단 및 `"번역 서비스 설정을 찾을 수 없음"` 오류 검증), **`IT-BR-05`** (재시작 시 `Interrupted`/`Finalizing` 복구 + 앱 로그 및 `job.log`의 `"Recovered: <id> <이전 상태> → <복구 상태>"` 기록 검증), `IT-BR-01`, `UT-SET-01/02`, `IT-SEC-01` |
| `PDFMathTranslate.App.Tests` | `net10.0-windows` | 10 / 10 | **`UT-VM-02`** (1,000건 폭주 이벤트, `FakeClock` + `ManualRefreshTimer`, sleep 0, 초당 갱신 ≤ 4회), **`UT-VM-03`** (등록 후 목록 비움, `"N개 문서를 대기열에 추가함"` 알림, 중복 경고·건너뜀, 번역 화면 진행률 카드 재연결), **`UT-VM-04`** (등록 처리 중 `CanExecute=false`), `FirstRunWizard` 커스텀 `--userdata`/`PMT_USERDATA_ROOT` 시 `<userdata>\out` 제안(운영 기본값 유지), `UT-VM-01`, 다중 버전 엔진 선택 |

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

## 4. 사용자 GUI 수동 시연 결과 및 결함 수정 이력

### 4.1 1차 수동 시연 (사용자 실시, 2026-12-06 06:18~06:27, `--userdata .devenv\work\re04-userdata`)
- **통과**: 여러 문서 순차 번역(완료 6건), 대기열 화면 표시, 대기 작업 취소, 앱 강제 종료 시 남은 `python`/`pythonw` 0개, 재시작 후 `Interrupted` 전환과 화면의 `"중단됨"` 표시, `jobs.db` `integrity_check = ok`, `config.v3.toml` 불변.
- **미확인**: `[다시 번역(처음부터)]` 버튼 동작 (결함 수정 후 재시연 예정).
- **발견 결함 및 수정 완료 (커밋 8)**:
  1. **번역 화면 피드백 복구**: `[번역 시작]` 직후 WPF-UI `Snackbar` + 인라인 `InfoBar`로 `"N개 문서를 대기열에 추가함"` 알림 표시, `[작업 대기열로 이동]` 링크 추가, `TranslateViewModel`이 `TranslationQueueService.JobChanged`(250ms 타이머 코얼레싱)를 구독해 현재 실행 작업의 단계명·퍼센트를 진행률 카드에 실시간 표시.
  2. **중복 등록 방지**: 등록 중 `IsEnqueueing=true`로 `[번역 시작]` 비활성화(`CanExecute=false`), 이미 `Queued`/활성 상태인 동일 입력 경로는 경고하고 건너뜀, 등록 완료 시 문서 목록 자동 비움.
  3. **격리 `userdata` 출력 폴더 기본값**: `--userdata` 또는 `PMT_USERDATA_ROOT`가 지정된 경우 최초 실행 마법사(`FirstRunWizard`)가 `<userdata>\out`을 기본 출력 폴더로 제안하고, 마법사 완료 시 `TranslateViewModel.OutputFolder`에 즉시 동기화(운영 기본값 `Documents\PDFMathTranslate` 유지).
  4. **`JobRecovery` 복구 로그**: 복구 시 앱 로그(`app-*.log`)와 작업별 `userdata\jobs\<id>\job.log` 모두에 `"Recovered: <id> <이전 상태> → Interrupted"`(및 `Finalizing → Completed`) 기록.
  5. **`ActivityRegistry` 상태 전이 갱신**: `JobCoordinator`가 `Starting` → `Running` → `CancelRequested` → `Finalizing` → 유휴 전이마다 `NotifyActivity()`를 호출해 `activity.json`의 `state`를 최신 상태로 유지.

### 4.2 2차 수동 재시연 (사용자 실시, 2026-12-06 06:54~07:06, `--userdata .devenv\work\re04b-userdata`) — **PASS (Phase 4 기능 승인)**
- **통과**: 마법사 출력 폴더 기본값 `<userdata>\out`, 등록 알림·목록 비움·진행률 카드, 강제 종료 후 잔존 `python` 0개, 재시작 시 `Running → Interrupted` 및 앱 로그·`job.log`의 `Recovered` 기록, `[다시 번역(처음부터)]` → `attempt=2`로 원래 옵션(`en→ko`) 유지하며 `Completed`, 출력은 `Rename` 정책으로 `"(2)"` 생성, 로그 평문 키 0건, `jobs.db` `integrity_check = ok`, `config.v3.toml` 해시 불변.
- **마무리 보강 (커밋 10)**:
  1. 재시도(`attempt > 1`) 시 `out\`만 정리하고 `job.log`는 삭제 없이 이어 쓰기(append)해 1회차 및 `Recovered` 기록 보존 (`UT-Q-05`).
  2. `PauseQueue`/`ResumeQueue`/재시작 자동 일시정지 시 앱 로그에 `"Queue paused (reason=user|recovery)"` / `"Queue resumed"` 기록 (`UT-Q-04`).
  3. 스케줄러 경쟁 조건 점검: `TryDequeueNext()`와 `ExecuteJobAsync.finally`의 `_activeCount` 증감은 모두 `_stateGate` 락으로 보호되며, `finally`에서도 직접 `SignalScheduler()`를 호출하도록 보강해 3개 연속 작업 자동 진행 검증 완료(`UT-Q-04`).

### 4.3 미실행 항목 (정직 기록)

| 항목 | 상태 | 사유 / 예정 |
|---|---|---|
| 원격 GitHub Actions CI | 승인 후 push 직후 실행 예정 | `develop/v2.0.0` push 후 단계별 결과 확인 |
| `RealEngine` 자동 테스트 (`IT-BR-02~09`) 재실행 | Phase 2에서 6/6 PASS (Phase 4에서 브리지/실엔진 경로 무변경) | 필요 시 `dotnet test --filter "Category=RealEngine"`로 재검증 가능 |

## 5. Phase 4 수동 시연 절차 (격리 환경, 숨겨진 테스트 스위치 없음)

1. **최초 실행 마법사에서 출력 폴더를 `.devenv\work\re04-out`으로 변경하세요** (참고: `--userdata` 또는 `PMT_USERDATA_ROOT` 지정 시 마법사 기본값이 자동으로 `<userdata>\out`으로 제안되므로 실제 `Documents\PDFMathTranslate`에 쓰이지 않습니다).
2. 열려 있는 이전 `rt-test\app\1.3.0\PDFMathTranslate.App.exe` 창이 있다면 닫고, 최신 앱을 `.devenv\rt-test\app\1.3.0`에 발행합니다:
   ```powershell
   $dev = "C:\Users\july0\Desktop\PDFMathTranslate-Desktop\.devenv"
   $env:DOTNET_CLI_HOME = "$dev\clihome"
   $env:NUGET_PACKAGES  = "$dev\nuget"
   & "$dev\sdk\dotnet.exe" publish src\App\PDFMathTranslate.App.csproj -c Release -r win-x64 --self-contained false -o "$dev\rt-test\app\1.3.0"
   ```
3. 격리된 `userdata`와 `PMT_BRIDGE_HOME`으로 앱을 실행합니다:
   ```powershell
   $env:PMT_ENGINE_ROOT = "$dev\runtime\versions\v2.10.2\pdf2zh"
   $env:PMT_BRIDGE_HOME = "$dev\home"
   & "$dev\rt-test\app\1.3.0\PDFMathTranslate.App.exe" --userdata "$dev\work\re04-userdata"
   ```
4. **등록 피드백·중복 방지·진행률 카드 확인**:
   - `번역` 화면에서 PDF 2개를 추가하고 `번역 시작`을 클릭합니다.
   - `"2개 문서를 대기열에 추가함"` Snackbar/알림이 뜨고, 문서 목록이 즉시 비워지며, 번역 화면 진행률 카드에 현재 작업의 단계명과 퍼센트가 표시되는지 확인합니다.
   - 같은 PDF를 다시 추가하고 `번역 시작`을 눌렀을 때 중복 경고와 함께 건너뛰는지 확인합니다.
   - `작업 대기열로 이동` 버튼으로 대기열 화면 이동 후, 실행 중 `.devenv\work\re04-userdata\run\activity.json`의 상태가 `Starting` → `Running` 등으로 갱신되는지 확인합니다.
5. **강제 종료·복구 로그·`[다시 번역(처음부터)]` 확인**:
   - 번역 진행 중 앱을 강제 종료하고, `Get-Process python,pythonw -ErrorAction SilentlyContinue`로 잔존 프로세스 **0개**를 확인합니다.
   - 앱을 다시 실행한 뒤 `app-*.log`와 `userdata\jobs\<id>\job.log`에 `"Recovered: <id> Running → Interrupted"`가 기록되었는지 확인합니다.
   - `작업 대기열` 화면에서 `중단됨` 작업의 **`다시 번역(처음부터)`** 버튼을 눌러 번역이 정상 재실행·완료되는지 확인합니다.
6. **기준선 무결성 확인**:
   - `(Get-FileHash "$env:USERPROFILE\.config\pdf2zh\config.v3.toml" -Algorithm SHA256).Hash.ToLower()` 값이 `abd93a9f8a671c749c760795dadda0526775fded4312f1e39813761d3f4dacdc`인지 확인합니다.
