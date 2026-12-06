# 04. ARCHITECTURE — PDFMathTranslate Desktop v2.0.0

> 필수 산출물. 최종 아키텍처·기술 스택·모듈·의존성·데이터/제어 흐름·설계 원칙.

## 1. 설계 원칙 (구현 시 판단 기준)

1. **엔진 불변**: PDFMathTranslate-next/BabelDOC 소스와 엔진 폴더를 수정하지 않는다. 연동은 엔진의 공개 Python API를 호출하는 자체 브리지로만 한다.
2. **버전 차이는 어댑터에서 흡수**: 엔진 버전별 차이는 `pmt_bridge`의 버전 어댑터 + C# `BackendCapabilities`로 한정한다. ViewModel은 엔진 버전을 모른다.
3. **수명주기 체계 보존**: Updater/Setup/Maintenance(.NET Framework 4.8)는 앱이 손상되어도 독립 동작해야 하므로 WPF 앱에 흡수하지 않는다.
4. **포트를 열지 않는다**: 기본 번역 경로는 stdio. 네트워크 리스닝은 레거시 WebUI 모드에서만.
5. **UI 스레드 무차단**: 모든 I/O·프로세스·DB 작업은 비동기. 진행 이벤트는 스로틀링 후 Dispatcher로 전달.
6. **확인된 기능만 노출**: `BackendCapabilities`에 없는 기능은 UI에서 숨기거나 비활성 + 사유 표시.
7. **사용자 데이터 보호**: 결과물·설정·키·기록은 엔진/앱 폴더 밖 또는 `userdata\`에 두고, 어떤 정리/제거/업데이트도 명시적 선택 없이 삭제하지 않는다.
8. **fail-closed**: 업데이트·제거·엔진 변경 전 "작업 중 여부"를 확인할 수 없으면 차단한다.
9. **단순성**: 프로젝트 7개 이하, 인터페이스는 테스트 대역이 필요한 경계에만.

## 2. 최종 기술 스택
WPF / .NET 10 LTS (framework-dependent, 앱 전용 런타임) / CommunityToolkit.Mvvm / WPF UI / Microsoft.Extensions.Hosting / SQLite / DPAPI / WebView2 + PDF.js / Python 브리지(stdio JSON Lines) / 수명주기 도구 .NET Framework 4.8. 근거는 02, 03 문서.

## 3. 시스템 컨텍스트

```mermaid
graph TB
  User((사용자))
  subgraph Install["%LOCALAPPDATA%\\PDFMathTranslate-Desktop"]
    Launcher["PDFMathTranslate-Desktop.exe<br/>(net48 런처 스텁)"]
    App["app\\2.0.0\\PDFMathTranslate.App.exe<br/>(WPF, net10)"]
    Updater["PDFMathTranslate-Updater.exe<br/>(net48: 업데이트/복구/유지보수/제거)"]
    Dotnet["dotnet\\10.0.x\\ (앱 전용 런타임)"]
    Engine["runtime\\versions\\vX\\pdf2zh\\<br/>(임베디드 Python + pdf2zh_next + BabelDOC)"]
    UserData["userdata\\ (settings.json, secrets.dat, jobs.db, glossaries, logs)"]
  end
  Setup["Setup.exe (net48)"]
  GH["GitHub Releases<br/>(앱·엔진)"]
  MS["builds.dotnet.microsoft.com<br/>(.NET 런타임)"]
  Providers["외부 번역 서비스<br/>(SiliconFlowFree, OpenAI, DeepL …)"]
  Config["%USERPROFILE%\\.config\\pdf2zh\\config.v3.toml<br/>(원본 설정: 읽기 전용 가져오기)"]

  User --> Launcher --> App
  App -->|stdio JSON Lines, Job Object| Bridge["pmt_bridge.py<br/>(engine python.exe)"]
  Bridge --> Engine
  Engine -->|HTTPS| Providers
  App --> UserData
  App -->|레거시 모드에서만| Gradio["pdf2zh.exe --gui (127.0.0.1/0.0.0.0:7860)"]
  App -->|업데이트 확인| GH
  App -->|업데이트 적용 위임| Updater
  Updater --> GH
  Updater --> MS
  Setup --> Updater
  App -.->|가져오기(선택)| Config
  Launcher --> Dotnet
