# 13. 최종 프로젝트 구조

## 1. 저장소 트리 (v2.0.0)

```text
PDFMathTranslate-Desktop/
├── PDFMathTranslate-Desktop.sln
├── Directory.Build.props          # 공통: Version(VERSION 파일에서), LangVersion, Nullable, x64, TreatWarningsAsErrors(신규 프로젝트)
├── Directory.Packages.props       # 중앙 패키지 버전 관리
├── global.json                    # SDK 10.0.4xx 고정(rollForward latestFeature)
├── VERSION                        # 2.0.0
├── engine-manifest.json           # manifestVersion 2
├── src/
│   ├── Lifecycle/                         # PDFMathTranslate.Lifecycle.csproj (net48;net10.0-windows)
│   │   ├── Json/JsonCompat.cs             # #if NETFRAMEWORK JavaScriptSerializer / System.Text.Json
│   │   ├── Engine/EngineManager.cs        # ← src/EngineManager.cs (Refactor)
│   │   ├── Update/AppUpdateManager.cs     # ← src/AppUpdateManager.cs (Refactor)
│   │   ├── Update/UpdateCoordinator.cs    # ← src/UpdateCoordinator.cs (Refactor)
│   │   ├── Update/PackageManifest.cs      # 신규: app-files.json
│   │   ├── Runtime/RuntimeManager.cs      # 신규: .NET 런타임 프로비저닝
│   │   ├── Maintenance/MaintenanceCore.cs # ← src/MaintenanceCore.cs (Refactor)
│   │   ├── Process/JobObjectProcess.cs    # ← Backend.ServerJob 추출 (Refactor)
│   │   ├── Process/LegacyWebUiHost.cs     # ← Backend.cs 나머지 (Refactor)
│   │   └── Activity/ActivityRegistry.cs   # 신규
│   ├── Lifecycle.WinForms/                # 프로젝트 아님: net48 EXE들이 소스 링크
│   │   ├── MaintenanceDialog.cs           # ← src/MaintenanceDialog.cs (Reuse)
│   │   └── ProgressForm.cs                # 신규: 마이그레이션/런타임 진행 창
│   ├── Launcher/                          # PDFMathTranslate.Launcher.csproj (net48 WinExe) → PDFMathTranslate-Desktop.exe
│   │   └── LauncherProgram.cs             # 신규
│   ├── Updater/                           # PDFMathTranslate.Updater.csproj (net48 WinExe) → PDFMathTranslate-Updater.exe
│   │   ├── UpdaterProgram.cs              # ← src/Updater.cs (Refactor)
│   │   └── MigrationTransaction.cs        # 신규
│   ├── Setup/                             # PDFMathTranslate.Setup.csproj (net48 WinExe) → Setup.exe (payload.zip 리소스)
│   │   └── SetupApp.cs                    # ← src/SetupApp.cs (Refactor)
│   ├── Core/                              # PDFMathTranslate.Core.csproj (net10.0)
│   │   ├── Domain/ (TranslationJob, JobState, JobStateMachine, TranslationOptions, TranslationProviderConfig,
│   │   │           TranslationProgress, TranslationResult, TranslationError, ErrorCode, BackendCapabilities,
│   │   │           EngineHealthStatus, AppSettings, ProviderProfile, GlossaryInfo)
│   │   ├── Abstractions/ (ITranslationBackend, ITranslationSession, IJobStore, ISettingsStore, ISecretStore,
│   │   │                  IFileSystem, IClock, IActivityGate, ILifecycleFacade, IPdfInspector)
│   │   ├── Services/ (TranslationQueueService, JobCoordinator, JobRecovery, DocumentService, SettingsService,
│   │   │              HistoryService, GlossaryService, ProviderCatalogService, RateLimitCalculator, DataMigrator)
│   │   └── Validation/ (TranslationOptionsValidator, PageRangeParser, GlossaryCsvValidator, EngineErrorClassifier)
│   ├── Infrastructure/                    # PDFMathTranslate.Infrastructure.csproj (net10.0-windows)
│   │   ├── Backend/ (PythonBridgeBackend, BridgeSession, BridgeProcessLauncher, JsonLinesChannel, BridgeMessages, BackendFactory)
│   │   ├── Persistence/ (SqliteJobStore, JsonSettingsStore, DpapiSecretStore, Migrations/)
│   │   ├── Files/ (FileSystemService, PdfInspector, OutputMover, SafeDelete)
│   │   ├── Lifecycle/ (LifecycleFacade → Lifecycle 프로젝트 래핑, ActivityGate)
│   │   └── Logging/ (FileLoggerProvider, LogRedactor)
│   ├── App/                               # PDFMathTranslate.App.csproj (net10.0-windows WinExe, UseWPF) → app\<ver>\PDFMathTranslate.App.exe
│   │   ├── App.xaml(.cs), Bootstrapper.cs (Host, DI, 단일 인스턴스, 핸드셰이크)
│   │   ├── Views/ (MainWindow, TranslatePage, QueuePage, HistoryPage, ViewerPage, GlossaryPage,
│   │   │           Settings/*, EnginePage, AppUpdatePage, MaintenancePage, LegacyWebUiWindow, FirstRunWizard)
│   │   ├── ViewModels/ (각 Page별 + ShellViewModel, JobItemViewModel, ProviderFormViewModel)
│   │   ├── Controls/ (PdfViewerHost, DropZone, ProgressCard, DynamicFieldForm)
│   │   ├── Services/ (NavigationService, DialogService, NotificationService, SingleInstanceService,
│   │   │              UpdateHandshakeWriter, WebViewSecurityPolicy, StageNameLocalizer)
│   │   └── Resources/ (Strings.ko.resx, Strings.en.resx, Styles, Icons)
├── backend/
│   └── pmt_bridge/
│       ├── pmt_bridge.py         # 진입점, 프로토콜 루프
│       ├── protocol.py           # 메시지 인코딩, fd 처리
│       ├── redact.py
│       ├── error_patterns.json   # 앱과 공유(빌드 시 App 리소스로도 복사)
│       └── adapters/
│           ├── __init__.py       # 어댑터 선택
│           └── pdf2zh_next_2_10.py
├── web/
│   └── pdfviewer/                # viewer.html, viewer.js, viewer.css, VERSION (pdfjs-dist는 빌드 시 복원)
├── tests/
│   ├── Core.Tests/               # xUnit net10.0 (상태머신, 검증, 큐, 계산, 마이그레이션)
│   ├── Infrastructure.Tests/     # xUnit (브리지 세션 w/ fake python 스크립트, SQLite, DPAPI, 마스킹)
│   ├── App.Tests/                # xUnit (ViewModel, FakeTranslationBackend)
│   ├── Lifecycle.Tests/          # xUnit net48+net10 (EngineManager, PackageManifest, RuntimeManager, ActivityRegistry)
│   ├── Bridge.Tests/             # Python unittest (엔진 python으로 실행), fake engine 모듈 포함
│   ├── UI.Tests/                 # FlaUI (수동/야간)
│   ├── Integration/              # RealEngine 태그 테스트 + Run-RealEngineTests.ps1
│   ├── Migration/                # MIG-* 시나리오 스크립트(Test-MigrationFromV130.ps1 등)
│   └── legacy/                   # v1.3.0 기존 하네스(*.cs, Run-*.ps1, Test-*.ps1, Test-TranslationSmoke.py) 이동·경로 수정
├── installer/ (Install.ps1, Install.cmd)
├── scripts/
│   ├── Build.ps1                 # dotnet restore/build/publish 오케스트레이션 + net48 EXE
│   ├── Package.ps1               # 트리 구성, app-files.json, ZIP 규칙 검사, Setup.exe, sha256
│   ├── Restore-PdfJs.ps1         # pdfjs-dist 정식 릴리스 해시 검증 복원
│   └── Test-PackageRules.ps1     # v1.3.0 UnsafeZipRegex/100MB/필수파일/버전 검사
├── docs/ (기존 + design/v2.0.0/)
├── .github/workflows/release.yml
└── LICENSE, THIRD_PARTY_NOTICES.md, README.md, README_ko.md, CHANGELOG.md
```

