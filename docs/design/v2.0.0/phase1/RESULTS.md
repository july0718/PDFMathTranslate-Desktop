# Phase 1 구현 및 검증 결과

- 실행일: 2026-12-06 · 브랜치 `develop/v2.0.0` (Phase 0 기준 커밋 `675b419`)
- 격리 개발 루트: `<repo>\.devenv\` (`.git/info/exclude` 제외, `.gitignore` 미수정, `PMT_DEV_ROOT`로 재지정 가능)
- .NET SDK: `.devenv\sdk\dotnet.exe` (`10.0.404`), `DOTNET_CLI_HOME=<Dev>\clihome`, `NUGET_PACKAGES=<Dev>\nuget`, `DOTNET_CLI_TELEMETRY_OPTOUT=1`, `DOTNET_NOLOGO=1`
- `VERSION` / `engine-manifest.json` `desktopAppVersion`: **`1.3.0` 유지** (Phase 7a 시작 시 `2.0.0`으로 상향 예정)

## 1. 커밋 이력 (`[v2 Phase 1]`)

| 순서 | 커밋 | 요약 | 검증 |
|---|---|---|---|
| Docs | `087c37b` | `[v2 Phase 1] docs: apply Phase 0 results` — 02, 08, 10, 11, 17 문서에 Phase 0 확정 사항 반영 | 문서 변경만 |
| A | `00907a8` | `[v2 Phase 1] move existing sources and legacy tests to v2 layout` — `src/*.cs` 11개·`tests/*` 13개 `git mv` 이동(소스/테스트 내용 무변경) + `Build.ps1`·`Package.ps1`·`release.yml`·`tests/legacy/*.ps1` 경로 갱신 | LEG-01~06 PASS |
| B1 | `aab5678` | `[v2 Phase 1] add solution, build props, Lifecycle multi-target, and dotnet Build.ps1` — `PDFMathTranslate-Desktop.sln`, `Directory.Build.props`, `Directory.Packages.props`, `global.json`, `.gitignore`(`bin/`, `obj/`), `JsonCompat.cs`, `Lifecycle`(`net48;net10.0-windows`, NuGet 0건), net48 csproj 3종, `Build.ps1` dotnet 전환 | `dotnet build` 0 경고/0 오류, LEG-01~06 PASS (LEG-03 35/35) |
| B2 | `2090506` | `[v2 Phase 1] add Core, Infrastructure, WPF App shell, and xUnit test projects` — `Core`(도메인·추상화 계약), `Infrastructure`(로깅·시계), `App`(WPF UI `FluentWindow` + `NavigationView` 빈 셸, DI, 설치 경로 해시 단일 인스턴스 뮤텍스), `Core.Tests`, `Lifecycle.Tests`(`UT-VER-01`) | `dotnet build` 0 경고/0 오류, `dotnet test` 12/12 PASS, 앱 전용 런타임 셸 기동 PASS, LEG-01~06 PASS |
| B3 | `018c3fc` | `[v2 Phase 1] update release.yml CI for .NET 10 SDK and unit tests` — `actions/setup-dotnet@v4`(`global.json`), `dotnet test` 단계, Release 생성 조건 강화 | `dotnet build`, `dotnet test` 12/12 PASS, LEG-01~06 PASS |

## 2. 고정 NuGet 패키지 버전 및 선정 근거 (`Directory.Packages.props`)

| 패키지 | 고정 버전 | 선정 근거 |
|---|---|---|
| `CommunityToolkit.Mvvm` | `8.4.2` | NuGet 조회 기준 최신 안정 버전(2026-12-06) |
| `WPF-UI` | `4.3.0` | NuGet 조회 기준 최신 안정 버전(Fluent/Mica, `NavigationView`) |
| `Microsoft.Extensions.Hosting` | `10.0.15` | 앱 전용 .NET 10 LTS 런타임(`10.0.15`)과 일치하는 10.x 최신 안정 서비스 릴리스(`11.0.0`은 .NET 11 계열) |
| `Microsoft.Data.Sqlite` | `10.0.15` | .NET 10 LTS 10.x 최신 안정 서비스 릴리스 |
| `System.Security.Cryptography.ProtectedData` | `10.0.15` | .NET 10 LTS 10.x 최신 안정 서비스 릴리스 |
| `Microsoft.Web.WebView2` | `1.0.3537.50` | v1.3.0 `Build.ps1` 및 13 문서(`1.0.3537.50` 이상) 기준 일치 유지. 최신 안정(`1.0.4370.26`) 상향 여부는 Phase 5 회귀 테스트와 함께 검토 |
| `Microsoft.NET.Test.Sdk` | `18.12.0` | NuGet 조회 기준 최신 안정 버전 |
| `xunit` | `2.9.3` | xUnit v2 최신 안정 버전 |
| `xunit.runner.visualstudio` | `4.0.2` | NuGet 조회 기준 최신 안정 버전(xUnit v1/v2/v3 및 .NET 4.7.2+/.NET 8+ 지원 확인) |

- **Lifecycle NuGet 금지 준수**: `src/Lifecycle/PDFMathTranslate.Lifecycle.csproj`는 `<PackageReference>` 0건(`net48`은 `System.Web.Extensions` 등 BCL만, `net10.0-windows`는 내장 `System.Text.Json`만 사용).
- **신규 프로젝트 경고 오류화 준수**: `Core`, `Infrastructure`, `App`, `Core.Tests`, `Lifecycle.Tests` 모두 `<TreatWarningsAsErrors>true</TreatWarningsAsErrors>` 적용 및 0 경고/0 오류 빌드 확인.
- **net48 동작 무변경 확인**: `JsonCompat` 및 `Lifecycle` 가드는 `#if !NET`을 사용하여 `net48`(`dotnet build`·`csc.exe` 모두)에서 기존 `JavaScriptSerializer` 및 `ServicePointManager` 경로를 그대로 실행. `LEG-03` 35/35 전수 통과로 확인.

## 3. 테스트 결과

### 3.1 필수 테스트
| 테스트 ID | 결과 | 상세 |
|---|---|---|
| `LEG-01` (`Run-BackendTests.ps1`) | **PASS** | 커밋 A, B1, B2, B3 모두 통과 (격리 포트 39641, Job Object·busy 판정) |
| `LEG-02` (`Run-EngineManagerTests.ps1`) | **PASS** | 커밋 A, B1, B2, B3 모두 통과 (19/19) |
| `LEG-03` (`Run-AppUpdateTests.ps1`) | **PASS** | 커밋 A, B1, B2, B3 모두 통과 (35/35, Updater 핸드셰이크·자동/수동 롤백·복구) |
| `LEG-04` (`Run-MaintenanceTests.ps1`) | **PASS** | 커밋 A, B1, B2, B3 모두 통과 (HKCU 등록·진단·저장공간·복구·3모드 제거) |
| `LEG-05` (`Test-Installer.ps1`, `Test-Setup.ps1`) | **PASS** | 커밋 A, B1, B2, B3 모두 통과 (`Setup.exe` 무인 설치·복구·제거·v1.2.0 호환) |
| `LEG-06` (`Test-NoConsoleWindows.ps1`) | **PASS** | 커밋 A, B1, B2, B3 모두 통과 (실 `pdf2zh.exe` 기동/종료 포함 콘솔 창 0건) |
| `UT-VER-01` (`Lifecycle.Tests`) | **PASS** | `UpdateCoordinator.CompareSemver` 8개 케이스(`v2.0.0` vs `2.0.0.0`, `v1.10.0` vs `v1.3.0` 등) + `JsonCompat` 라운드트립/예외 2개 케이스 = 10/10 통과 (`net10.0-windows`) |
| `Core.Tests` | **PASS** | `TranslationRequest.Secrets` `[JsonIgnore]` 직렬화 제외 및 `BackendCapabilities.SupportsPauseResume` 기본값 `false` 확인 = 2/2 통과 (`net10.0`) |

### 3.2 빈 WPF 셸 앱 전용 런타임 기동 확인
- 배포 명령: `dotnet publish src\App\PDFMathTranslate.App.csproj -c Release -r win-x64 --self-contained false -o .devenv\rt-test\app\1.3.0`
- 실행: `.devenv\rt-test\app\1.3.0\PDFMathTranslate.App.exe --probe-shell .devenv\work\phase1-shell-probe.txt --userdata .devenv\work\phase1-userdata`
- 결과 (`STATUS=OK`, 종료 코드 0, 콘솔 창 0건):
  - `APP_VERSION=1.3.0`
  - `FRAMEWORK=.NET 10.0.15`
  - `CORELIB=...\PDFMathTranslate-Desktop\.devenv\rt-test\dotnet\shared\Microsoft.NETCore.App\10.0.15\System.Private.CoreLib.dll`
  - `WPF=...\PDFMathTranslate-Desktop\.devenv\rt-test\dotnet\shared\Microsoft.WindowsDesktop.App\10.0.15\PresentationFramework.dll`
  - `INSTALL_ROOT=...\PDFMathTranslate-Desktop\.devenv\rt-test`
  - `MUTEX=Local\PDFMathTranslateDesktop.App.49252e574308e37f` (설치 경로 해시 기반)
  - 파일 로그 생성 확인: `.devenv\work\phase1-userdata\logs\app-20261206.log` (690 B)

### 3.3 미실행 항목
- **원격 GitHub Actions CI 실행**: 사용자 승인 전 `git push` 금지 규칙에 따라 원격 push 및 GitHub Actions 러너 실행은 미실행 상태. push 승인 후 `develop/v2.0.0`에서 CI 녹색 여부를 최종 확인한다.

## 4. `release.yml` 태그·Release 비실행 근거
- `on:` 트리거에서 `push.branches`에 `develop/v2.0.0`을 추가하여 브랜치 push 시 빌드·단위 테스트·`LEG-01~06` CI만 수행하도록 구성했다.
- `Publish GitHub Release` 단계 조건을 다음과 같이 제한했다:
  ```yaml
  if: github.event_name == 'push' && startsWith(github.ref, 'refs/tags/v') && !contains(github.ref_name, 'phase')
  ```
- 따라서 `develop/v2.0.0` 브랜치 push, PR, `workflow_dispatch`, 또는 `phase`가 포함된 어떤 참조에서도 GitHub Release가 생성되지 않으며, Phase 1에서는 어떠한 태그도 생성하지 않았다.

## 5. 보호 대상 확인
- `%USERPROFILE%\.config\pdf2zh\config.v3.toml` SHA-256: `abd93a9f8a671c749c760795dadda0526775fded4312f1e39813761d3f4dacdc` (기준값과 동일, 무변경)
- 운영 설치본 `%LOCALAPPDATA%\PDFMathTranslate-Desktop\`, HKCU 운영 레지스트리, 운영 바로가기 무변경.
- `.devenv\`는 `.git/info/exclude`로 제외되어 `git status`에 미노출(미커밋, `.gitignore` 무변경).
