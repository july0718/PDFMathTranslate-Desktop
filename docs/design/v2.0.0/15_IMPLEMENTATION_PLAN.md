# 15. IMPLEMENTATION_PLAN — 단계별 구현 계획

> 필수 산출물. 한 번에 전체를 재작성하지 않는다. 각 Phase는 `develop/v2.0.0`에서 **독립 커밋(또는 커밋 묶음)** 으로 끝나며, 커밋 메시지 접두 `[v2 Phase N]`. Phase 종료 시 `v2.0.0-phaseN` 같은 태그는 만들지 않는다(사용자 승인 없이 태그 생성 금지). 강제 push·이력 재작성 금지. `main` 병합은 Phase 9 이후 사용자 승인 시에만.

## 의존 관계 및 병렬화

```mermaid
graph LR
  P0[Phase 0 기술 검증] --> P1[Phase 1 프로젝트 기반]
  P1 --> P2[Phase 2 백엔드 연동]
  P1 --> P7a[Phase 7a 수명주기 공유화·Launcher·Updater v2]
  P2 --> P3[Phase 3 핵심 번역 UI]
  P3 --> P4[Phase 4 작업 관리]
  P1 --> P5[Phase 5 PDF 뷰어]
  P4 --> P6[Phase 6 고급 설정·용어집]
  P5 --> P8
  P6 --> P8[Phase 8 통합·안정화]
  P7a --> P7b[Phase 7b 앱 내 엔진/업데이트/유지보수 통합·마이그레이션]
  P4 --> P7b
  P7b --> P8
  P8 --> P9[Phase 9 배포 준비]
```
- **순차 필수**: P0 → P1 → P2 → P3 → P4, P7b는 P4와 P7a 이후, P8 → P9.
- **병렬 가능**(P1 이후): P5(뷰어, Controls/web 폴더만), P7a(Lifecycle/Launcher/Updater/Setup — net48 영역), P2(Infrastructure/Backend + backend/). 서로 파일이 겹치지 않음.

---

## Phase 0. 기술 검증 (스파이크, 제품 코드 아님)
- **목표**: 설계의 전제를 실증. 결과를 `docs/design/v2.0.0/phase0/RESULTS.md`에 기록.
- **선행**: 없음.
- **구현 대상**: `spikes/`(Phase 1에서 삭제 또는 `tests/Integration`으로 승격) — `spikes/bridge/pmt_bridge_poc.py`, `spikes/runtime/`, `spikes/migration/`.
- **수정 대상 기존 파일**: 없음.
- **상세 작업**
  1. 브리지 PoC: 엔진 python.exe로 `do_translate_async_stream` 실행, 진행 이벤트 수신, 취소, 결과 경로, 무콘솔(CREATE_NO_WINDOW + pythonw multiprocessing), stdout fd 분리, `config.v3.toml` 불변 확인. 내부 API(`_build_model_from_args`) 사용 가능 여부와 대체 경로 확인.
  2. .NET 런타임: windowsdesktop zip 구성 확인(RT-01), `AppHostDotNetSearch=AppRelative` 동작, 실패 시 `DOTNET_ROOT_X64` 대안, apphost FileVersion 리소스.
  3. 마이그레이션: 최소 WPF 앱 + 스텁 + net48 Updater 프로토타입으로 MIG-01/02/03 수행(테스트 저장소 Release 사용, 공개 저장소 미사용).
  4. PDF.js 1,000페이지 PT-01~03 예비 측정.
- **인터페이스 의존**: 없음.
- **난이도**: 상.
- **완료 기준**: 아래 필수 테스트 통과 또는 실패 시 대안 결정(ADR 갱신).
- **필수 테스트**: IT-BR-02~05, IT-BR-07, IT-BR-08, MIG-01, MIG-02, MIG-03, RT-01, PT-01(예비).
- **다음 단계 진입 조건**: 사용자에게 Phase 0 결과 보고 및 승인. 브리지 또는 마이그레이션 경로가 실패하면 **Phase 1 진입 금지**하고 ADR-003/005 대안 확정.

