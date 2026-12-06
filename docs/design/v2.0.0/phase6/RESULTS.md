# Phase 6 — 고급 설정·번역 서비스 동적 폼·용어집·설정 가져오기 검증 결과

- 작성일: 2026-12-06
- 브랜치: `develop/v2.0.0`
- 개발 루트: `<repo>\.devenv` (`.NET SDK 10.0.404`, 격리 엔진 `v2.10.2`, 격리 홈 `.devenv\home`)
- 제품 버전: `1.3.0` 유지 (`VERSION` / `desktopAppVersion` 무변경)

## 1. 커밋 목록

| 순서 | 커밋 | 요약 |
|---|---|---|
| 1 | `23c6a04` | `[v2 Phase 6] add RateLimitCalculator, GlossaryCsvValidator, GlossaryService, ProviderCatalogService, termProvider, job_glossaries, UT-OPT-03, and UT-GL-01` |
| 2 | `83842fe` | `[v2 Phase 6] implement GlossaryPage, GlossaryViewModel, and TranslatePage advanced options & glossary attachment` |
| 3 | `e43c9f4` | `[v2 Phase 6] implement SettingsPage, SettingsViewModel, dynamic 24-provider form, bridge import-config UI, and ko/en LocalizationService` |
| 4 | `076fbbc` | `[v2 Phase 6] add UI-03/UI-12 tests and record Phase 6 verification results (25 A-items checklist)` |
| 5 | `c9bf8a3` | `[v2 Phase 6] fix UI-thread crash, add global exception handlers, unify profiles/glossaries, fix secret masking, per-secret import, and consistent redaction` |
| 6 | `16f6052` | `[v2 Phase 6] restrict import-config to selected service schema, enforce bridge field allowlist, collapse error details, preserve default profile, recycle-bin glossary delete, and stabilize UI_03` |
| 7 | *(본 커밋)* | `[v2 Phase 6] pass valued CLI args as --key=value, fix glossary delete/list layout, and make all 6 pages responsive at default/minimum window sizes` |

## 2. `06_FEATURE_MAPPING.md` A 항목 25개 완료 체크리스트 (100% 반영)

- **F-03 정정**: `watermark_output_mode`는 BabelDOC 0.7.1에서 deprecated(Phase 0 F-03)이므로 UI 비노출 유지, [06_FEATURE_MAPPING.md](../06_FEATURE_MAPPING.md)의 분류를 `X (F-03, BabelDOC 0.7.1에서 deprecated)`로 정정함.
- **F-04 구분 확인**: `pdf2zh_next 2.10.2` 실엔진 `PDFSettings` 검사 결과 `translate_table_text: bool = True`(`--translate-table-text`)는 F-04의 `table_model`과 **별개의 실재 활성 필드**임을 확인하고 UI·브리지에 연결함.