```

## 4. 계층 구조

```text
Presentation (PDFMathTranslate.App, WPF)
  Views / ViewModels / Dialogs / Controls / Converters / Resources(ko, en)
        │ (인터페이스만 참조)
Application (PDFMathTranslate.Core/Application)
  TranslationQueueService, JobCoordinator, DocumentService, SettingsService,
  HistoryService, GlossaryService, ProviderCatalogService, LifecycleFacade, ActivityGate
        │
Domain (PDFMathTranslate.Core/Domain)
  TranslationJob(+상태머신), TranslationOptions, ProviderProfile, TranslationResult,
  TranslationProgress, TranslationError(ErrorCode), BackendCapabilities, AppSettings
        ▲ (구현)
Infrastructure (PDFMathTranslate.Infrastructure)
  PythonBridgeBackend(ITranslationBackend), BridgeProcess, JsonLinesChannel,
  SqliteJobStore, JsonSettingsStore, DpapiSecretStore, FileSystemService,
  PdfInspector, LegacyWebUiHost, AppLogger
Lifecycle (PDFMathTranslate.Lifecycle, net48;net10.0-windows 공유 소스)
  EngineManager, AppUpdateManager, UpdateCoordinator, MaintenanceCore,
  RuntimeManager(.NET), PackageManifest, JobObjectProcess, ActivityRegistry(파일+mutex)
External
  pdf2zh_next / BabelDOC (엔진), GitHub Releases, .NET 배포 서버, 번역 서비스
```

의존성 방향: `App → Core ← Infrastructure`, `App → Infrastructure`(컴포지션 루트에서만), `Infrastructure → Lifecycle`, `App → Lifecycle`(LifecycleFacade 구현 위치는 Infrastructure). Core는 어떤 프로젝트도 참조하지 않는다(BCL만).

### 4.1 프로젝트 의존성 다이어그램

```mermaid
graph LR
  App["PDFMathTranslate.App<br/>net10.0-windows WPF"] --> Core["PDFMathTranslate.Core<br/>net10.0"]
  App --> Infra["PDFMathTranslate.Infrastructure<br/>net10.0-windows"]
  Infra --> Core
  Infra --> Lifecycle["PDFMathTranslate.Lifecycle<br/>net48;net10.0-windows"]
  App --> Lifecycle
  Launcher["PDFMathTranslate.Launcher<br/>net48 → PDFMathTranslate-Desktop.exe"] -. "소스 링크" .-> Lifecycle
  Updater["PDFMathTranslate.Updater<br/>net48 → PDFMathTranslate-Updater.exe"] -. "소스 링크" .-> Lifecycle
  Updater -. "소스 링크" .-> LWF["Lifecycle.WinForms (공유 소스 폴더)<br/>MaintenanceDialog, ProgressForm"]
  Setup["PDFMathTranslate.Setup<br/>net48 → Setup.exe"] -. "소스 링크" .-> Lifecycle
  Setup -. "소스 링크" .-> LWF
  Bridge["backend/pmt_bridge (Python)"]
  Infra -. "프로세스 실행/프로토콜" .-> Bridge
```

> net48 EXE는 단일 파일로 복사·실행되어야 하므로(Updater 러너 복사 방식) Lifecycle을 **DLL 참조가 아닌 소스 링크(`<Compile Include="..\Lifecycle\**\*.cs" Link=…/>`)** 로 포함한다. JSON은 `#if NETFRAMEWORK` 분기(`JavaScriptSerializer` / `System.Text.Json`)를 가진 `JsonCompat` 한 곳에서만 처리한다.

## 5. 모듈 책임