## Phase 1. 신규 프로젝트 기반
- **목표**: 솔루션·프로젝트 골격, 기존 코드 이동, 빌드 체계 전환, 기존 테스트 녹색 유지.
- **선행**: Phase 0 승인.
- **구현 대상**: `PDFMathTranslate-Desktop.sln`, `Directory.Build.props`, `Directory.Packages.props`, `global.json`, `src/{Core,Infrastructure,App,Lifecycle,Launcher,Updater,Setup}/*.csproj`, `src/Lifecycle/Json/JsonCompat.cs`, `src/App/App.xaml`, `Bootstrapper.cs`, `MainWindow.xaml`(빈 셸·NavigationView), `tests/*/*.csproj`.
- **수정 대상 기존 파일**: `src/*.cs` → `git mv`로 13 문서 매핑 위치 이동(첫 커밋은 **이동만**, 내용 변경 없음), `scripts/Build.ps1`(dotnet 기반으로 교체하되 net48 EXE 3종 출력 파일명 유지), `tests/*` → `tests/legacy/`, `.github/workflows/release.yml`(setup-dotnet 추가, 기존 단계 유지).
- **상세 작업**: (1) 이동 커밋 (2) net48 프로젝트가 기존과 동일 바이너리 기능으로 빌드되는지 확인(Launcher는 아직 기존 Desktop.cs 빌드 유지 가능 — v1 동작 보존용 임시 타깃) (3) JsonCompat 도입으로 Lifecycle 다중 타깃 컴파일 (4) WPF 빈 앱 + DI + 로깅 + 단일 인스턴스(설치 경로 해시 기반 이름) (5) VERSION→Directory.Build.props 버전 주입.
- **인터페이스 의존**: Core Abstractions 시그니처(08 문서) 초안 커밋.
- **난이도**: 중.
- **완료 기준**: `dotnet build` 성공, LEG-01~06 통과, 빈 WPF 셸 실행(콘솔 없음).
- **필수 테스트**: LEG-01~06, UT-VER-01.
- **진입 조건(다음)**: CI 녹색.

## Phase 2. 백엔드 연동 계층
- **목표**: `ITranslationBackend` 구현과 브리지 완성.
- **선행**: Phase 1.
- **구현 대상**: `backend/pmt_bridge/**`, `src/Infrastructure/Backend/**`, `src/Lifecycle/Process/JobObjectProcess.cs`(KILL_ON_JOB_CLOSE 옵션), `src/Core/Domain/*`(계약 타입), `src/Core/Validation/EngineErrorClassifier.cs`, `tests/Bridge.Tests`, `tests/Infrastructure.Tests/Backend*`.
- **수정 대상 기존 파일**: `src/Lifecycle/Process/*`(Backend.cs에서 추출한 코드).
- **상세 작업**: 프로토콜 v1(08 B), 어댑터 `pdf2zh_next_2_10`, selftest/describe/import-config 모드, C# 세션(읽기 태스크, 채널, 타임아웃, 취소 유예, 종료 코드 해석), 마스킹, 오류 분류.
- **인터페이스 의존**: 08 문서 A/B 확정본.
- **난이도**: 상.
- **완료 기준**: Fake 엔진으로 IT-BR-01 A 통과, 실엔진 IT-BR-02~09 통과.
- **필수 테스트**: IT-BR-01~09, UT-ERR-01, UT-SEC-01.
- **진입 조건**: 실엔진 번역·취소 성공 로그 첨부.

## Phase 3. 핵심 번역 UI
- **목표**: 문서 추가 → 설정 → 번역 → 결과 저장까지(단일 작업, 단순 대기열).
- **선행**: Phase 2.
- **구현 대상**: `TranslatePage/ViewModel`, `DocumentService`, `PdfInspector`, `TranslationOptionsValidator`, `PageRangeParser`, `SettingsService`(기본값 일부), `JsonSettingsStore`, `DpapiSecretStore`, `OutputMover`, 셸 상태 표시줄, 최초 실행 마법사(엔진 확인·서비스·출력 폴더).
- **수정 대상 기존 파일**: 없음.
- **상세 작업**: Drag&Drop, 검증, SiliconFlowFree 기본 프로필, 결과 이동·충돌 정책, 오류 InfoBar, 한/영 리소스 골격.
- **난이도**: 중.
- **완료 기준**: 실제 앱에서 PDF 1개 번역 → 출력 폴더에 mono/dual.
- **필수 테스트**: UT-OPT-01/02, UT-SET-01/02, UT-VM-01, IT-SEC-01, RE-01(예비).
- **진입 조건**: 수동 시연 기록.

## Phase 4. 작업 관리
- **목표**: 대기열·상태머신·취소·재시도·기록·복구.
- **선행**: Phase 3.
- **구현 대상**: `JobStateMachine`, `JobCoordinator`, `TranslationQueueService`, `JobRecovery`, `SqliteJobStore`(+마이그레이션), `HistoryService`, `QueuePage`, `HistoryPage`, `ActivityRegistry`(앱 측 보유), 알림.
- **난이도**: 상.
- **완료 기준**: 다중 문서 순차 번역, 취소·재시도, 앱 kill 후 Interrupted 복구.
- **필수 테스트**: UT-SM-01/02, UT-Q-01~03, UT-PR-01, UT-VM-02, UT-ACT-01, IT-ST-01, IT-BR-05.
- **진입 조건**: 테스트 통과.

