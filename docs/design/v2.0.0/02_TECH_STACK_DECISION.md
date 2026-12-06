# 02. 기술 스택 검토 및 확정

## 1. 결정 요약

| 구분 | 확정 |
|---|---|
| 메인 앱 언어/UI | C# 14 / **WPF + XAML**, **MVVM** |
| 메인 앱 플랫폼 | **.NET 10 LTS** (`net10.0-windows`, x64), **framework-dependent** |
| .NET 런타임 배포 | **앱 전용(private) .NET 10.0.15 런타임**(`windowsdesktop-runtime` + `dotnet-runtime` 두 zip 모두 필요, 합계 76.2MB 다운로드 / 해제 171.4MB)을 `<installRoot>\dotnet\`에 관리 컴포넌트로 설치(관리자 권한 불필요, SHA-512 검증). `AppHostDotNetSearch=AppRelative`, `AppHostRelativeDotNet=..\..\dotnet` 확정(Phase 0 RT-01 PASS) |
| 수명주기 도구 | 루트 런처 스텁, `Updater.exe`, `Setup.exe` = **.NET Framework 4.8 유지**(WinForms, 단일 파일, 외부 DLL 없음) |
| MVVM 라이브러리 | CommunityToolkit.Mvvm (MIT) |
| UI 디자인 라이브러리 | **WPF UI (lepoco/wpfui, MIT)** — Fluent/Mica, NavigationView, ContentDialog, Snackbar |
| DI/호스팅/로깅 | Microsoft.Extensions.Hosting / DependencyInjection / Logging (MIT) + 자체 파일 로거(롤링, 마스킹) |
| 데이터 저장 | JSON(설정) + **SQLite**(작업·기록, Microsoft.Data.Sqlite, MIT) + DPAPI(비밀) |
| PDF 미리보기 | **PDF.js 6.5.438(Apache-2.0) + WebView2**(Microsoft.Web.WebView2 NuGet) |
| 백엔드 연동 | 임베디드 Python **브리지 스크립트(stdio JSON Lines)** — 03 문서 |
| 레거시 | 원본 Gradio WebUI를 WebView2 창으로 표시(기존 Backend 재사용) |
| 테스트 | xUnit + FluentAssertions(선택) + 기존 csc/PowerShell 하네스 유지, UI는 FlaUI(MIT) |
| 빌드/CI | .NET SDK 10.0.x, `dotnet build/test/publish`, GitHub Actions `windows-latest` + `actions/setup-dotnet` |
| 개발 도구 | Visual Studio 2026 Community 또는 VS Code + C# Dev Kit |

## 2. 대안 비교

점수: 5=매우 좋음, 1=나쁨. (성능·용량 수치는 일반적 특성에 근거한 추정이며 실측 아님)

| 기준 | WinForms 확장 | **WPF** | WinUI 3 | Avalonia | WPF+WebView2+React | Tauri+React | Electron | PySide6 |
|---|---|---|---|---|---|---|---|---|
| 기존 C# 재사용 | 5 | 5 | 4 | 4 | 4 | 1 | 1 | 1 |
| Windows 전용 적합성 | 5 | 5 | 5 | 3 | 5 | 3 | 3 | 3 |
| UI 디자인 자유도 | 2 | 4 | 4 | 4 | 5 | 5 | 5 | 3 |
| 개발 난이도(낮을수록 5) | 4 | 4 | 2 | 3 | 2 | 2 | 3 | 3 |
| AI 코드 생성·유지보수 | 4 | 5 | 3 | 3 | 3 | 3 | 4 | 3 |
| 성숙도 | 5 | 5 | 3 | 4 | 4 | 4 | 5 | 4 |
| 속도·메모리 | 5 | 4 | 4 | 4 | 3 | 4 | 2 | 3 |
| 배포 용량 | 5 | 4 | 3(WinAppSDK) | 3 | 3 | 4 | 1 | 1 |
| 장시간 작업 적합성 | 4 | 5 | 4 | 4 | 4 | 3 | 3 | 3 |
| PDF 뷰어 구현 | 3 | 4 | 4 | 3 | 5 | 4 | 5 | 4 |
| 기존 업데이트 체계 호환 | 5 | 4 | 2(MSIX 지향) | 4 | 4 | 1 | 1 | 1 |
| 기존 설치 관리자 호환 | 5 | 4 | 2 | 4 | 4 | 1 | 1 | 1 |
| GitHub Actions 빌드 | 5 | 5 | 4 | 5 | 4 | 4 | 4 | 4 |
| 장기 유지보수 | 3 | 5 | 3 | 4 | 3 | 3 | 3 | 3 |
| 라이선스 | MIT | MIT | MIT | MIT | MIT | MIT/Apache | MIT | **LGPL** |
| **합계** | 60 | **63** | 47 | 52 | 53 | 42 | 41 | 37 |

- WinForms 확장: 가장 쉬우나 문서 작업 프로그램 수준의 레이아웃/바인딩/테마에 한계.
- WinUI 3: 비패키지 배포가 가능하나 Windows App SDK 런타임 부트스트랩이 추가되고 생태계·디자이너 성숙도가 WPF보다 낮다.
- WPF+React: UI 자유도는 높지만 JS 빌드 체인·IPC 계층이 추가되어 원칙 14(복잡성 회피) 위반.
- Tauri/Electron/PySide6: 기존 C# 수명주기 코드를 재사용할 수 없고 업데이트·설치 체계를 다시 만들어야 한다.

**→ 기획된 WPF 방향에서 벗어날 기술적 근거 없음. WPF 확정.**

## 3. .NET 10 vs .NET Framework 4.8 (WPF 대상 프레임워크)

| 항목 | .NET 10 LTS | .NET Framework 4.8 WPF |
|---|---|---|
| 지원 기간 | 2028-11-14 (LTS, 2026-11 기준 10.0.15) | OS 수명 동안 |
| 최신 C#/라이브러리 | 완전 | 제한(System.Text.Json 등 별도 DLL) |
| 런타임 필요 | 필요(`windowsdesktop-runtime-10.0.15-win-x64.zip` 39.2MB + `dotnet-runtime-10.0.15-win-x64.zip` 37.0MB, 합계 76.2MB / 해제 171.4MB) | 불필요 |
| v1.3.0 자동 업데이트 100MB 제약 | framework-dependent면 통과(앱 트리 30~45MB 예상) / self-contained는 **초과 위험** | 통과 |
| 성능·고DPI·장기 유지 | 우수 | 정체 |

결정: **.NET 10 framework-dependent + 앱 전용 런타임 관리**. 이유: 장기 유지보수성, 라이브러리 생태계, 기획 방향 준수. 런타임 문제는 기존 "엔진 컴포넌트 관리" 패턴(다운로드+해시 검증+스테이징)을 그대로 적용해 해결한다.

**Phase 0 검증 결과 (RT-01 PASS — ADR-002 Accepted)**
1. `windowsdesktop-runtime-10.0.15-win-x64.zip`에는 `shared/Microsoft.WindowsDesktop.App`만 포함되며 `hostfxr`·`Microsoft.NETCore.App`이 없으므로 **`windowsdesktop-runtime` + `dotnet-runtime` 두 zip을 모두** `<installRoot>\dotnet\`에 해제한다(R-1).
2. `AppHostDotNetSearch=AppRelative` + `AppHostRelativeDotNet=..\..\dotnet` 설정으로 레이아웃 `<root>\app\2.0.0\` + `<root>\dotnet\`에서 시스템 전역 .NET 10 없이 정상 실행 확인(cold 1.59s / warm 1.45s). `DOTNET_ROOT_X64` 대안과 net48 Plan B는 불필요(보류).
3. apphost(`PDFMathTranslate.App.exe`)는 WinExe로 콘솔 창을 띄우지 않는다. 단 런타임 누락 시 apphost 기본 GUI 오류 대화상자가 뜨므로, net48 Launcher 스텁이 실행 전 `dotnet\host\fxr\10.*` 및 `shared\Microsoft.WindowsDesktop.App\10.*` 존재를 확인하고 누락 시 자체 복구 UI를 띄운다(R-2).

## 4. 런타임 배치 방식 비교

| 방식 | 장점 | 단점 | 판정 |
|---|---|---|---|
| Self-contained | 런타임 설치 불필요 | 앱 트리 약 150MB+ → **v1.3.0 업데이트 100MB 상한 초과**, 업데이트마다 대용량 | 기각 |
| Framework-dependent + 시스템 전역 런타임 | 표준 | 설치에 **관리자 권한(UAC)** 필요 → 사용자별 무관리자 설치 원칙 위반 | 보조(있으면 사용) |
| **Framework-dependent + 앱 전용 런타임** | 무관리자, 버전 고정, 업데이트 작음 | 런타임 보안 패치를 앱이 관리해야 함 | **채택** |

런타임 보안 패치: `engine-manifest.json`(v2 스키마 `dotnetRuntime` 섹션)에 권장 런타임 버전/URL/SHA-512를 명시하고, 앱 업데이트 확인 시 함께 갱신한다(같은 메이저 내 패치만).

## 5. 라이브러리 라이선스 (AGPL-3.0과 호환)

| 라이브러리 | 라이선스 | 용도 |
|---|---|---|
| CommunityToolkit.Mvvm | MIT | MVVM |
| WPF-UI (Wpf.Ui) | MIT | Fluent 컨트롤 |
| Microsoft.Extensions.* | MIT | DI/호스팅/로깅 추상화 |
| Microsoft.Data.Sqlite / SQLitePCLRaw / SQLite | MIT / Apache-2.0 / Public Domain | 작업·기록 DB |
| Microsoft.Web.WebView2 | BSD-3-Clause 계열(Microsoft) | PDF.js, 레거시 WebUI |
| PDF.js (mozilla/pdf.js, `pdfjs-dist` 정식 릴리스) | Apache-2.0 | PDF 뷰어 |
| xUnit / FlaUI | Apache-2.0 / MIT | 테스트 |
| .NET Runtime | MIT | 런타임 재배포 |

모두 `THIRD_PARTY_NOTICES.md`에 고지하고, 소스 배포(AGPL) 의무는 GitHub 공개 저장소로 충족한다.

## 6. 개발 환경
- Windows 11 x64, .NET SDK 10.0.4xx, Visual Studio 2026(WPF 디자이너) 또는 VS Code.
- PowerShell 7 + Windows PowerShell 5.1(기존 스크립트 호환).
- 개발/테스트 설치 경로는 반드시 격리: `%LOCALAPPDATA%\PDFMathTranslate-Desktop-Dev\` (09·11 문서).