| 모듈 | 책임 | 주요 타입 |
|---|---|---|
| Shell | 창, 내비게이션, 상태 표시줄, 트레이, 단일 인스턴스, 핸드셰이크 | `MainWindow`, `ShellViewModel`, `SingleInstanceService`, `UpdateHandshakeWriter` |
| Translate | 문서 추가·옵션·시작 | `TranslatePage/ViewModel`, `DocumentService`, `PdfInspector` |
| Queue | 대기열 표시·취소·재시도·우선순위 | `QueuePage/ViewModel`, `TranslationQueueService`, `JobCoordinator` |
| History | 완료 기록 검색·재번역 | `HistoryPage/ViewModel`, `HistoryService` |
| Viewer | PDF.js 단일/비교 보기 | `ViewerPage/ViewModel`, `PdfViewerHost`(WebView2) |
| Glossary | CSV 관리 | `GlossaryPage/ViewModel`, `GlossaryService` |
| Settings | 일반/서비스/키/고급 | `Settings*Page/ViewModel`, `SettingsService`, `ProviderCatalogService`, `ISecretStore` |
| Engine/Update/Maintenance | 기존 기능 WPF화 + Updater 위임 | `EnginePage`, `AppUpdatePage`, `LifecycleFacade` |
| Legacy WebUI | 원본 WebUI 창 | `LegacyWebUiWindow`, `LegacyWebUiHost` |
| Backend | 브리지 프로세스·프로토콜·어댑터 | `ITranslationBackend`, `PythonBridgeBackend`, `BridgeProcess`, `JsonLinesChannel` |
| Persistence | 설정/기록/비밀 | `ISettingsStore`, `IJobStore`, `ISecretStore` |
| Activity | 실행 중 작업의 프로세스 간 공지 | `ActivityRegistry`(named mutex + `userdata\run\activity.json`) |

## 6. 핵심 인터페이스 (상세는 08 문서)

```csharp
public interface ITranslationBackend {               // 엔진 1개 버전 = 인스턴스 1개
    Task<BackendCapabilities> GetCapabilitiesAsync(CancellationToken ct);
    Task<EngineHealthStatus> CheckHealthAsync(CancellationToken ct);
    ITranslationSession StartTranslation(TranslationRequest request); // 즉시 반환
}
public interface ITranslationSession : IAsyncDisposable {
    string JobId { get; }
    IAsyncEnumerable<BackendEvent> Events { get; } // Progress | Log | Result | Error | Exited
    Task RequestCancelAsync(TimeSpan grace);         // 협조적 취소 → 유예 후 Job 종료
}
public interface IJobStore { … }      public interface ISettingsStore { … }
public interface ISecretStore { … }   public interface IClock { … }
public interface IFileSystem { … }    public interface IActivityGate { … }
```

## 7. 데이터 흐름 — 번역 1건

```mermaid
sequenceDiagram
  participant V as TranslatePage/VM
  participant Q as TranslationQueueService
  participant C as JobCoordinator
  participant S as IJobStore(SQLite)
  participant B as PythonBridgeBackend
  participant P as pmt_bridge.py
  participant E as pdf2zh_next
  V->>Q: Enqueue(TranslationRequest[])
  Q->>S: Insert job(Queued)
  Q-->>V: JobAdded
  C->>Q: TryDequeue (동시 실행 수 제한)
  C->>S: Update(Preparing)
  C->>B: StartTranslation(req) (비밀은 메모리로만)
  B->>P: spawn python.exe -I bridge (Job Object, no window)
  P-->>B: hello{protocol, engineVersion, capabilities}
  B->>P: start{options, provider, secrets, input, outputDir}
  P->>E: do_translate_async_stream(settings, file)
  loop 이벤트
    E-->>P: progress_* / stage_summary
    P-->>B: progress{stage, stageCurrent, stageTotal, overall, part}
    B-->>C: BackendEvent.Progress
    C->>S: 상태/진행 저장(최대 2초 간격)
    C-->>V: 진행 알림(UI 스로틀 250ms)
  end
  E-->>P: finish{translate_result, token_usage}
  P-->>B: result{mono, dual, glossary, seconds, tokens}
  C->>C: 결과 파일 검증 → 출력 폴더로 이동(충돌 시 이름 변경)
  C->>S: Completed + 결과 경로
  C-->>V: JobCompleted (알림)
```

