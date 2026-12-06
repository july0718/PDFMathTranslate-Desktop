# Release Notes — PDFMathTranslate Desktop v2.0.0

> 본 문서는 `v2.0.0-rc.1`(Pre-release) 및 정식 `v2.0.0` GitHub Release 본문 기준안입니다. (`.github/workflows/release.yml`에도 동일 요약이 반영되어 있습니다.)

---

## 한국어 릴리스 노트

### 개요
**PDFMathTranslate Desktop v2.0.0**은 [PDFMathTranslate-next](https://github.com/PDFMathTranslate-next/PDFMathTranslate-next) 및 [BabelDOC](https://github.com/funstory-ai/BabelDOC)을 Windows에서 네이티브 데스크톱 앱으로 사용할 수 있는 비공식 클라이언트입니다. 기존 Gradio 내장 웹 UI 방식에서 벗어나, 앱 전용 `.NET 10.0.15` 런타임 기반의 WPF(WPF-UI) 네이티브 인터페이스와 직접 Python stdio 브리지, 다중 작업 대기열, 내장 PDF.js 뷰어, DPAPI 키 암호화를 도입했습니다.

### 주요 변경 사항
- **네이티브 Windows 데스크톱 UI (WPF + WPF-UI, 앱 전용 `.NET 10.0.15`)**
  - 문서 번역, 작업 대기열, 번역 기록, PDF 뷰어, 용어집, 설정, 번역 엔진, 업데이트·유지보수, 레거시 WebUI 9개 화면 통합.
  - 설치·업데이트 시 `<설치폴더>\dotnet\`에 `.NET 10.0.15 Windows Desktop Runtime`을 SHA-512 검증 후 자동 배치(관리자 권한·전역 .NET 설치 불필요).
- **직접 Python stdio 브리지 (기본 네트워크 포트 미개방)**
  - 익명 파이프 + `CREATE_NO_WINDOW` + `KILL_ON_JOB_CLOSE` Job Object로 원본 엔진(`v2.10.2` / `BabelDOC v0.7.1`)을 직접 실행.
  - 기본 번역 경로에서 `0.0.0.0:7860` 포트를 열지 않으며 `%USERPROFILE%\.config\pdf2zh\config.v3.toml`을 수정하지 않음.
- **다중 문서 대기열·SQLite 기록·크래시 복구**
  - 복수 PDF/폴더 드래그 앤 드롭, 우선순위 변경, 일시중지·취소·재시도, SQLite(`userdata\jobs.db`) 기록 영속화 및 비정상 종료 후 `Interrupted` 복구.
- **내장 PDF 뷰어 (`PDF.js 6.5.438` + WebView2)**
  - 단일 보기 / 좌우 비교 보기 / 동기 스크롤(100 ms 디바운스), 본문 검색, 배율 조절, 원본/Mono/Dual 즉시 전환, 강화 CSP 및 격리 프로필(`userdata\WebView2Viewer`).
- **24종 번역 서비스 동적 폼 · DPAPI 키 보호 · 용어집 관리**
  - 설치된 엔진에서 24개 서비스 스키마 자동 조회(`--mode describe`), API 키 DPAPI 암호화(`userdata\secrets.dat`), 로그·예외 이중 마스킹(`sk-`, `AIza`, `Bearer`, KV/쿼리/등록 키, `<USER>`), `config.v3.toml` 읽기 전용 선택 가져오기, CSV 용어집 편집·검증·휴지통 삭제.
- **통합 수명주기 및 `v1.3.0` 무손실 업그레이드·롤백**
  - 앱 내 엔진 설치/롤백, 앱 업데이트/롤백, 저장공간 분석, 마스킹 진단 보고서, 독립 `PDFMathTranslate-Updater.exe` 유지보수 관리자 실행 및 선택적 레거시 WebUI 모드 제공.
  - 기존 `v1.3.0`에서 앱 내 자동 업데이트로 `v2.0.0` 전환 가능하며, 필요 시 `v1.3.0`으로 원복(롤백) 가능.

### 다운로드 안내
- **신규 설치 (권장):** `PDFMathTranslate-Desktop-Setup-v2.0.0-win64.exe` 실행 (8단계 GUI 마법사, 관리자 권한 불필요)
- **기존 `v1.2.0` / `v1.3.0` 사용자:** 앱 내 **도움말 → 데스크톱 앱 업데이트 확인**에서 바로 업데이트 (엔진·결과물·WebView2·`config.v3.toml` 보존)
- **수동 / 스크립트 설치:** `PDFMathTranslate-Desktop-v2.0.0-win64.zip` 압축 해제 후 `Install.cmd` 실행

### 검증 완료 항목
- Windows x64 Release 빌드(경고 0 / 오류 0), 버전 일치 검사, `MIG-02` 패키지 규칙(비압축 `23.47 MB` / 100 MB 한도), GitHub Actions CI 통과.
- 자동화 스위트: `.NET` xUnit **229/229 PASS**, Python 브리지 **12/12 PASS**, 레거시 7종(`LEG-01`~`06`, `HkcuGuard`) **ALL PASS**, 전 과정 무콘솔 검증(`RE-06`) **PASS**.
- 사용자 프로필 격리 실엔진 통합 테스트(`IT-BR-02`~`09`, `RE-01`, `RE-04` 잘못된 키, `RE-05` 업데이트·롤백 후 `userdata` 보존) 및 호스트 `config.v3.toml` 해시 불변 확인.
- 성능 측정: 1,000p 첫 페이지 표시 `206 ms`(`PT-01`), 페이지 이동 `184.4 ms`(`PT-02`), 비교 모드 WebView2 메모리 `479.9 MB`(`PT-03`), 패키지 콜드 스타트 평균 `2,264.7 ms` / 최대 `2,789 ms`(`PT-04`).
- 최종 패키지 격리 실증(`UI-10` 유지보수 관리자 창 오픈, `MIG-05` `v2.0.0 → v1.3.0` 롤백 + 복구된 `v1.3.0` 레거시 실번역 `LEG-07`) 및 Windows Sandbox 마이그레이션(`MIG-01/03/05/07`).

### 미검증 / 알려진 제한 사항 (필수 고지)
- **`UI-12` (다국어 부분 충족):** `LocalizationService`와 `Strings.{ko,en}.resx`(누락 키 0건)를 통해 좌측 내비게이션 9개 항목과 핵심 리소스 키의 실시간 한/영 전환을 지원합니다. 다만 각 하위 페이지 내부의 정적 라벨·안내 문구·버튼 텍스트는 `v2.0.0`에서 한국어 기본으로 유지되며, 전체 화면 영문화는 후속 마이너 버전에서 확장 예정입니다.
- **`RE-02` (300~500페이지 대용량 실번역) 미실행:** 무료 외부 API(`SiliconFlowFree`) 호출 제한 및 장시간 소요 사유로 본 릴리스에서는 실측하지 않았습니다.
- **`RE-03` (60분 이상 장시간 연속 UI 소크 테스트) 미실행:** 60분 연속 실측은 미실행 상태입니다(대기열 4 Hz 스로틀링 및 비-UI 스레드 갱신 차단은 자동화 테스트로 검증).
- **RC 최종 실증 예정 항목 (`RC_VERIFICATION_PLAN.md` 참조):** 최종 패키지 `v1.3.0 → v2.0.0` 업그레이드 재시험(`MIG-01`), 클린 Windows Sandbox `Setup.exe` 최초 설치·번역(`RE-07`), 실제 GitHub 테스트 저장소 경유 실패 롤백(`RE-08`).
- **코드 서명:** Authenticode 코드 서명이 없는 오픈소스 배포본이므로 Windows SmartScreen 경고가 표시될 수 있습니다. 반드시 공식 `.sha256` 체크섬으로 무결성을 확인하세요.

---

## English Release Notes

### Summary
**PDFMathTranslate Desktop v2.0.0** introduces a native Windows fluent desktop UI (WPF + WPF-UI on an app-local `.NET 10.0.15` runtime), direct Python stdio bridge (zero open TCP port by default), multi-document queue & SQLite job history, built-in `PDF.js 6.5.438` single/side-by-side sync viewer, 24-provider dynamic settings with DPAPI encryption, CSV glossary management, unified in-app lifecycle tools, seamless `v1.3.0 → v2.0.0` upgrade & rollback, and an opt-in Legacy WebUI mode.

### Verified vs. Known Limitations
- **Verified:** Windows x64 build (0w/0e), `MIG-02` rules (`23.47 MB` / `100 MB`), `.NET` xUnit (`229/229`), Python bridge (`12/12`), legacy suites (`LEG-01`–`LEG-06`), profile-isolated real-engine tests (`IT-BR-02`–`09`, `RE-01`, `RE-04`, `RE-05`, `RE-06`), performance targets (`PT-01`–`PT-04`), isolated packaged `UI-10`/`MIG-05`/`LEG-07`, and Windows Sandbox `MIG-01/03/05/07`.
- **Partial / Unverified:**
  - **`UI-12` (Localization — Partial):** Live `ko`/`en` switching covers `Strings.{ko,en}.resx` (zero missing keys) and all 9 main navigation items; interior static labels on sub-pages remain Korean in `v2.0.0` and will expand to full English in a subsequent minor release.
  - **`RE-02` (300–500 page large-document real translation):** Not executed (free external API limits & duration).
  - **`RE-03` (≥ 60-minute continuous UI soak test):** Not executed as a live 60-minute soak run.
  - **RC Final Verification Gate:** Final-package `MIG-01`, clean Windows Sandbox `RE-07`, and real GitHub-hosted failure rollback `RE-08` (see `RC_VERIFICATION_PLAN.md`).
