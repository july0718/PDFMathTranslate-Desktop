# Phase 7a 검증 결과 (예비 — MIG-01 Windows Sandbox 실행 직전)

- 작성일: 2026-12-06
- 대상 브랜치: `develop/v2.0.0` (원격 `main`, 태그, 정식 Release 무변경)
- 현재 상태: **구현 커밋 1~5 및 자체 빌드 격리 검증 완료 / 실제 v1.3.0 Windows Sandbox MIG-01·05·07 실행 대기**

---

## 1. 구현 커밋 요약 (Phase 7a 1~5단계)

| 단계 | 커밋 | 주요 변경 내용 |
|------|------|----------------|
| Commit 1 | `aefac19` | `VERSION=2.0.0`, `engine-manifest.json` v2 (`appPackage`, `dotnetRuntime` 10.0.15 SHA-512), `PackageManifest.cs` (`UT-PKG-01`), `scripts/Test-PackageRules.ps1` (`MIG-02`), `scripts/Package.ps1` v2 앱 패키징(`app\2.0.0\`) + `app-files.json`, `SetupApp.cs`/`AppUpdateTests.cs` HKCU 격리 버그 수정 |
| Commit 2 | `581bde8` | `src/Lifecycle/Runtime/RuntimeManager.cs` (Microsoft 공식 도메인 화이트리스트 + SHA-512 선검증 + 원자적 배치 + 재사용 + 오프라인 지원), `EngineManager`/`MaintenanceCore`에 `ActivityRegistry.EnsureIdle` 연동, `IT-RT-01` 테스트 |
| Commit 3 | `1633ac6` | 레거시 v1.3.0 WinForms WebView2 셸 제거 및 경량 `net48` 런처 스텁 `src/Launcher/LauncherProgram.cs` (R-2 런타임 사전 검사·복구 UI·중단 트랜잭션 자동 `--recover` 위임), WPF App `--verify-update` 핸드셰이크, `LauncherStubTests` + `ActivityRegistry.EnsureIdle` net10 abandoned mutex 안정화 |
| Commit 4 | `2536553` | `UpdateCoordinator` format 3 영수증 및 D-04 `File.Replace` 원자적 교체, `src/Updater/MigrationTransaction.cs`, `UpdaterProgram.cs` v2 마이그레이션 트랜잭션(`Preparing` → `Replacing` → `Verifying` → `Committed` / 자동·수동 롤백·`--provision-runtime`·`--recover`), 격리 `IT-LC-02` 및 자체 빌드 `MIG-03`/`04`/`06` 테스트 |
| Commit 5 | (본 커밋) | `EngineManager` D-02(`CleanupOldVersions` 시 `pdf2zh_files`를 `userdata\legacy-results\<ver>\`로 사전 이관) 및 D-04(`WriteActiveEngineState` 원자 교체), `MaintenanceCore` v2 디렉터리 인식(`app\`, `dotnet\`, `userdata\`), `Install.ps1`/`SetupApp.cs` v2 및 런타임 프로비저닝 대응, Windows Sandbox `.wsb` 자동화 스크립트(`scripts/Mig01-Sandbox.template.wsb`, `scripts/Run-Mig01-Sandbox.ps1`, `scripts/Prepare-Mig01-Sandbox.ps1`) |

---

## 2. 테스트 실행 결과

### 2.1 자동화 스위트 (Release 빌드: 경고 0, 오류 0)

| 스위트 | 결과 | 비고 |
|--------|------|------|
| `PDFMathTranslate.Core.Tests` (`net10.0`) | **64/64 PASS** | |
| `PDFMathTranslate.App.Tests` (`net10.0`) | **18/18 PASS** | |
| `PDFMathTranslate.Infrastructure.Tests` (`net10.0`) | **43/43 PASS** | |
| `PDFMathTranslate.Lifecycle.Tests` (`net10.0`) | **37/37 PASS** | `UT-PKG-01`, `IT-RT-01`, Launcher 스텁, `IT-LC-02`, 자체 빌드 `MIG-03/04/06`, `D-02`, v2 제거 포함 |
| `PDFMathTranslate.Lifecycle.Tests` (`net48`) | **37/37 PASS** | 위 동일 항목 `net48` 교차 검증 |
| **xUnit 합계 (`Category!=RealEngine`)** | **199/199 PASS** | |
| Python `Bridge.Tests` (`unittest`) | **12/12 PASS** | 페이크 엔진 프로토콜 검증 |
| `LEG-01` (`Run-BackendTests.ps1`) | **PASS** | 격리 포트 `39641` |
| `LEG-02` (`Run-EngineManagerTests.ps1`) | **PASS** | |
| `LEG-03` (`Run-AppUpdateTests.ps1`) | **PASS** | `--skip-registry` 격리 적용 |
| `LEG-04` (`Run-MaintenanceTests.ps1`) | **PASS** | |
| `LEG-05` (`Test-Installer.ps1`, `Test-Setup.ps1`) | **PASS** | `--reg-subkey` 격리 검증 |
| `LEG-06` (`Test-NoConsoleWindows.ps1`) | **PASS** | 콘솔 창 팝업 0건 |

### 2.2 Phase 7a 항목별 검증 매트릭스

| 테스트 ID | 범위 | 결과 | 근거 / 비고 |
|-----------|------|------|-------------|
| `UT-PKG-01` | `app-files.json` 생성·SHA-256 변조·누락·예기치 않은 추가 파일·경로 탈출 차단 | **PASS** | `PackageManifestTests` (`net48` + `net10.0-windows`) |
| `MIG-02` | 패키징 정적 규칙 (`UnsafeZipRegex`, 필수 루트 파일, 100 MB 비압축 한도, `FileVersion`, `app-files.json`) | **PASS** | `scripts/Test-PackageRules.ps1`: `files=475`, 압축 **8.96 MB**, 비압축 **23.36 MB** (경고 90 MB / 실패 100 MB 한도 대비 여유 충분) |
| `IT-RT-01` | .NET 10.0.15 런타임 다운로드·SHA-512 검증·원자 배치·재사용·손상 ZIP 차단·비허용 도메인 차단·오프라인 폴더 | **PASS** | `RuntimeManagerTests`: 로컬 `HttpListener`로 `.devenv\downloads\`의 공식 ZIP 2종(외부 네트워크 0회) 서빙 및 검증 완료 |
| `IT-LC-02` | v2.0.0 → v2.0.1 로컬 HTTP 업데이트 및 v2.0.0 수동 롤백 (`--reg-subkey` 격리 + 호스트 HKCU 전후 불변) | **PASS** | `UpdaterMigrationTests.IT_LC_02_*` (`net48` + `net10.0-windows`) |
| `MIG-03` (자체 빌드) | `Preparing` 단계 런타임 다운로드 실패 시 v1.3.0 루트 파일 0건 변경 | **PASS** | `UpdaterMigrationTests.MIG_03_SelfBuilt_*` (실제 v1.3.0 오프라인 확인은 Sandbox에서 재검증 예정) |
| `MIG-04` (자체 빌드) | v1.3.0 → v2.0.0 핸드셰이크 실패 시 자동 롤백(`v1.3.0` 복구 + `dotnet\`·`app\2.0.0\` 보존) | **PASS** | `UpdaterMigrationTests.MIG_04_SelfBuilt_*` |
| `MIG-06` (자체 빌드) | `Replacing` 중단 상태 → `Updater --recover` 및 Launcher 자동 복구 | **PASS** | `UpdaterMigrationTests.MIG_06_SelfBuilt_*`, `LauncherStubTests` |
| `D-02` / `D-04` | 구 엔진 정리 시 `pdf2zh_files` → `userdata\legacy-results\<ver>\` 이관 / `File.Replace` 원자 교체 | **PASS** | `MaintenanceV2Tests.D02_*`, `UpdateCoordinator.ReplaceFileWithRetry` |
| **`MIG-01`** | **실제 공개 `v1.3.0` → 테스트 저장소 `v2.0.0-migtest.1` 업그레이드** | **대기 중** | Windows Sandbox 활성화 및 `july0718/PDFMathTranslate-Desktop-MigrationTest` 생성 후 `.wsb`로 실행 |
| **`MIG-05`** | **실제 `v2.0.0` → `v1.3.0` 수동 롤백** | **대기 중** | 위 Windows Sandbox `Run-Mig01-Sandbox.ps1`에서 연속 실행 |
| **`MIG-07`** | **롤백 후 `v1.3.0` → `v2.0.0` 재업그레이드(`dotnet\` 재사용)** | **대기 중** | 위 Windows Sandbox `Run-Mig01-Sandbox.ps1`에서 연속 실행 |

---

## 3. 보안·호환성 조건 준수 기록 (조건 A~E)

### 조건 C: `VERSION=2.0.0` 변경이 운영 `v1.3.0` 사용자에게 영향을 주지 않는 근거
- 운영 `v1.3.0`의 `AppUpdateManager.CheckForUpdates` (`src/Lifecycle/Update/AppUpdateManager.cs:197-222`)는 GitHub API `GET /repos/july0718/PDFMathTranslate-Desktop/releases?per_page=10`만 조회하며, **`draft == false && prerelease == false`인 정식 GitHub Release**의 자산(`PDFMathTranslate-Desktop-v*-win64.zip`)만 후보로 채택한다.
- `VERSION`과 `engine-manifest.json`의 `2.0.0` 상향은 `develop/v2.0.0` 브랜치 커밋에만 존재하며, `.github/workflows/release.yml`의 `Publish GitHub Release` 단계는 `refs/tags/v*` 태그 푸시에서만 실행되고 브랜치 푸시에서는 건너뛴다(`skipped`).
- 따라서 `main` 브랜치, 태그, 운영 저장소의 GitHub Releases를 변경하지 않는 한 운영 `v1.3.0` 설치본에는 어떠한 영향도 없다.

### 조건 D: `RuntimeManager` 허용 도메인 및 고정 SHA-512 목록
- 허용 다운로드 도메인 (HTTPS 전용, `src/Lifecycle/Runtime/RuntimeManager.cs` `AllowedRuntimeHosts`):
  1. `builds.dotnet.microsoft.com`
  2. `dotnetcli.azureedge.net`
  - (`127.0.0.1` / `localhost` HTTP는 자동화 테스트에서 `allowLocalHttp == true`를 명시한 경우에만 허용되며, 프로덕션 기본값은 `false`이다.)
- 고정 `.NET 10.0.15` 공식 패키지 및 검증된 SHA-512:
  - `windowsdesktop-runtime-10.0.15-win-x64.zip` (`39,170,881` bytes)
    - URL: `https://builds.dotnet.microsoft.com/dotnet/WindowsDesktop/10.0.15/windowsdesktop-runtime-10.0.15-win-x64.zip`
    - SHA-512: `d82ee2e70f0c1ee7af3a908a944541993782aa80a3fd2b2e02a3fdf27edc81c0ad946f14a3fe34bae295f1b7a23f5d35a466239726e4457bb200de0344e077c4`
  - `dotnet-runtime-10.0.15-win-x64.zip` (`36,980,907` bytes)
    - URL: `https://builds.dotnet.microsoft.com/dotnet/Runtime/10.0.15/dotnet-runtime-10.0.15-win-x64.zip`
    - SHA-512: `06f0bedd59ae4ac722ada805a6d6bbf605bcdc790c71f59b7003878072902b5cde5dec8c40c0baa81192660d4748e9d79afdbdcb0c0ea9d6b821d0a044c4c6dd`

### 조건 E: 보호 대상 기준선 검증 및 레거시 격리 결함 발견·수정
- `%USERPROFILE%\.config\pdf2zh\config.v3.toml` SHA-256:
  - Phase 7a 시작 전: `ABD93A9F8A671C749C760795DADDA0526775FDED4312F1E39813761D3F4DACDC`
  - Commit 1~5 완료 후: `ABD93A9F8A671C749C760795DADDA0526775FDED4312F1E39813761D3F4DACDC` (**불변**)
- `%LOCALAPPDATA%\PDFMathTranslate-Desktop`:
  - 최상위 항목 수 `18`개 전 커밋 **불변** (호스트 운영 설치 무접촉).
- `HKCU\Software\Microsoft\Windows\CurrentVersion\Uninstall\PDFMathTranslate-Desktop` 격리 결함 발견 및 수정:
  - 발견 1 (`src/Setup/SetupApp.cs`): v1.3.0의 `SetupApp.cs`가 `--reg-subkey`/`--skip-registry`를 하위 `Install.ps1`에 전달하지 않아 `Test-Setup.ps1`/`Test-NoConsoleWindows.ps1` 실행 시 기본 HKCU 키에 쓰기 발생 → Commit 1에서 `-SkipRegistry`/`-RegistrySubKey` 전달로 수정.
  - 발견 2 (`tests/legacy/AppUpdateTests.cs`): v1.3.0의 `AppUpdateTests.cs`가 `Updater.exe` 호출 시 `--skip-registry`를 생략하여 `Run-AppUpdateTests.ps1` 실행 시 기본 HKCU 키에 임시 경로(`1.2.1`) 기록 → Commit 1·4에서 `--skip-registry` 추가로 수정.
  - 수정 이후 Commit 1 재검증 및 Commit 2~5 전 커밋에서 `LEG-01~06` + `IT-LC-02` 실행 전후 호스트 `HKCU\...\Uninstall\PDFMathTranslate-Desktop` **100% 불변** 확인 완료. (호스트 레지스트리는 임의로 수정하지 않고 보존.)