## Phase 5. PDF 뷰어 (P1 이후 병렬 가능)
- **목표**: 단일·비교 보기, 대용량 지연 로딩.
- **구현 대상**: `web/pdfviewer/*`, `scripts/Restore-PdfJs.ps1`, `Controls/PdfViewerHost`, `ViewerPage/ViewModel`, `WebViewSecurityPolicy`.
- **난이도**: 중.
- **완료 기준**: 1,000페이지 PDF 표시·검색·이동·비교·동기 스크롤.
- **필수 테스트**: UI-06, PT-01~03.
- **진입 조건**: 성능 측정 결과 기록(미달 시 대안 적용 여부 결정).

## Phase 6. 고급 설정·서비스·용어집
- **목표**: 원본 기능 매핑(06 문서)의 A 항목 전부.
- **구현 대상**: `Settings/*Page`, `ProviderCatalogService`(describe 기반 동적 폼), `RateLimitCalculator`, `GlossaryService/Page`, `GlossaryCsvValidator`, 고급 옵션 Expander, config.v3.toml 가져오기.
- **난이도**: 중.
- **완료 기준**: 06 문서 B/A 항목 체크리스트 100%.
- **필수 테스트**: UT-OPT-03, UT-GL-01, IT-BR-06, IT-BR-09, UI-03, UI-12.

## Phase 7a. 수명주기 공유화·Launcher·Updater v2 (P1 이후 병렬 가능)
- **목표**: net48 도구의 v2 레이아웃 지원과 v1.3.0→v2 마이그레이션 트랜잭션.
- **구현 대상**: `Launcher/LauncherProgram.cs`, `Updater/MigrationTransaction.cs`, `Lifecycle/Update/PackageManifest.cs`, `Lifecycle/Runtime/RuntimeManager.cs`, `Lifecycle.WinForms/ProgressForm.cs`, `ActivityRegistry`(검사 측).
- **수정 대상 기존 파일**: `UpdaterProgram.cs`(레거시 인자 호환 유지 + 신규 모드), `UpdateCoordinator.cs`(상태 스키마 확장, 허용 목록 병합), `AppUpdateManager.cs`(v2 패키지 검증), `MaintenanceCore.cs`(신규 폴더, D-02 결과물 보존, D-04 원자적 쓰기), `EngineManager.cs`(D-04), `SetupApp.cs`, `installer/Install.ps1`.
- **난이도**: 상.
- **완료 기준**: 격리 환경에서 MIG-01~07, IT-LC-01/02, IT-RT-01 통과.
- **필수 테스트**: 위 + LEG-03/04/05.

## Phase 7b. 앱 내 엔진·업데이트·유지보수 통합
- **선행**: Phase 4, 7a.
- **구현 대상**: `EnginePage`, `AppUpdatePage`, `MaintenancePage`, `LifecycleFacade`, `LegacyWebUiWindow`, 업데이트 전 대기열 일시중지·EnsureIdle 흐름, 핸드셰이크(`UpdateHandshakeWriter`).
- **완료 기준**: 앱에서 엔진 설치·롤백, 앱 업데이트·롤백, 유지보수 관리자 실행, 레거시 WebUI 동작.
- **필수 테스트**: UI-09, UI-10, LEG-07, MIG-04/05.

## Phase 8. 통합 테스트 및 안정화
- **목표**: 전 범위 회귀·실환경·성능·보안 검수.
- **작업**: 14 문서 전체 실행, 결함 수정, 접근성·다국어 누락 점검, 로그 마스킹 감사, THIRD_PARTY_NOTICES 갱신.
- **완료 기준**: 차단 결함 0, 미달 항목 문서화.
- **필수 테스트**: 전체, RE-01~08, PT-01~04.

## Phase 9. 배포 준비
- **작업**: `Package.ps1`(트리·app-files.json·규칙 검사·Setup 내장), `release.yml`(릴리스 본문 v2 템플릿, **v2.0.0-rc는 prerelease로 게시**하여 v1.3.0 사용자에게 노출 방지), README/INSTALL/APP_UPDATES/MAINTENANCE 갱신, CHANGELOG, Release Notes(검증/미검증 항목 명시).
- **완료 기준**: 테스트 저장소에서 RC 게시 → MIG-01 재실행 통과 → 사용자 승인.
- **금지**: 사용자 승인 전 공개 저장소에 정식 v2.0.0 태그/Release 생성, `main` 병합.

## 작업량 추정(상대)
| Phase | 0 | 1 | 2 | 3 | 4 | 5 | 6 | 7a | 7b | 8 | 9 |
|---|---|---|---|---|---|---|---|---|---|---|---|
| 난이도 | 상 | 중 | 상 | 중 | 상 | 중 | 중 | 상 | 중 | 중 | 하 |
