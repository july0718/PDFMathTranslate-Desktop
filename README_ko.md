# PDFMathTranslate Desktop

[English Documentation (README.md)](README.md)

> **비공식 프로젝트 고지:** **PDFMathTranslate Desktop**은 [PDFMathTranslate-next](https://github.com/PDFMathTranslate-next/PDFMathTranslate-next) 및 [BabelDOC](https://github.com/funstory-ai/BabelDOC)의 **비공식** Windows 데스크톱 클라이언트입니다. 원본 프로젝트 개발팀과 제휴하거나 공식적으로 지원하는 프로젝트가 아니며, 원본 번역 엔진 소스코드를 수정하지 않고 Windows 네이티브 데스크톱 UI에서 안전하게 실행합니다.

---

## 프로젝트 소개

**PDFMathTranslate Desktop v2.0.0**은 앱 전용 `.NET 10.0.15` 런타임 기반의 네이티브 WPF(WPF-UI) 데스크톱 클라이언트입니다. 기존 내장 Gradio 웹페이지 대신 직접 Python stdio 브리지, 다중 문서 번역 대기열, 내장 고성능 PDF 뷰어(PDF.js 6.5.438), DPAPI 암호화 API 키 저장, CSV 용어집 관리, 통합 엔진·업데이트·유지보수 화면을 제공합니다. 기존 `v1.3.0` 사용자의 무손실 자동 업그레이드, `v1.3.0` 복구(롤백), 선택적 레거시 WebUI 모드까지 함께 지원합니다.

## 주요 기능 (v2.0.0)

- **네이티브 Windows 데스크톱 UI (WPF + WPF-UI):** **문서 번역**, **작업 대기열**, **번역 기록**, **PDF 뷰어**, **용어집**, **설정**, **번역 엔진**, **업데이트·유지보수**, 선택적 **레거시 WebUI** 화면 제공. 전 과정 콘솔 창 0건(`RE-06`) 및 `Ctrl+Enter` 키보드 번역 시작 지원.
- **직접 Python stdio 브리지 (기본 네트워크 포트 미개방):** 공식 `pdf2zh-next` / `BabelDOC` 엔진을 익명 파이프와 `KILL_ON_JOB_CLOSE` Windows Job Object로 직접 구동합니다. 기본 경로에서 `0.0.0.0:7860` 포트를 열지 않으며 `%USERPROFILE%\.config\pdf2zh\config.v3.toml`을 수정하지 않습니다.
- **다중 문서 대기열·SQLite 기록·크래시 복구:** 여러 PDF/폴더 드래그 앤 드롭, 우선순위 조정, 일시중지·취소·재시도, SQLite(`userdata\jobs.db`) 이력 영속화, 비정상 종료 후 `Interrupted` 안전 복구를 지원합니다.
- **내장 PDF 뷰어 (PDF.js 6.5.438 + WebView2):** 단일 보기·좌우 비교 보기·동기 스크롤, 본문 검색, 배율 조절, 원본/Mono/Dual 즉시 전환, 강화 CSP 및 격리 프로필(`userdata\WebView2Viewer`)을 제공합니다.
- **24종 번역 서비스 동적 설정 및 DPAPI 키 보호:** 설치된 엔진에서 24개 서비스 스키마를 자동 조회(`--mode describe`)해 폼을 구성하고, API 키는 Windows DPAPI(`userdata\secrets.dat`)로 암호화합니다. 로그·예외에서 키(`sk-`, `AIza`, `Bearer`, KV/쿼리/등록 키) 및 `<USER>` 경로를 이중 마스킹하며, 기존 `config.v3.toml`에서 읽기 전용 선택 가져오기를 지원합니다.
- **용어집 CSV 관리 및 고급 번역 옵션:** 용어집 CSV 생성·편집·검증·작업별 첨부 및 BabelDOC/pdf2zh-next 고급 옵션(요청 제한, 호환성 향상, OCR/레이아웃/수식 패턴 등)을 지원합니다.
- **통합 엔진·앱 업데이트·유지보수:** 앱 내부 또는 독립 `net48` `PDFMathTranslate-Updater.exe`에서 번역 엔진 설치/롤백, 앱 업데이트/롤백, 저장공간 정리, 마스킹 진단 보고서, 3모드 안전 제거를 수행합니다. 프로세스 간 `ActivityRegistry`(`EnsureIdle`)로 번역/레거시 WebUI 중 변경을 차단합니다.
- **`v1.3.0 → v2.0.0` 자동 업그레이드 및 롤백:** 기존 `v1.3.0`에서 앱 전용 `.NET 10.0.15` 런타임(SHA-512 검증)을 자동 설치해 업그레이드하며, 핸드셰이크 실패 시 자동 롤백과 `v1.3.0` 수동 복구를 지원합니다.
- **선택적 레거시 WebUI 모드:** 호환성 폴백이 필요할 때만 명시적 동의 후 별도 창(분리된 `WebView2` 프로필)으로 원본 Gradio WebUI를 실행하며, 창을 닫으면 서버를 즉시 종료합니다.

## 지원 운영체제 및 시스템 요구사항

- **지원 OS:** Windows 10 (64비트 / x64), Windows 11 (64비트 / x64)
- **필수 런타임:**
  - **.NET 10.0.15 Windows Desktop Runtime:** 설치/업데이트 시 `<설치폴더>\dotnet\`에 앱 전용으로 자동 설치(SHA-512 검증)되므로 전역 .NET 설치나 관리자 권한이 필요하지 않습니다.
  - **.NET Framework 4.8** (Windows 10/11 기본 내장 — 루트 런처 스텁, Setup 마법사, 독립 Updater/유지보수 도구 실행용).
  - [Microsoft Edge WebView2 Runtime](https://developer.microsoft.com/en-us/microsoft-edge/webview2/) (Windows 11 및 최신 Windows 10 기본 포함 — 내장 PDF 뷰어 및 선택적 레거시 WebUI용).
  - Microsoft Visual C++ 재배포 가능 패키지 2015–2022 (x64) — 원본 Python/네이티브 엔진 실행에 필요 ([Microsoft 공식 다운로드](https://aka.ms/vs/17/release/vc_redist.x64.exe)).
- **여유 저장 공간:** 약 1.7 GB 이상 (앱 + 앱 전용 `.NET 10` 런타임 + 공식 `with-assets` 엔진·폰트·레이아웃 모델 포함).
- **호환 원본 번역 엔진:** `PDFMathTranslate-next v2.10.2` / `BabelDOC v0.7.1` (`pdf2zh-v2.10.2-BabelDOC-v0.7.1-with-assets-win64.zip`).

## 다운로드 및 설치 방법

### 방법 A: 단일 Setup.exe 설치 마법사 (신규 사용자 권장)
1. [Releases](../../releases) 페이지에서 **`PDFMathTranslate-Desktop-Setup-v2.0.0-win64.exe`**를 다운로드합니다(`.sha256`로 무결성 확인 권장).
2. 더블클릭하여 8단계 설치 마법사를 따라 설치합니다(관리자 권한 불필요).
   *(참고: Authenticode 코드 서명이 없는 오픈소스 배포본이므로 최초 실행 시 Windows SmartScreen 경고가 표시될 수 있습니다.)*

### 방법 B: 기존 `v1.2.0` / `v1.3.0` 사용자 앱 내 업데이트
1. 기존 앱에서 **도움말 → 데스크톱 앱 업데이트 확인**을 열어 `v2.0.0` 업데이트를 승인합니다.
2. 번역 엔진, 번역 결과물, `WebView2` 프로필, 로그, `config.v3.toml`은 그대로 보존되며 `v1.3.0` 복구 백업이 자동 유지됩니다.

### 방법 C: ZIP 수동 설치
1. [Releases](../../releases) 페이지에서 **`PDFMathTranslate-Desktop-v2.0.0-win64.zip`**을 다운로드해 임시 폴더에 전체 압축 해제합니다.
2. **`Install.cmd`**를 더블클릭하거나 `.\Install.ps1 -AutoDownload -NonInteractive`를 실행합니다.

자세한 설치·CLI 옵션은 [docs/INSTALL.md](docs/INSTALL.md)를 참고하세요.

## 번역 서비스 및 `SiliconFlowFree` 사용

- **기본 즉시 번역:** `SiliconFlowFree`가 기본 프로필로 준비되어 있어 API 키 없이 원문/번역 언어(예: `English` → `Korean`)를 고르고 PDF를 끌어 놓은 뒤 **번역 시작**(또는 `Ctrl+Enter`)을 누르면 바로 번역됩니다.
- **24종 서비스 설정:** **설정 → 번역 서비스**에서 `OpenAI`, `DeepL`, `Gemini`, `DeepSeek`, `Ollama`, `OpenAICompatible` 등의 프로필을 추가할 수 있으며 API 키는 Windows DPAPI(`userdata\secrets.dat`)로 암호화 저장됩니다.
- **기존 설정 가져오기:** **설정 → 기존 설정 가져오기**에서 `%USERPROFILE%\.config\pdf2zh\config.v3.toml`의 일반 옵션 및 선택한 API 키만 읽기 전용으로 가져올 수 있습니다(원본 파일 미수정).

> **외부 번역 서비스 이용 시 주의사항:**
> - `SiliconFlowFree`, OpenAI, DeepL, Gemini 등 클라우드 번역 서비스는 PDF 추출 텍스트를 인터넷으로 전송합니다. 기밀 문서는 로컬 엔진(예: Ollama)을 사용하세요.
> - `SiliconFlowFree` 등 무료 서비스는 외부 제공자의 호출 제한·장애 영향을 받을 수 있으며 무제한 이용이나 대용량 PDF 완료는 보장되지 않습니다.

### 한국어 단독 PDF vs 영한 대조 PDF
- **한국어 단독 PDF (`*.mono.pdf`):** 수식·그림·레이아웃을 유지한 채 원문을 한국어 번역문으로 교체한 읽기용 파일.
- **영한 대조 PDF (`*.dual.pdf`):** 원문과 번역문을 함께 배치해 수식·전문 용어를 대조하기 좋은 파일.

## 사용자 설정 및 데이터 경로

| 항목 | 기본 경로 |
|---|---|
| 앱 및 런타임 설치 폴더 | `%LOCALAPPDATA%\PDFMathTranslate-Desktop` |
| v2 앱 바이너리 및 PDF.js 뷰어 | `%LOCALAPPDATA%\PDFMathTranslate-Desktop\app\2.0.0\` |
| 앱 전용 `.NET 10` 런타임 | `%LOCALAPPDATA%\PDFMathTranslate-Desktop\dotnet\` |
| 버전별 번역 엔진 | `%LOCALAPPDATA%\PDFMathTranslate-Desktop\runtime\versions\<tag>\pdf2zh\` |
| v2 사용자 데이터 (`settings.json`, `secrets.dat`, `jobs.db`, `glossaries\`, `logs\`, `WebView2Viewer\`) | `%LOCALAPPDATA%\PDFMathTranslate-Desktop\userdata\` |
| 업데이터·유지보수 로그 | `%LOCALAPPDATA%\PDFMathTranslate-Desktop\logs\` |
| 레거시 WebUI 프로필 (선택 실행 시) | `%LOCALAPPDATA%\PDFMathTranslate-Desktop\WebView2\` |
| 원본 `pdf2zh` 레거시 설정 (v2에서 읽기 전용) | `%USERPROFILE%\.config\pdf2zh\config.v3.toml` |

## 업데이트, 유지보수 및 제거

- **앱/엔진 업데이트 및 복구:** 앱 내 **업데이트·유지보수** / **번역 엔진** 화면 또는 [docs/APP_UPDATES.md](docs/APP_UPDATES.md), [docs/ENGINE_UPDATES.md](docs/ENGINE_UPDATES.md)를 참고하세요.
- **복구·저장공간·진단·안전 제거(3모드):** 앱 내 **업데이트·유지보수 → 유지보수 · 저장공간 · 진단**, Windows 설정 → **설치된 앱**, 또는 `PDFMathTranslate-Updater.exe --maintenance`에서 실행할 수 있습니다([docs/MAINTENANCE.md](docs/MAINTENANCE.md)).

## 검증 현황 및 알려진 제한 사항 (v2.0.0)

- **검증 완료:**
  - Windows x64 빌드(경고 0 / 오류 0), 버전 일치, `MIG-02` 패키지 규칙(비압축 `23.47 MB` / 100 MB 한도), GitHub Actions CI 통과.
  - 자동화 스위트: `.NET` xUnit **229/229**, Python 브리지 **12/12**, 레거시 7종(`LEG-01`~`06` + `HkcuGuard`), 무콘솔 검증(`RE-06`).
  - 사용자 프로필 격리 실엔진 통합(`IT-BR-02`~`09`, `RE-01`, `RE-04` 잘못된 키, `RE-05` 업데이트·롤백 후 `userdata` 보존) 및 호스트 `config.v3.toml` 해시 불변 확인.
  - 성능 목표 충족: 1,000p 첫 페이지 `206 ms`(`PT-01`), 페이지 이동 `184.4 ms`(`PT-02`), 비교 모드 메모리 `479.9 MB`(`PT-03`), 콜드 스타트 평균 `2,264.7 ms` / 최대 `2,789 ms`(`PT-04`).
  - 최종 패키지 격리 실증(`UI-10`, `MIG-05` `v1.3.0` 복구 + `LEG-07` 실번역) 및 Windows Sandbox 마이그레이션(`MIG-01/03/05/07`).
- **부분 충족 / 미검증 항목:**
  - **`UI-12` (다국어 부분 충족):** `Strings.{ko,en}.resx` 키 100% 일치 및 좌측 내비게이션 9개 항목 실시간 한/영 전환은 완료되었으나, 하위 페이지 내부 정적 텍스트(라벨·설명·버튼)는 `v2.0.0`에서 한국어 기본으로 유지되며 후속 마이너 버전에서 영문 전체로 확장 예정입니다.
  - **`RE-02` (300~500페이지 대용량 실번역):** 무료 외부 API 제한 및 소요 시간상 미실행.
  - **`RE-03` (60분 이상 장시간 UI 소크 테스트):** 장시간 실측 미실행.
  - **RC 사전 검증 (`MIG-01` 최종 패키지 재시험, `RE-07` 클린 Windows Sandbox `Setup.exe` 최초 설치·번역, `RE-08` 실 GitHub 테스트 저장소 경유 실패 롤백):** 정식 `v2.0.0` 배포 전 RC 단계에서 검증 예정.

## 소스코드 빌드 방법

요구 환경: Windows x64, `.NET 10 SDK`(`global.json` 기준), `.NET Framework 4.8` 타겟팅 팩, PowerShell 5.1+ 또는 PowerShell 7+, Python 3.13(브리지 단위 테스트용).

```powershell
# 1. 전체 빌드 (net48 도구 + net10 WPF 앱 + PDF.js 복원)
.\scripts\Build.ps1

# 2. 자동화 테스트 실행 (.NET xUnit + Python 브리지 + 레거시 스위트)
dotnet test PDFMathTranslate-Desktop.sln -c Release --no-build --filter "Category!=RealEngine"
python -I -X utf8 -B -m unittest discover -s tests/Bridge.Tests -v
.\tests\legacy\Run-AppUpdateTests.ps1

# 3. 배포용 ZIP, Setup.exe, SHA-256 체크섬 생성 (dist\ 폴더)
.\scripts\Package.ps1
```

## 라이선스 및 원본 프로젝트 출처

- **PDFMathTranslate Desktop**은 **GNU Affero General Public License v3.0 (AGPL-3.0)** 라이선스로 배포됩니다([LICENSE](LICENSE)).
- 모든 번들·다운로드 제3자 구성 요소와 라이선스는 [THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md)에 정리되어 있습니다.
- **원본 프로젝트 출처:**
  - [PDFMathTranslate-next](https://github.com/PDFMathTranslate-next/PDFMathTranslate-next) (AGPL-3.0)
  - [BabelDOC](https://github.com/funstory-ai/BabelDOC) (AGPL-3.0)
  - [PDF.js](https://github.com/mozilla/pdf.js) (Apache-2.0)
  - [WPF UI](https://github.com/lepoco/wpfui) (MIT) 및 [Microsoft Edge WebView2 SDK](https://www.nuget.org/packages/Microsoft.Web.WebView2) (BSD-3-Clause)
