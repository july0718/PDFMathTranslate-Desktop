# Phase 3 구현 및 검증 결과 (핵심 번역 UI)

- 실행일: 2026-12-06 · 브랜치 `develop/v2.0.0` (Phase 2 기준 커밋 `abb3bb6`)
- 격리 개발 루트: `<repo>\.devenv\` (`PMT_DEV_ROOT`로 재지정 가능, `.git/info/exclude` 제외)
- `VERSION` / `engine-manifest.json` `desktopAppVersion`: `1.3.0` 유지 (Phase 7a 시작 시 `2.0.0` 상향)

## 1. 커밋 이력 (`[v2 Phase 3]`)

| 순서 | 커밋 | 요약 | 검증 |
|---|---|---|---|
| 1 | `0e84e55` | `[v2 Phase 3] add PageRangeParser, TranslationOptionsValidator, DocumentService, SettingsService, and UT-OPT-01/02` | `Core.Tests` 47/47, LEG-01~06 PASS |
| 2 | `bd6e86e` | `[v2 Phase 3] add JsonSettingsStore, DpapiSecretStore, FileSystemService, PdfInspector, OutputMover, and tests` | `Infrastructure.Tests` 10/10 (`UT-SET-01/02`, `IT-SEC-01`), LEG-01~06 PASS |
| 3a | `6854d71` | `[v2 Phase 3] add localization resources, StageNameLocalizer, ViewModels, and App.Tests (UT-VM-01)` | `App.Tests` 3/3 (`UT-VM-01`), LEG-01~06 PASS |
| 3b | `2700a6d` | `[v2 Phase 3] implement TranslatePage, FirstRunWizard, MainWindow status bar, and bundle pmt_bridge` | 전체 12개 프로젝트 0 경고/0 오류, `IT-BR-03` 실 dual PDF `PdfInspector` 검증 PASS, `.devenv\rt-test\app\1.3.0` 배포·기동 PASS, LEG-01~06 PASS |

## 2. 격리 경로 및 엔진 탐색 규칙 (`Bootstrapper.cs`)

- **`userdata` 격리 (09 문서 §1)**:
  1. `--userdata <path>` 명령줄 인자
  2. `PMT_USERDATA_ROOT` 환경 변수
  3. 기본값 `<installRoot>\userdata`
  - 모든 단위·통합 테스트는 `%TEMP%` 하위 임시 폴더만 사용하며 운영 설치본 `%LOCALAPPDATA%\PDFMathTranslate-Desktop\` 아래에는 어떤 파일도 생성하지 않는다.
- **엔진 경로 탐색 (운영 설치본 폴백 금지)**:
  1. 명시적 `PMT_ENGINE_ROOT` 환경 변수(`<engineDir>\runtime\python.exe` 존재 확인)
  2. 앱 자체 설치 루트 `<installRoot>\runtime\versions\*\pdf2zh\runtime\python.exe`
  3. 둘 다 없으면 `Engine = null` → UI에 **"엔진 없음"** 상태 및 오류 `InfoBar` 표시, 번역 시작 버튼 비활성화. `%LOCALAPPDATA%\PDFMathTranslate-Desktop\`로 폴백하지 않는다.
- **브리지 홈 격리**: 개발/테스트 시 `PMT_BRIDGE_HOME` 환경 변수로 브리지 `USERPROFILE`/`HOME`을 `.devenv\home`으로 재지정한다.

## 3. 자동 테스트 결과

| 테스트 ID / 스위트 | 결과 | 상세 |
|---|---|---|
| `UT-OPT-01` (`PageRangeParser`) | **PASS** | 12개 케이스(유효/무효·정규화·문서 페이지 상한) 통과 |
| `UT-OPT-02` (`TranslationOptionsValidator`) | **PASS** | Mono/Dual 미선택, QPS 범위, 잘못된 정규식, 페이지 범위, 동일 언어 경고 통과 |
| `UT-SET-01` (`JsonSettingsStore`) | **PASS** | 알 수 없는 필드(`JsonExtensionData`) 라운드트립 보존 |
| `UT-SET-02` (`JsonSettingsStore`) | **PASS** | 손상 JSON 시 기본값 로드 + `settings.invalid-<ts>.json` 백업 생성 |
| `IT-SEC-01` (`DpapiSecretStore`) | **PASS** | 저장/조회/열거/삭제 통과, 평문 미포함 확인, 09 문서 고정 엔트로피 `SHA256("PDFMathTranslate-Desktop/secrets/v1")` + `DataProtectionScope.CurrentUser` 직접 복호화 검증 |
| `PdfInspector` 단위 + 실엔진 dual PDF | **PASS** | 일반 PDF `/Count` 추출, 객체 스트림 PDF `PageCount = null`("알 수 없음", 번역 무차단), 비PDF 거부, `IT-BR-03`에서 실 BabelDOC 0.7.1이 생성한 `dual` PDF 검사 통과(`IsValidPdfHeader=true`) |
| `OutputMover` | **PASS** | `Rename` 충돌(`paper.ko.mono (2).pdf`) 및 F-03 중복 경로 제거 통과 |
| `UT-VM-01` (`App.Tests`) | **PASS (3/3)** | 엔진 미설치/문서 없음/출력 미선택/키 미입력 시 `CanStartTranslation=false`, 언어 교체, 진행률(단계명+퍼센트, "페이지" 미포함), DPAPI 저장 후 `start.secrets` 전달 검증 |
| `rt-test` 배포·기동 검증 | **PASS** | `.devenv\rt-test\app\1.3.0\backend\pmt_bridge\pmt_bridge.py` 번들 확인, 앱 전용 `.NET 10.0.15` 런타임(`.devenv\rt-test\dotnet`)만으로 `MainWindow` + `TranslatePage` 렌더링·종료 코드 0 확인 |
| `LEG-01~06` | **PASS** | 커밋 1, 2, 3a, 3b 전 커밋에서 전수 통과 |

## 4. `RE-01` (예비) 수동 시연 결과 및 절차

- **결과**: **`RE-01` 예비 PASS (사용자 수동 시연, 2026-12-06)**
  - 실제 `.devenv\rt-test\app\1.3.0\PDFMathTranslate.App.exe`에서 영문 1페이지 번역 실행 → `mono`/`dual` PDF 및 glossary CSV 생성 확인(약 2분 45초)
  - `%USERPROFILE%\.config\pdf2zh\config.v3.toml` SHA-256 불변(`abd93a9f8a671c749c760795dadda0526775fded4312f1e39813761d3f4dacdc`), 잔존 `python`/`pythonw` 0개, 운영 설치본 `%LOCALAPPDATA%\PDFMathTranslate-Desktop\`에 `userdata` 미생성 확인
  - **참고**: `RE-01`의 **"뷰어 표시"** 항목은 Phase 5(PDF.js 뷰어 구현)에서 검증한다.

### 수동 시연 절차 (제품 앱에 테스트 전용 숨은 스위치 없음)
1. **테스트 전 `config.v3.toml` 해시 기록 및 영문 1페이지 샘플 PDF 생성**:
   ```powershell
   $repo = "C:\Users\july0\Desktop\PDFMathTranslate-Desktop"
   $dev  = Join-Path $repo ".devenv"
   (Get-FileHash "$env:USERPROFILE\.config\pdf2zh\config.v3.toml" -Algorithm SHA256).Hash.ToLowerInvariant()
   # 기대: abd93a9f8a671c749c760795dadda0526775fded4312f1e39813761d3f4dacdc

   $samplePdf = Join-Path $dev "work\re01-sample-1p.pdf"
   & "$dev\runtime\versions\v2.10.2\pdf2zh\runtime\python.exe" -I "$repo\spikes\bridge\make_sample_pdf.py" $samplePdf 1
   ```
2. **격리 환경 변수 설정 후 실제 `rt-test` WPF 앱 실행**:
   ```powershell
   $env:PMT_ENGINE_ROOT   = "$dev\runtime\versions\v2.10.2\pdf2zh"
   $env:PMT_USERDATA_ROOT = "$dev\work\re01-userdata"
   $env:PMT_BRIDGE_HOME   = "$dev\home"
   & "$dev\rt-test\app\1.3.0\PDFMathTranslate.App.exe"
   ```
3. **UI 클릭 순서**:
   - 최초 실행 마법사(`FirstRunWizard`)에서 감지된 엔진 `v2.10.2`, 서비스 `SiliconFlow Free`를 확인하고, **출력 폴더를 반드시 `.devenv\work\re01-out`으로 변경**(실제 `Documents` 폴더에 시연 결과물이 저장되지 않도록 격리)한 뒤 **[시작하기]** 클릭
   - `TranslatePage`에서 **[파일 추가]**(또는 Drag&Drop)로 `.devenv\work\re01-sample-1p.pdf` 추가
   - 원문 `영어 (en)`, 번역 `한국어 (ko)`, 서비스 `SiliconFlow Free`, 출력 `☑ Mono`, `☑ Dual`, 저장 폴더 `.devenv\work\re01-out` 확인(워터마크·`table_model`·일시정지 버튼 미노출 확인)
   - **[번역 시작]** 클릭 → 진행률 카드와 하단 상태 표시줄에 **단계명 + 퍼센트**만 표시되는지 확인("페이지 n" 미표시)
   - 번역 중 콘솔/PowerShell 창이 뜨지 않는지 육안 확인
4. **완료 후 확인**:
   - 출력 폴더에 `re01-sample-1p.ko.mono.pdf`, `re01-sample-1p.ko.dual.pdf` 2개 생성 확인
   - `config.v3.toml` SHA-256 재확인 → `abd93a9f8a671c749c760795dadda0526775fded4312f1e39813761d3f4dacdc` 동일 확인

## 5. 보호 대상 확인
- `%USERPROFILE%\.config\pdf2zh\config.v3.toml` SHA-256: `abd93a9f8a671c749c760795dadda0526775fded4312f1e39813761d3f4dacdc` (기준값과 동일, 무변경)
- 운영 설치본 `%LOCALAPPDATA%\PDFMathTranslate-Desktop\`, HKCU 운영 레지스트리, 운영 바로가기 무변경.
- `.devenv\` 미커밋(`.git/info/exclude` 유지).
