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
| 4 | *(본 커밋)* | `[v2 Phase 6] add UI-03/UI-12 tests and record Phase 6 verification results (25 A-items checklist)` |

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
- 총 **152건 / 152건 PASS** (실패 0, 건너뜀 0)
  - `PDFMathTranslate.Lifecycle.Tests` (`net10.0-windows`): **17 / 17**
  - `PDFMathTranslate.Lifecycle.Tests` (`net48`): **17 / 17**
  - `PDFMathTranslate.Core.Tests` (`net10.0`): **64 / 64** (`UT-OPT-03` 7케이스, `UT-GL-01` BOM/헤더누락/구분자오류/중복/왕복 포함)
  - `PDFMathTranslate.Infrastructure.Tests` (`net10.0-windows`): **40 / 40** (`ProviderCatalogService` 캐시·엔진 태그 무효화·DPAPI 저장·평문 미노출, `GlossaryService`, `SqliteJobStore.job_glossaries` 및 파일 누락 사전 검사 포함)
  - `PDFMathTranslate.App.Tests` (`net10.0-windows`): **14 / 14** (`UI-03` 동적 프로필·비밀 마스킹·`enhance_compatibility` 연동·등록 시점 스냅샷 격리·용어집 저장, `UI-12` `ko`/`en` 전환 및 `Strings.{ko,en}.resx` 누락 키 0 자동 검사 포함)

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

## 5. Phase 6 수동 시연 절차 (격리 환경)

1. 최신 앱을 `.devenv\rt-test\app\1.3.0`에 발행하고 격리 `userdata`로 실행합니다:
   ```powershell
   $dev = "C:\Users\july0\Desktop\PDFMathTranslate-Desktop\.devenv"
   $env:DOTNET_CLI_HOME = "$dev\clihome"
   $env:NUGET_PACKAGES  = "$dev\nuget"
   & "$dev\sdk\dotnet.exe" publish src\App\PDFMathTranslate.App.csproj -c Release -r win-x64 --self-contained false -o "$dev\rt-test\app\1.3.0"

   $env:PMT_ENGINE_ROOT = "$dev\runtime\versions\v2.10.2\pdf2zh"
   $env:PMT_BRIDGE_HOME = "$dev\home"
   & "$dev\rt-test\app\1.3.0\PDFMathTranslate.App.exe" --userdata "$dev\work\re06-userdata"
   ```
2. **서비스 추가·키 마스킹 (`설정 > 번역 서비스`)**:
   - 24개 서비스 목록 로드 확인 → `CLITranslator` 또는 `ClaudeCode` 선택 시 외부 명령 실행 경고 배너 확인.
   - `OpenAI` 선택 후 가짜 키(`sk-manual-demo-9999`) 입력 → `프로필 저장 (DPAPI)` 클릭 → 입력칸 비워지고 `저장된 값: ••••9999` 표시 확인, `.devenv\work\re06-userdata\settings.json`과 `cache\describe-v2.10.2.json`에 평문 키 0건 확인.
3. **고급 옵션 실제 번역 반영 (`문서 번역 > 고급 번역 옵션`)**:
   - `호환성 향상` 체크 시 `PDF 정리 생략`·`서식 있는 텍스트 번역 비활성` 자동 체크 확인.
   - `Dual 번역문 우선` 또는 `자동 추출 용어집 CSV 저장` 등 고급 옵션을 켜고 1페이지 PDF 번역 실행 → 정상 완료 확인.
4. **용어집 적용 (`용어집` + `문서 번역`)**:
   - `용어집` 화면에서 새 용어집(`source,target,tgt_lng`) 생성·저장 → `문서 번역`에서 `[CSV 추가]`로 첨부 후 번역 실행, `jobs.db` `job_glossaries` 기록 확인.
5. **기존 `config.v3.toml` 읽기 전용 가져오기 (`설정 > 기존 설정 가져오기`)**:
   - 실제 `%USERPROFILE%\.config\pdf2zh\config.v3.toml` 경로 지정 → `[미리보기]`(비밀 존재 여부만 표시) → `[가져오기 실행]` 후 `"원본 파일에 API 키가 평문으로 남아 있을 수 있음"` 안내 확인.
   - 전/후 `(Get-FileHash "$env:USERPROFILE\.config\pdf2zh\config.v3.toml" -Algorithm SHA256).Hash.ToLower()`가 `abd93a9f8a671c749c760795dadda0526775fded4312f1e39813761d3f4dacdc`로 불변인지 확인.
6. **한/영 전환 (`설정 > 일반`)**:
   - `UI 언어`를 `en`으로 변경 후 `일반 설정 저장` 클릭 → 좌측 내비게이션 메뉴가 영어(`Translate`, `Queue`, `History`, `PDF Viewer`, `Glossary`, `Settings` 등)로 즉시 전환되고, `ko`로 되돌리면 한국어로 복원되는지 확인.