## 2. 프로젝트 참조 규칙
| 프로젝트 | 참조 가능 | 금지 |
|---|---|---|
| Core | BCL만 | WPF, WinForms, Infrastructure, Lifecycle, 파일 I/O 직접 사용(추상화 경유) |
| Infrastructure | Core, Lifecycle(net10), Microsoft.Data.Sqlite, System.Security.Cryptography.ProtectedData | WPF |
| App | Core, Infrastructure(컴포지션 루트·Controls의 WebView2 호스팅), Lifecycle(타입 표시용 최소), WPF UI, CommunityToolkit.Mvvm, WebView2 | ViewModel에서 Infrastructure 구체 타입 사용 |
| Lifecycle | BCL(net48: System.Web.Extensions, System.IO.Compression) | NuGet 패키지(net48 단일 파일 요구) |
| Launcher/Updater/Setup | Lifecycle 소스 링크, Lifecycle.WinForms 소스 링크 | DLL 참조(프레임워크 제외) |

## 3. 기존 파일 이동 매핑
| v1.3.0 | v2.0.0 | 분류 |
|---|---|---|
| `src/Backend.cs` | `src/Lifecycle/Process/JobObjectProcess.cs` + `LegacyWebUiHost.cs` | Refactor |
| `src/Desktop.cs` | `src/App/*`(WPF) + `src/Launcher/LauncherProgram.cs`(단일 인스턴스 전달·검증 인자) | Replace |
| `src/EngineManager.cs` | `src/Lifecycle/Engine/EngineManager.cs` | Refactor |
| `src/EngineDialog.cs` | `src/App/Views/EnginePage.xaml` | Replace |
| `src/AppUpdateManager.cs` | `src/Lifecycle/Update/AppUpdateManager.cs` | Refactor |
| `src/AppUpdateDialog.cs` | `src/App/Views/AppUpdatePage.xaml` | Replace |
| `src/UpdateCoordinator.cs` | `src/Lifecycle/Update/UpdateCoordinator.cs` | Refactor |
| `src/Updater.cs` | `src/Updater/UpdaterProgram.cs` | Refactor |
| `src/SetupApp.cs` | `src/Setup/SetupApp.cs` | Refactor |
| `src/MaintenanceCore.cs` | `src/Lifecycle/Maintenance/MaintenanceCore.cs` | Refactor |
| `src/MaintenanceDialog.cs` | `src/Lifecycle.WinForms/MaintenanceDialog.cs` | Reuse |
| `vendor/webview2-*` | NuGet `Microsoft.Web.WebView2`(버전 고정 1.0.3537.50 이상) + 패키징 시 루트 호환 DLL 복사 | Refactor |
| `tests/*` | `tests/legacy/*` | Reuse |

> 이동은 `git mv`로 수행하여 이력을 보존한다(Phase 1 첫 커밋).

## 4. 빌드 산출물 → 패키지 위치
| 프로젝트 | 출력 | 패키지 위치 |
|---|---|---|
| Launcher | `PDFMathTranslate-Desktop.exe` | 루트 |
| Updater | `PDFMathTranslate-Updater.exe` | 루트 |
| Setup | `PDFMathTranslate-Desktop-Setup-v<ver>-win64.exe` | Release 자산 |
| App (`dotnet publish -c Release -r win-x64 --self-contained false`) | `PDFMathTranslate.App.exe` + DLL | `app/<ver>/` |
| backend/pmt_bridge | .py | `app/<ver>/backend/pmt_bridge/` |
| web/pdfviewer + pdfjs-dist | 정적 파일 | `app/<ver>/web/pdfviewer/` |