취소: `V → Q.Cancel(id) → C → session.RequestCancelAsync(10s)` → 브리지 `cancel` → 엔진 태스크 취소 → `cancelled` 이벤트 또는 유예 만료 시 `TerminateJobObject` → 상태 `Cancelled`, 작업 임시 폴더 정리(입력 원본은 절대 건드리지 않음).

## 8. 프로세스 및 IPC 구조

```text
PDFMathTranslate-Desktop.exe (스텁, net48)  ── 실행 후 종료(검증 모드에선 대기)
   └─ app\2.0.0\PDFMathTranslate.App.exe (WPF, 단일 인스턴스)
        ├─ [작업마다] Job Object #N ─ engine\runtime\python.exe -I -X utf8 pmt_bridge.py
        │                               └─ pythonw.exe (multiprocessing 번역 하위 프로세스)
        ├─ [레거시 모드] Job Object L ─ pdf2zh.exe --gui --server-port <port>
        └─ msedgewebview2.exe (PDF.js 뷰어, 레거시 WebUI)
PDFMathTranslate-Updater.exe (필요 시, 앱 종료 후 실행)
```

- 브리지 Job Object는 `JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE`를 설정한다 → 앱이 비정상 종료되어도 번역 하위 프로세스가 고아로 남지 않는다(레거시 서버 Job은 기존처럼 명시적 종료).
- 프로토콜: UTF-8 JSON Lines, 한 줄 = 한 메시지, 최대 1MB/줄. 브리지는 시작 즉시 원래 stdout fd를 `dup`하여 프로토콜 전용으로 쓰고 fd 1을 stderr로 재지정한다(라이브러리의 print가 프로토콜을 오염시키지 않도록). stderr는 작업 로그 파일로 저장.

## 9. 비동기·스레딩 모델
- UI 스레드: 바인딩·명령만. ViewModel 명령은 `AsyncRelayCommand`(취소 지원).
- `JobCoordinator`: 단일 백그라운드 루프(`Task.Run`) + `Channel<JobCommand>`로 상태 변경 직렬화(락 대신 액터 모델). 동시 실행 슬롯은 `SemaphoreSlim(MaxConcurrentJobs)`(기본 1, 최대 2).
- 브리지 읽기: 세션마다 전용 읽기 태스크(`StreamReader.ReadLineAsync`) → `Channel<BackendEvent>`(bounded 1024, 진행 이벤트는 DropOldest).
- UI 반영: `IProgress<T>` 대신 `DispatcherTimer`(250ms)로 최신 스냅샷 폴링 → 대량 이벤트에도 UI 부하 일정.
- 모든 장기 작업은 `CancellationToken` 전달. 앱 종료 시 `IHostApplicationLifetime.ApplicationStopping`에서 실행 중 작업 확인 대화상자.

## 10. 이벤트 전달 구조
- 도메인 이벤트: `JobStateChanged`, `JobProgressed`, `JobCompleted`, `JobFailed`, `EngineChanged`, `SettingsChanged` — `IMessenger`(CommunityToolkit `WeakReferenceMessenger`)로 ViewModel에 전달.
- 프로세스 간: `ActivityRegistry`(번역 중 여부), `UpdateLock`(기존), `--verify-update` 핸드셰이크 파일(기존).

## 11. 상태 관리
- 단일 진실 공급원: `JobCoordinator`의 메모리 상태 + `jobs.db`(영속). ViewModel은 읽기 전용 스냅샷(`JobSnapshot` record)을 바인딩.
- 설정: `SettingsService`가 불변 `AppSettings` record를 보관, 변경 시 교체 + 저장 + `SettingsChanged`.
- 엔진 상태: `LifecycleFacade.CurrentEngine`(EngineManager 결과) + `BackendCapabilities` 캐시(엔진 태그별, `userdata\cache\capabilities-<tag>.json`).