| # | A 항목 (`06_FEATURE_MAPPING.md`) | 화면 위치 | 브리지 / 엔진 필드 | 테스트 ID | 상태 |
|---|---|---|---|---|---|
| 1 | 요청 제한 모드 (RPM / 동시요청 / 사용자정의) | `설정 > 요청 제한` | `options.qps`, `options.poolMaxWorkers` → `--qps`, `--pool-max-workers` | `UT-OPT-03`, `UI-03` | **완료** |
| 2 | 자동 용어 추출 on/off | `문서 번역 > 고급 번역 옵션` | `options.autoExtractGlossary` → `--no-auto-extract-glossary` | `UI-03`, `IT-BR-01` | **완료** |
| 3 | 용어 추출 전용 서비스·요청 제한 | `설정 > 번역 서비스 (용어 추출 전용 서비스)` | `termProvider` (`--term-<engine>`, `--term-<field>`, `--term-qps`, `--term-pool-max-workers`) | `UI-03`, `IT-BR-01` | **완료** |
| 4 | 번역된 페이지만 포함 | `문서 번역 > 고급 번역 옵션` | `options.onlyIncludeTranslatedPage` → `--only-include-translated-page` | `UT-OPT-02` | **완료** |
| 5 | Dual 번역문 우선 | `문서 번역 > 고급 번역 옵션` | `options.dualTranslateFirst` → `--dual-translate-first` | `UT-OPT-02` | **완료** |
| 6 | Dual 페이지 교차 | `문서 번역 > 고급 번역 옵션` | `options.useAlternatingPagesDual` → `--use-alternating-pages-dual` | `UT-OPT-02` | **완료** |
| 7 | 사용자 시스템 프롬프트 | `문서 번역 > 고급 번역 옵션` | `options.customSystemPrompt` → `--custom-system-prompt` | `UT-OPT-02` | **완료** |
| 8 | 최소 텍스트 길이 | `문서 번역 > 고급 번역 옵션` | `options.minTextLength` → `--min-text-length` | `UT-OPT-02` | **완료** |
| 9 | 레이아웃 RPC | `문서 번역 > 고급 번역 옵션` | `options.rpcDoclayout` → `--rpc-doclayout` | `UT-OPT-02` | **완료** |
| 10 | 자동 추출 용어집 저장 | `문서 번역 > 고급 번역 옵션` | `options.saveAutoExtractedGlossary` → `--save-auto-extracted-glossary` | `UT-OPT-02` | **완료** |
| 11 | 주 글꼴 | `문서 번역 > 고급 번역 옵션` | `options.primaryFontFamily` → `--primary-font-family` | `UT-OPT-02` | **완료** |
| 12 | PDF 정리 생략 | `문서 번역 > 고급 번역 옵션` | `options.skipClean` → `--skip-clean` | `UI-03` | **완료** |
| 13 | 서식 있는 텍스트 번역 비활성 | `문서 번역 > 고급 번역 옵션` | `options.disableRichTextTranslate` → `--disable-rich-text-translate` | `UI-03` | **완료** |
| 14 | 호환성 향상 (연동 체크 로직 포함) | `문서 번역 > 고급 번역 옵션` | `options.enhanceCompatibility` → `--enhance-compatibility` + 켜면 `skipClean`·`disableRichTextTranslate` 자동 ON | `UI-03` | **완료** |
| 15 | 짧은 줄 분할 + 계수 | `문서 번역 > 고급 번역 옵션` | `options.splitShortLines`, `options.shortLineSplitFactor` → `--split-short-lines`, `--short-line-split-factor` | `UT-OPT-02` | **완료** |
| 16 | 표 텍스트 번역 (F-04 `table_model`과 별개 실재 필드) | `문서 번역 > 고급 번역 옵션` | `options.translateTableText` → `--translate-table-text` | `UT-OPT-02` | **완료** |
| 17 | 스캔 감지 생략 | `문서 번역 > 고급 번역 옵션` | `options.skipScannedDetection` → `--skip-scanned-detection` | `UT-OPT-02` | **완료** |
| 18 | OCR 우회 / 자동 OCR 우회 | `문서 번역 > 고급 번역 옵션` | `options.ocrWorkaround`, `options.autoEnableOcrWorkaround` → `--ocr-workaround`, `--auto-enable-ocr-workaround` | `UT-OPT-02` | **완료** |
| 19 | 파트당 최대 페이지 | `문서 번역 > 고급 번역 옵션` | `options.maxPagesPerPart` → `--max-pages-per-part` | `UT-OPT-02` | **완료** |
| 20 | 수식 글꼴 / 문자 패턴 | `문서 번역 > 고급 번역 옵션` | `options.formularFontPattern`, `options.formularCharPattern` → `--formular-font-pattern`, `--formular-char-pattern` | `UT-OPT-02` | **완료** |
| 21 | 캐시 무시 | `문서 번역 > 고급 번역 옵션` | `options.ignoreCache` → `--ignore-cache` | `UT-OPT-02` | **완료** |
| 22 | 기타 레이아웃 옵션 묶음 (교차 줄번호 병합, 비수식 선 제거, IOU, 그림·표 보호, 수식 오프셋 생략) | `문서 번역 > 고급 번역 옵션` | `--no-merge-alternating-line-numbers`, `--no-remove-non-formula-lines`, `--non-formula-line-iou-threshold`, `--figure-table-protection-threshold`, `--skip-formula-offset-calculation` | `UT-OPT-02` | **완료** |
| 23 | 저장된 설정 불러오기 (`config.v3.toml` 읽기 전용) | `설정 > 기존 설정 가져오기` | 브리지 `--mode import-config` (C# TOML 파서 미사용, 비밀 동의 체크박스 + 원본 평문 잔존 안내) | `IT-BR-01` (fixture) | **완료** |
| 24 | 오프라인 에셋 복원 / Warmup 상태 | `설정 > 일반 (오프라인 에셋 상태)` + 브리지 기동 자동 복원 | 엔진 기동 시 `offline_assets_*.zip` 자동 감지·복원(PyStand 동일) | `IT-BR-01` | **완료** |
| 25 | 번역 서비스 24종 동적 폼 & `CLITranslator`/`ClaudeCode` 외부 실행 경고 | `설정 > 번역 서비스` | 브리지 `--mode describe` → `ProviderCatalogService` (`userdata\cache\describe-<engineTag>.json` 캐시, 엔진 변경 시 무효화) | `IT-BR-09`, `UI-03` | **완료** |

*(참고: 용어집 CSV 관리 `GlossaryPage` + `GlossaryCsvValidator` + `job_glossaries` 테이블 + 실행 전 파일 존재 검사, 한/영 `ko`/`en` 전환 `LocalizationService` + `Strings.{ko,en}.resx` 누락 키 0 자동 검사도 본 Phase에서 함께 완료)*

## 3. 자동 테스트 결과

### 3.1 빌드 (`scripts\Build.ps1`)
- 결과: **PASS** (경고 0, 오류 0)

### 3.2 .NET 단위·통합 테스트 (`dotnet test PDFMathTranslate-Desktop.sln -c Release --no-build --filter "Category!=RealEngine"`)
- 총 **159건 / 159건 PASS** (실패 0, 건너뜀 0)
  - `PDFMathTranslate.Lifecycle.Tests` (`net10.0-windows`): **17 / 17**
  - `PDFMathTranslate.Lifecycle.Tests` (`net48`): **17 / 17**
  - `PDFMathTranslate.Core.Tests` (`net10.0`): **64 / 64** (`UT-OPT-03` 7케이스, `UT-GL-01` BOM/헤더누락/구분자오류/중복/왕복 포함)
  - `PDFMathTranslate.Infrastructure.Tests` (`net10.0-windows`): **43 / 43** (`ProviderCatalogService` 캐시·엔진 태그 무효화·DPAPI 저장·평문 미노출, `GlossaryService`, `SqliteJobStore.job_glossaries` 최초 1회 기록 및 파일 누락 사전 검사, `LogRedactor` 및 `SqliteJobStore.error_detail`의 `C:\Users\<name>`·부분 `sk-` 마스킹 포함)
  - `PDFMathTranslate.App.Tests` (`net10.0-windows`): **18 / 18** (`UI-03` 저장/재선택/재시작 후 마스킹 유지, 기본 프로필 유지·사용자 선택 보존, 단일 UI 스레드 `SynchronizationContext` 결정적 실행 및 비-UI 스레드 갱신 금지, 용어집 등록→번역 화면 체크→`job_glossaries` 기록→휴지통 삭제 위임, `%ENVVAR%` 확장·정규화·재가져오기 중복 방지·개별 비밀 키 선택, `ErrorMessageLocalizer` 요약/상세 분리, 전역 예외 마스킹 포맷, `UI-12` `ko`/`en` 전환 및 `Strings.{ko,en}.resx` 누락 키 0 자동 검사 포함)
- `UI_03` 연속 반복 검증: **20 / 20 PASS**
- Python 브리지 단위 테스트 (`tests/Bridge.Tests`): **12 / 12 PASS** (다중 서비스+`gui_settings` fixture TOML 필터링·정규화, `INVALID_PROVIDER_FIELD` 미지/교차 서비스 필드 거부, `--key=value` 단일 토큰으로 `"-"` 시작 값 옵션 주입 방지, `redact.py` 부분 `sk-` 및 Windows 홈 경로 마스킹 포함)
- `src/App/**/*.cs` `ConfigureAwait` 감사: **0건**

### 3.5 기본(`1200×760`)·최소(`900×600`) 창 크기 전 화면 레이아웃 잘림 점검

| 화면 | 점검 결과 및 보강 내용 | 상태 |
|---|---|---|
| 문서 번역 (`TranslatePage`) | 진행 카드 하단 버튼·`번역 결과` 헤더 버튼·`출력 형식`(Mono/Dual) 체크박스를 `WrapPanel`로 전환해 최소 창 폭(`900px`, 좌측 `~304px`/우측 `320px`)에서도 잘림 없음 | **PASS** |
| 작업 대기열 (`QueuePage`) | 상단 버튼과 카드 내 `[맨 위로]/[취소]/[다시 번역]/[로그]` 버튼 줄을 `WrapPanel`로 전환하고 파일명에 `TextWrapping="Wrap"` 적용 | **PASS** |
| 번역 기록 (`HistoryPage`) | 상단 검색/새로고침 줄과 카드 내 `[뷰어에서 열기]/[폴더 열기]/[기록 삭제]` 버튼 줄을 `WrapPanel`로 전환해 긴 파일명·최소 폭에서도 잘림 없음 | **PASS** |
| PDF 뷰어 (`ViewerPage`) | 상단 툴바는 기존 `WrapPanel` 유지, 상태 표시줄 우측 `SyncScrollNote` 우선 도킹 + `StatusMessage` `CharacterEllipsis` 적용 | **PASS** |
| 용어집 (`GlossaryPage`) | `[선택한 용어집 제거]`를 좌측 `등록된 용어집` 목록 하단으로 이동(선택 없음 시 비활성), 좌측 목록은 이름 + `N개 항목 · 앱 관리/외부 파일`(전체 경로는 `ToolTip`), 우측 편집 툴바는 `WrapPanel` 적용 | **PASS** |
| 설정 (`SettingsPage`) | `번역 서비스` 좌측 폭 `250px` 조정, `ProviderFormHeading` + `[서비스 목록 새로고침]`에 `WrapPanel` 적용, 프로필 목록 `CharacterEllipsis` 적용(나머지 3개 탭은 세로 `StackPanel`+`ScrollViewer`로 잘림 없음) | **PASS** |

### 3.3 실엔진 통합 테스트 (`Category=RealEngine`, `.devenv\runtime\versions\v2.10.2\pdf2zh` + `.devenv\home`)
- `IT_BR_06_InvalidOpenAiKey_MapsToAuthFailed_AndRedactsKey` (명백한 가짜 키 사용): **PASS** (6s)
- `IT_BR_09_DescribeProviders_Extracts24Services` (v2.10.2 `describe`에서 24개 서비스·필드 추출): **PASS** (6s)

### 3.4 레거시 회귀 테스트 (`LEG-01~06`) 및 보호 기준선
- `Run-BackendTests`, `Run-EngineManagerTests`, `Run-AppUpdateTests`, `Run-MaintenanceTests`, `Test-Installer`, `Package.ps1`, `Test-Setup`, `Test-NoConsoleWindows`: **전 항목 PASS**
- `%USERPROFILE%\.config\pdf2zh\config.v3.toml` SHA-256: `abd93a9f8a671c749c760795dadda0526775fded4312f1e39813761d3f4dacdc` (**불변**)

## 4. 미실행 항목 (정직 기록)

| 항목 | 상태 | 사유 / 예정 |
|---|---|---|
| 원격 GitHub Actions CI | 미실행 | 사용자 수동 시연 및 Phase 6 승인·push 승인 후 실행 예정 |
| 사용자 GUI 수동 시연 | 대기 중 | 아래 §5 절차로 사용자 수동 시연 예정 |

## 5. Phase 6 수동 재시연 절차 (격리 환경)

*(이전 시연 앱 창이 열려 있다면 먼저 닫은 뒤 실행하세요.)*

1. 최신 앱을 `.devenv\rt-test\app\1.3.0`에 발행하고 격리 `userdata`로 실행합니다:
   ```powershell
   $dev = "C:\Users\july0\Desktop\PDFMathTranslate-Desktop\.devenv"
   $env:DOTNET_CLI_HOME = "$dev\clihome"
   $env:NUGET_PACKAGES  = "$dev\nuget"
   & "$dev\sdk\dotnet.exe" publish src\App\PDFMathTranslate.App.csproj -c Release -r win-x64 --self-contained false -o "$dev\rt-test\app\1.3.0"

   $env:PMT_ENGINE_ROOT = "$dev\runtime\versions\v2.10.2\pdf2zh"
   $env:PMT_BRIDGE_HOME = "$dev\home"
   & "$dev\rt-test\app\1.3.0\PDFMathTranslate.App.exe" --userdata "$dev\work\re06b-userdata"
   ```
2. **키 마스킹 유지 (`설정 > 번역 서비스`)**:
   - `[새 프로필]` → `OpenAI` 선택, 가짜 키(`sk-manual-demo-9999`) 입력 → `프로필 저장 (DPAPI)` 클릭 → 입력칸이 비워지고 즉시 `저장된 값: ••••••••9999`가 표시되는지 확인.
   - 좌측 목록에서 `SiliconFlow Free`를 눌렀다가 방금 저장한 OpenAI 프로필을 다시 클릭했을 때, 그리고 앱을 종료·재시작한 뒤 해당 프로필을 선택했을 때도 `저장된 값: ••••••••9999`가 유지되는지 확인.
3. **번역 화면 프로필·용어집 선택 (`용어집` + `문서 번역`)**:
   - `용어집` 화면에서 용어집을 만들고 `기본 활성화`를 체크해 저장 → `settings.json`의 `glossaries[]`에 등록되는지 확인.
   - `문서 번역` 화면에서:
     - `번역 서비스` 드롭다운에 `SiliconFlow Free` + 방금 설정에서 추가한 OpenAI 프로필이 그대로 표시되고 `[설정에서 서비스 추가]` 버튼이 설정 화면으로 이동하는지 확인(인라인 키 입력란 없음).
     - `고급 번역 옵션` Expander 밖, 서비스 선택 바로 아래 `용어집` 체크 목록에 등록한 용어집이 체크된 상태로 표시되는지 확인.
4. **기존 `config.v3.toml` 개별 키 선택 및 환경변수 확장 (`설정 > 기존 설정 가져오기`)**:
   - `%USERPROFILE%\.config\pdf2zh\config.v3.toml` 파일이 존재하면 기본 경로가 자동 입력되어 있는지 확인(또는 직접 `%USERPROFILE%\.config\pdf2zh\config.v3.toml` 입력).
   - `[미리보기]` 클릭 → 감지된 비밀 필드마다 개별 체크박스가 표시되는지 확인 → 원하는 키만 선택 후 `[가져오기 실행]` → 원본 SHA-256 불변(`abd93a9f8a671c749c760795dadda0526775fded4312f1e39813761d3f4dacdc`) 확인.
