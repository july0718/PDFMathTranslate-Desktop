# PDFMathTranslate Desktop

[English Documentation (README.md)](README.md)

> **비공식 프로젝트 고지:** **PDFMathTranslate Desktop**은 [PDFMathTranslate-next](https://github.com/PDFMathTranslate-next/PDFMathTranslate-next) 및 [BabelDOC](https://github.com/funstory-ai/BabelDOC)의 **비공식** Windows 데스크톱 클라이언트입니다. 원본 프로젝트 개발팀과 제휴하거나 공식적으로 지원하는 프로젝트가 아니며, 원본 번역 엔진과 WebUI의 소스코드를 수정하거나 재개발하지 않고 그대로 실행합니다.

---

## 프로젝트 소개

PDFMathTranslate Desktop은 터미널 실행과 웹 브라우저 접속이 필요했던 `pdf2zh` WebUI를 Windows에서 일반 데스크톱 프로그램처럼 간편하게 사용할 수 있도록 만든 WinForms + Microsoft Edge WebView2 클라이언트입니다. 바탕화면이나 시작 메뉴 아이콘으로 바로 실행할 수 있으며, 백엔드 서버 자동 실행/종료, 트레이 숨김 보호, 자동 다운로드 설치를 지원합니다.

## 주요 기능

- **WebView2 독립 데스크톱 앱 창:** 별도 브라우저 탭이나 검은 터미널 창 없이 독립된 Windows 창에서 공식 PDFMathTranslate WebUI를 바로 사용합니다.
- **백엔드 서버 자동 실행 및 준비 대기:** `pdf2zh.exe --gui --server-port 7860`을 숨김 모드로 자동 실행하고 서버가 응답할 때까지 대기합니다.
- **안전한 프로세스 소유권 관리:** 익명 Windows Job Object를 사용하여 **이 앱이 직접 시작한 서버 프로세스 트리만** 종료합니다. 이미 별도로 실행 중인 `pdf2zh` 서버가 있다면 재사용하고 앱 종료 시 그대로 유지하며, 7860 포트의 다른 프로그램은 절대 종료하지 않습니다.
- **중복 실행 방지:** 이미 실행 중일 때 바로가기를 다시 누르면 새 창을 띄우지 않고 기존 창을 복원합니다.
- **번역 중 종료 보호:** 창 우측 상단의 `X` 버튼을 누르면 앱이 종료되지 않고 시스템 트레이로 숨겨져 진행 중인 번역과 다운로드가 유지됩니다. 완전 종료(`앱 -> 앱 종료…` 또는 `Ctrl+Shift+Q`, 트레이 메뉴) 시에는 **아니오(No)**가 기본값인 확인 창이 표시됩니다.
- **파일 업로드 및 다운로드:** WebView2 기본 파일 선택기와 Windows `다운로드` 폴더 저장을 그대로 지원하며, 상단 메뉴의 **다운로드 목록**에서 바로 확인할 수 있습니다.
- **오류 로그 자동 저장:** 앱 세션 로그(`desktop-*.log`)와 서버 로그(`server-*.log`)를 자동 기록합니다.
- **번역 엔진 버전 관리 및 롤백 (v1.1.0):** 데스크톱 앱 버전, 설치된 엔진, 권장 안정 버전(`v2.10.2 / BabelDOC v0.7.1`), 최신 정식 버전을 독립적으로 관리합니다. 백그라운드(24시간 캐시) 및 수동 업데이트 확인을 지원하며, 사용자 승인 없이 엔진을 교체하지 않습니다. SHA-256 검증, 격리 포트 사전 실행 검증, 자동·수동 롤백을 제공합니다.
- **단일 Setup.exe 설치 마법사 및 통합 유지보수 관리자 (v1.3.0):** 신규 사용자는 **`PDFMathTranslate-Desktop-Setup-v1.3.0-win64.exe`** 하나만 실행하여 8단계 마법사로 간편하게 설치할 수 있습니다(관리자 권한 불필요). 설치 후에는 앱 메뉴, Windows 설정 ‘설치된 앱’, 또는 `PDFMathTranslate-Updater.exe --maintenance`에서 업데이트·복구·저장공간 관리·상태 진단·안전 제거(3가지 옵션)를 통합 관리합니다.
- **데스크톱 앱 자체 업데이트 및 롤백 (v1.2.0):** **도움말 → 데스크톱 앱 업데이트 확인**에서 최신 버전을 확인하고 사용자 승인 후 다운로드, SHA-256 무결성 검증, 기존 앱 백업, 독립 실행기(`PDFMathTranslate-Updater.exe`)를 통한 안전한 파일 교체, 재실행 핸드셰이크 검증, 실패 시 자동 롤백까지 수행합니다. 기존 번역 엔진·설정·결과물은 그대로 보존됩니다.
- **간편 설치 프로그램:** 관리자 권한 없이 `%LOCALAPPDATA%`에 설치되며, 권장 안정/최신/특정 버전 선택, 기존 로컬 원본 재사용, 기존 v1.0.0/v1.1.0 설치본 안전 마이그레이션, WebView2 Runtime 감지를 지원합니다.

## 지원 운영체제 및 시스템 요구사항

- **지원 OS:** Windows 10 (64비트 / x64), Windows 11 (64비트 / x64)
- **필수 런타임:**
  - .NET Framework 4.6.2 이상 (Windows 10/11 기본 내장)
  - [Microsoft Edge WebView2 Runtime](https://developer.microsoft.com/en-us/microsoft-edge/webview2/) (Windows 11 및 최신 Windows 10 기본 포함)
  - Microsoft Visual C++ 재배포 가능 패키지 2015–2022 (x64) — 원본 엔진 실행에 필요 ([Microsoft 공식 다운로드](https://aka.ms/vs/17/release/vc_redist.x64.exe))
- **여유 저장 공간:** 약 1.5 GB 이상 (공식 `with-assets` 배포본 다운로드, 압축 해제, 폰트 및 레이아웃 모델 포함)
- **호환 원본 번역 엔진:** `PDFMathTranslate-next v2.10.2` / `BabelDOC v0.7.1` (`pdf2zh-v2.10.2-BabelDOC-v0.7.1-with-assets-win64.zip`)

## 다운로드 및 설치 방법

### 방법 A: 단일 Setup.exe 설치 마법사 (신규 사용자 권장)
1. [Releases](../../releases) 페이지에서 **`PDFMathTranslate-Desktop-Setup-v1.3.0-win64.exe`**를 다운로드합니다(선택적으로 `.sha256` 파일로 무결성 확인).
2. 더블클릭하여 8단계 설치 마법사를 따라 설치합니다(관리자 권한 불필요).
   *(참고: Authenticode 코드 서명이 없는 오픈소스 배포본이므로 최초 실행 시 Windows SmartScreen 경고가 표시될 수 있습니다.)*

### 방법 B: ZIP 수동 설치 (앱 자체 업데이트 호환용)
1. [Releases](../../releases) 페이지에서 `PDFMathTranslate-Desktop-v1.3.0-win64.zip`을 다운로드합니다.
2. 다운로드한 ZIP 파일의 **전체 내용**을 임시 폴더에 압축 해제합니다.
3. **`Install.cmd`**를 더블클릭하여 실행합니다. (관리자 권한 불필요)
4. 권장 안정 버전(기본), 공식 최신 정식 버전, 특정 버전 태그, 기존 원본 재사용 또는 로컬 ZIP 중 원하는 방식을 선택해 설치합니다.
5. 설치 완료 후 바탕화면 또는 시작 메뉴의 **PDFMathTranslate Desktop** 아이콘으로 실행합니다.

### 자동 다운로드 방식 (처음 설치하는 사용자 권장)

PC에 기존 `pdf2zh` 원본 파일이 없는 경우:
- `Install.cmd`가 공식 [PDFMathTranslate-next GitHub Release (v2.10.2)](https://github.com/PDFMathTranslate-next/PDFMathTranslate-next/releases/tag/v2.10.2)에서 `pdf2zh-v2.10.2-BabelDOC-v0.7.1-with-assets-win64.zip`(약 579 MB)을 자동으로 다운로드할지 확인합니다.
- `Enter`(또는 `D`)를 입력하면 진행률을 표시하며 다운로드하고, 공식 **SHA-256** 해시로 무결성을 검증한 뒤 `%LOCALAPPDATA%\PDFMathTranslate-Desktop`에 안전하게 설치하고 임시 파일을 정리합니다.
- PowerShell 비대화형 자동 설치:
  ```powershell
  .\Install.ps1 -AutoDownload -NonInteractive
  ```

### 기존 원본 배포본 재사용 방법

이미 `pdf2zh-v2.10.2-BabelDOC-v0.7.1-with-assets-win64` 폴더 또는 `.zip` 파일을 가지고 있다면 다시 다운로드하지 않고 바로 재사용할 수 있습니다.
- 설치 프로그램은 다음 위치를 자동으로 탐색합니다:
  1. `Install.ps1`과 같은 폴더
  2. 바탕화면의 `pdf2zh-v2.10.2-BabelDOC-v0.7.1-with-assets-win64\pdf2zh\pdf2zh.exe`
  3. `다운로드` 폴더의 `pdf2zh-v2.10.2-BabelDOC-v0.7.1-with-assets-win64` 폴더 또는 `.zip`
- 다른 경로에 있는 경우 설치 프롬프트에서 `B`(직접 파일 선택)를 고르거나 PowerShell에서 경로를 지정할 수 있습니다:
  ```powershell
  .\Install.ps1 -SourcePath "C:\경로\pdf2zh-v2.10.2-BabelDOC-v0.7.1-with-assets-win64.zip"
  ```

자세한 설치 옵션은 [docs/INSTALL.md](docs/INSTALL.md)를 참고하세요.

## 번역 엔진 설정 및 SiliconFlowFree 사용 방법

### 번역 엔진 설정
- 앱을 실행한 뒤 WebUI의 **Service** 항목에서 원하는 번역 서비스(`SiliconFlowFree`, `OpenAI`, `DeepL`, `Google`, `Ollama` 등)를 선택합니다.
- WebUI에서 변경한 설정과 API 키는 `pdf2zh` 표준 설정 파일(`%USERPROFILE%\.config\pdf2zh\config.v3.toml`)에 저장되며 앱을 재실행해도 유지됩니다.

### SiliconFlowFree 사용 방법
- WebUI에서 번역 서비스로 **`SiliconFlowFree`**를 선택하고, 원본 언어(`English`)와 대상 언어(`Korean`)를 지정한 뒤 PDF 파일을 업로드하여 번역합니다.
- 별도의 API 키 입력 없이 사용할 수 있습니다.

> **외부 번역 서비스 이용 시 주의사항:**
> - `SiliconFlowFree`, OpenAI, DeepL 등 외부 클라우드 번역 서비스를 사용하면 PDF에서 추출된 텍스트가 인터넷을 통해 해당 외부 서비스로 전송됩니다. 기밀 문서나 외부 전송이 금지된 문서는 로컬 번역 엔진(예: Ollama)을 사용하거나 업로드하지 마세요.
> - `SiliconFlowFree`와 같은 무료 번역 서비스는 외부 제공자의 정책에 따라 호출 횟수 제한(Rate Limit), 동시 처리 제한 또는 일시적 장애가 발생할 수 있습니다. **무료 서비스의 무제한 이용이나 대용량 PDF 번역 성공은 보장되지 않습니다.**

### 한국어 단독 PDF vs 영한 대조 PDF

PDF 번역을 완료하면 두 가지 결과 PDF가 생성됩니다:
- **한국어 단독 PDF (`*.mono.pdf`):** 원문 텍스트를 한국어 번역문으로 교체하고 수식·그림·레이아웃을 유지한 파일입니다. 깔끔하게 한국어로 읽기 좋습니다.
- **영한 대조 PDF (`*.dual.pdf`):** 원문(영어)과 번역문(한국어)을 함께 배치하여 원문 표현, 전문 용어, 수식을 대조하며 읽기 좋습니다.

완료된 파일은 WebUI에서 클릭하여 Windows `다운로드` 폴더로 바로 저장할 수 있으며, 상단 메뉴의 **앱 -> 다운로드 목록**에서 확인할 수 있습니다.

## 사용자 설정 및 로그 경로

| 항목 | 기본 경로 |
|---|---|
| 앱 및 번역 엔진 설치 폴더 | `%LOCALAPPDATA%\PDFMathTranslate-Desktop` |
| 앱 및 서버 로그 폴더 | `%LOCALAPPDATA%\PDFMathTranslate-Desktop\logs\` |
| WebView2 프로필 데이터 | `%LOCALAPPDATA%\PDFMathTranslate-Desktop\WebView2\` |
| `pdf2zh` 사용자 설정 파일 | `%USERPROFILE%\.config\pdf2zh\config.v3.toml` |
| 번역 캐시 | `%USERPROFILE%\.cache\babeldoc` 및 `%USERPROFILE%\.config\pdf2zh` |

앱 상단 메뉴 **앱 -> 로그 폴더 열기**를 누르면 로그 폴더가 바로 열립니다.

## 업데이트, 유지보수 및 제거

- **통합 유지보수 관리자 (v1.3.0+):** 앱 메뉴 **파일 → 설치 및 유지보수 관리자…** 또는 Windows 설정 → **설치된 앱** → **PDFMathTranslate Desktop (Unofficial)**에서 업데이트·복구·저장공간 관리·상태 진단·안전 제거를 수행할 수 있습니다. 자세한 내용은 [docs/MAINTENANCE.md](docs/MAINTENANCE.md)를 참고하세요.
- **기존 v1.2.0 사용자:** 앱 내 **도움말 → 데스크톱 앱 업데이트 확인**에서 v1.3.0으로 바로 자체 업데이트할 수 있습니다.
- **기존 v1.0.0 / v1.1.0 사용자:** 앱을 종료한 뒤 `Setup.exe` 또는 `Install.cmd` (`-Upgrade`)를 실행하면 기존 엔진·번역 결과물·로그·WebView2 프로필·`config.v3.toml`을 보존한 채 업그레이드됩니다.

## 삭제 방법

1. **PDFMathTranslate Desktop**을 완전히 종료합니다(**앱 -> 앱 종료…**).
2. 설치 폴더를 삭제합니다: `%LOCALAPPDATA%\PDFMathTranslate-Desktop`
3. 바탕화면(`PDFMathTranslate Desktop.lnk`)과 시작 메뉴(`%APPDATA%\Microsoft\Windows\Start Menu\Programs\PDFMathTranslate Desktop.lnk`)의 바로가기를 삭제합니다.
4. *(선택)* 사용자 설정과 캐시까지 모두 삭제하려면 `%USERPROFILE%\.config\pdf2zh` 및 `%USERPROFILE%\.cache\babeldoc` 폴더를 삭제합니다.

## 오류 해결 방법

- **"Microsoft Edge WebView2 Runtime이 필요합니다"**: [Microsoft 공식 WebView2 Runtime](https://go.microsoft.com/fwlink/p/?LinkId=2124703)을 설치한 뒤 앱 메뉴에서 **다시 연결**을 누릅니다.
- **번역 서버가 시작 중 바로 종료됨**:
  - **앱 -> 로그 폴더 열기**에서 최신 `server-*.log`를 확인합니다.
  - Microsoft Visual C++ 2015–2022 x64 재배포 패키지([vc_redist.x64.exe](https://aka.ms/vs/17/release/vc_redist.x64.exe))를 설치합니다.
- **7860 포트가 이미 사용 중임**: 7860 포트를 사용하는 다른 프로그램을 종료한 뒤 **앱 -> 다시 연결**을 누릅니다.
- **설치 중 다운로드 실패**: 네트워크/프록시 상태를 확인하거나 [공식 릴리스 페이지](https://github.com/PDFMathTranslate-next/PDFMathTranslate-next/releases/tag/v2.10.2)에서 `pdf2zh-v2.10.2-BabelDOC-v0.7.1-with-assets-win64.zip`을 직접 다운로드한 뒤 `Install.cmd`의 파일 선택(`B`) 또는 `-SourcePath`로 수동 설치합니다.
- **최초 실행이 오래 걸림**: 첫 실행 시 오프라인 에셋과 문서 레이아웃 모델을 초기화하므로 30초~2분 정도 소요될 수 있습니다. 이후 실행부터는 빠르게 열립니다.

## 검증 현황 및 미검증 항목

- **v1.2.0 검증 완료 (자동·모의 통합 테스트):**
  - Windows x64 빌드(`PDFMathTranslate-Desktop.exe` + `PDFMathTranslate-Updater.exe`), 버전 단일 기준 일치 검증 및 패키징.
  - 4종 격리 자동 테스트 스위트(`Run-BackendTests.ps1`, `Run-EngineManagerTests.ps1`, `Run-AppUpdateTests.ps1`, `Test-Installer.ps1`): SemVer 비교, Draft/Pre-release 및 `Source code` 제외, `.sha256` 검증, API 제한/오프라인, 다운로드 취소, 경로 탈출 차단, 동시성 잠금, 모의 `v1.2.0 → v1.2.1` 자체 업데이트·핸드셰이크·Updater 자체 교체, 손상 `v1.2.2` 자동 롤백, 수동 롤백, 중단 트랜잭션 크래시 복구, `v1.0.0 → v1.2.0` 및 `v1.1.0 → v1.2.0` 마이그레이션.
- **v1.2.0 미검증 항목:**
  - WebView2 Runtime 및 VC++ 재배포 패키지가 없는 완전 신규(클린) Windows 10/11 PC/VM 최초 설치 테스트.
  - 향후 실제 공개될 `v1.2.0` 이후 후속 GitHub Release에 대한 실서버 엔드투엔드 자체 업데이트(로컬 모의 GitHub API 및 모의 `v1.2.1` 패키지로 검증 완료).
  - 향후 `v2.10.2` 이후 실제 공개될 신규 `PDFMathTranslate-next` 정식 릴리스에 대한 실서버 엔진 업데이트.

## 소스코드 빌드 방법

요구 환경: Windows x64, .NET Framework 4.x(`csc.exe`, Windows 기본 포함), PowerShell 5.1 이상.

```powershell
# 1. 실행 파일 빌드 (Microsoft.Web.WebView2 NuGet 패키지 자동 확보)
.\scripts\Build.ps1

# 2. 격리된 자동 테스트 실행 (기존 설치에 영향 없음)
.\tests\Run-BackendTests.ps1
.\tests\Test-Installer.ps1

# 3. 배포용 ZIP 및 SHA-256 체크섬 생성 (dist\ 폴더)
.\scripts\Package.ps1
```

## 라이선스 및 원본 프로젝트 출처

- **PDFMathTranslate Desktop**은 **GNU Affero General Public License v3.0 (AGPL-3.0)** 라이선스로 배포됩니다. 자세한 내용은 [LICENSE](LICENSE)를 참고하세요.
- 제3자 구성 요소 및 라이선스 고지는 [THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md)에 정리되어 있습니다.
- **원본 프로젝트 출처:**
  - [PDFMathTranslate-next](https://github.com/PDFMathTranslate-next/PDFMathTranslate-next) (AGPL-3.0)
  - [BabelDOC](https://github.com/funstory-ai/BabelDOC) (AGPL-3.0)
  - [Microsoft Edge WebView2 SDK](https://www.nuget.org/packages/Microsoft.Web.WebView2) (BSD-3-Clause)