## 12. 예외 처리
- 경계에서 `TranslationError(ErrorCode, userMessageKey, developerDetail, retryable)`로 변환(12 문서 오류 코드표).
- ViewModel은 예외를 잡아 `InfoBar`/`Snackbar`로 표시, 절대 앱을 종료시키지 않음.
- 전역: `DispatcherUnhandledException`, `TaskScheduler.UnobservedTaskException`, `AppDomain.UnhandledException` → 로그 + 크래시 마커(`userdata\run\crash.marker`) → 다음 실행 시 복구 안내.
- 콘솔/터미널 창은 어떤 경로에서도 띄우지 않는다(모든 자식 프로세스 `CREATE_NO_WINDOW`).

## 13. 로깅
- 앱 로그: `userdata\logs\app-YYYYMMDD.log`(일 단위 롤링, 14일/50MB 상한), 작업 로그: `userdata\logs\jobs\<jobId>.log`(브리지 stderr + 이벤트 요약).
- 수명주기 로그는 기존 위치 유지(`<root>\logs\app-updates.log` 등) → Maintenance와 호환.
- `LogRedactor`: API 키 값(등록된 비밀 전체 + `sk-…`, `Bearer …` 패턴), 사용자 프로필 경로(`<USER>`), 쿼리스트링 토큰 마스킹. 브리지도 동일 규칙(키 값 목록을 시작 시 전달받아 마스킹).

## 14. 설정 관리 (상세 09)
- 앱 설정 `userdata\settings.json`(스키마 버전), 비밀 `userdata\secrets.dat`(DPAPI CurrentUser), 작업·기록 `userdata\jobs.db`.
- 원본 `config.v3.toml`은 **읽기 전용 가져오기**만. v2는 쓰지 않는다(레거시 WebUI 사용 시 원본이 스스로 쓰는 것은 막지 않음).

## 15. 테스트 가능성
- Core는 순수 C#(파일/시간/프로세스 추상화) → 단위 테스트.
- `ITranslationBackend` 대역 `FakeTranslationBackend`(스크립트된 이벤트 재생) → 큐·상태머신·ViewModel 테스트.
- 브리지: Python `unittest`(엔진 python으로 실행) + `--selftest` 모드(엔진 import·설정 생성만 수행, 번역 없음).
- 실엔진 통합 테스트는 태그 `[Trait("Category","RealEngine")]`로 분리(CI 기본 제외, 수동/야간).

## 16. 설치 레이아웃 (v2.0.0)

```text
%LOCALAPPDATA%\PDFMathTranslate-Desktop\
├── PDFMathTranslate-Desktop.exe        # v2 런처 스텁(net48, FileVersion 2.0.0.0)
├── PDFMathTranslate-Updater.exe        # v2 Updater(net48)
├── engine-manifest.json                # manifestVersion 2 (desktopAppVersion, stableEngine, dotnetRuntime, appPackage)
├── app-files.json                      # 패키지 파일 매니페스트(경로·크기·SHA-256) — 신규
├── Microsoft.Web.WebView2.Core.dll, .WinForms.dll, WebView2Loader.dll, WebView2-LICENSE.txt  # v1.3.0 검증 호환 + 롤백용
├── LICENSE, THIRD_PARTY_NOTICES.md, README*.md
├── desktop-install.json                # format 3 (format 2 필드 유지 + activeAppDir, dotnetRuntime)
├── app\2.0.0\                          # WPF 앱 트리(PDFMathTranslate.App.exe, DLL, web\pdfjs, backend\pmt_bridge\)
├── dotnet\10.0.15\                     # 앱 전용 런타임
├── runtime\ …                          # 기존 엔진(변경 없음)
├── userdata\                           # v2 사용자 데이터(제거 시 기본 보존)
├── WebView2\, logs\, backups\, updates\  # 기존 유지
```
