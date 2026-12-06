# 11. 기존 관리 기능 호환성 및 마이그레이션

> 상태(Phase 0 반영): **MIG-02(오프라인 v1.3.0 검증 규칙) PASS** — v1.3.0 검사 코드가 v2 레이아웃을 수락함을 실증했다. 단, 실제 GitHub Release 기반 **MIG-01/03은 Phase 7a 완료 게이트**로 남아 있으며(테스트 전용 저장소 생성·게시는 사용자 승인 후 진행), 완료 전까지 ADR-005는 Proposed를 유지한다.

## 1. v1.3.0 자동 업데이트 경로의 실제 제약 (소스 근거)

| # | 제약 | 위치 | v2.0.0 패키지 요구사항 |
|---|---|---|---|
| C1 | 최근 10개 릴리스 중 **draft·prerelease 제외** 첫 릴리스, 자산명 `^PDFMathTranslate-Desktop-v\d+\.\d+\.\d+.*-win64\.zip$` | `AppUpdateManager.CheckForUpdates`, `SelectDesktopWindowsAssets` | 자산명 `PDFMathTranslate-Desktop-v2.0.0-win64.zip`. 검증 기간에는 prerelease로 게시하면 v1.3.0 사용자에게 노출되지 않음 |
| C2 | SHA-256: asset `digest` 또는 `<zip>.sha256` 자산 | 동일 | `.sha256` 자산 계속 게시 |
| C3 | 다운로드 호스트 github 계열만 | `IsAllowedDownloadUrl` | GitHub Release 자산 사용 |
| C4 | 디스크 여유 `max(50MB, 3×zip)` | `DownloadAndStageUpdate` | – |
| C5 | **압축 해제 총량 ≤ 100MB**, 위험 경로 정규식(`\ : <>"|?* 제어문자`, `.`/`..` 세그먼트, `//`, 세그먼트 끝 공백/점, `CON/PRN/AUX/NUL/COM1-9/LPT1-9` 세그먼트) | `ExtractAppZipSafely` | **.NET 런타임 절대 미포함**(R-3: 포함 시 171MB로 거부 확인), 앱 트리 목표 ≤ 60MB. 빌드에 **해제 합계 90MB 경고·100MB 실패** 검사(`Test-PackageRules.ps1`) 적용(R-4) |
| C6 | 필수 파일(루트): Desktop.exe, Updater.exe, engine-manifest.json, WebView2 Core/WinForms DLL, WebView2Loader.dll, WebView2-LICENSE.txt, LICENSE | `ValidateStagedAppDirectory` | 루트에 모두 포함(WinForms DLL은 v2에서 직접 쓰지 않아도 포함) |
| C7 | `engine-manifest.json`의 `desktopAppVersion` == 2.0.0, `PDFMathTranslate-Desktop.exe` FileVersion == 2.0.0 | 동일 | 루트 런처 스텁 FileVersion `2.0.0.0`(SemVer 정규식이 4자리 허용) |
| C8 | **스테이징된 신규 `PDFMathTranslate-Updater.exe`를 우선 실행**(runner 폴더로 단일 파일 복사), 인자 `--install-root --staging-dir --target-version --from-version --parent-pid` | `LaunchUpdaterForStagedUpdate` | v2 Updater는 **net48 단일 파일**이어야 하고(외부 DLL 불가) 레거시 인자를 그대로 받아 v2 마이그레이션을 수행 |
| C9 | v1.3.0 Updater가 실행되는 경우(스테이징에 Updater 없음 등)에는 ExplicitAppFiles 11개만 복사 | `Updater.RunUpdate` | 항상 v2 Updater가 쓰이도록 패키지에 포함(C6) |
| C10 | v1.3.0 앱 시작 시 `update-state.json`이 Replacing/Verifying이면 ExplicitAppFiles(Desktop.exe 제외)를 백업에서 복원 | `RecoverInterruptedUpdateIfNeeded` | v2 Updater의 상태 기록 순서를 이 동작과 충돌하지 않게 설계(3절) |
| C11 | 업데이트 시작 전 차단 조건: UpdateLock, 다운로드 중, 연결 중, 외부 서버, `IsTranslationBusy`(대기열만) | `Desktop.CanModifyEngine` | v1.3.0 측 결함(D-03)은 수정 불가 → 릴리스 노트로 "번역을 마친 뒤 업데이트" 안내 |

→ **결론**: 스테이징 Updater 교체 메커니즘(C8) 덕분에 v1.3.0 수정 없이 v2 Updater가 마이그레이션 로직을 실행할 수 있다. **중간 호환 버전(v1.3.x)은 기본적으로 불필요**하나, Phase 0에서 MIG 테스트가 실패하면 Plan B(5절)로 전환한다.

## 2. v2.0.0 릴리스 자산 구성
```text
PDFMathTranslate-Desktop-v2.0.0-win64.zip          (앱 업데이트·수동 설치용, ≤100MB 해제)
PDFMathTranslate-Desktop-v2.0.0-win64.zip.sha256
PDFMathTranslate-Desktop-Setup-v2.0.0-win64.exe    (신규 설치·복구, ZIP 내장, 런타임은 온라인 설치)
PDFMathTranslate-Desktop-Setup-v2.0.0-win64.exe.sha256
```
ZIP 트리:
```text
PDFMathTranslate-Desktop.exe          # v2 런처 스텁 (net48, 2.0.0.0)
PDFMathTranslate-Updater.exe          # v2 Updater (net48)
engine-manifest.json                  # manifestVersion 2 (+ dotnetRuntime, appPackage)
app-files.json                        # 패키지 내 모든 파일 경로·크기·SHA-256
Microsoft.Web.WebView2.Core.dll / .WinForms.dll / WebView2Loader.dll / WebView2-LICENSE.txt
LICENSE / THIRD_PARTY_NOTICES.md / README.md / README_ko.md / Install.ps1 / Install.cmd
app/2.0.0/…                           # WPF 앱(framework-dependent publish), web/pdfviewer, backend/pmt_bridge
```
`engine-manifest.json` v2 추가 섹션:
```json
"dotnetRuntime": { "channel": "10.0", "version": "10.0.15",
  "packages": [
    { "name": "windowsdesktop-runtime-10.0.15-win-x64.zip",
      "url": "https://builds.dotnet.microsoft.com/dotnet/WindowsDesktop/10.0.15/windowsdesktop-runtime-10.0.15-win-x64.zip",
      "sha512": "<releases.json의 hash>", "sizeBytes": 39170881 },
    { "name": "dotnet-runtime-10.0.15-win-x64.zip",
      "url": "https://builds.dotnet.microsoft.com/dotnet/Runtime/10.0.15/dotnet-runtime-10.0.15-win-x64.zip",
      "sha512": "<releases.json의 hash>", "sizeBytes": 36980907 }
  ] },
"appPackage": { "appDir": "app/2.0.0", "entry": "PDFMathTranslate.App.exe" }
```
(Phase 0 RT-01 확정, R-1: `windowsdesktop-runtime` zip에는 `hostfxr`·`Microsoft.NETCore.App`이 없으므로 **두 zip 모두** `<root>\dotnet\`에 해제해야 한다. 런타임은 Updater가 별도로 프로비저닝하며 앱 zip에 넣지 않는다.)
- R-2: net48 Launcher 스텁은 `app\<ver>\PDFMathTranslate.App.exe` 실행 전에 `<root>\dotnet\host\fxr\10.*` 및 `shared\Microsoft.WindowsDesktop.App\10.*` 존재를 확인한다. 누락 시 apphost 기본 오류 대화상자를 띄우지 않고 자체 복구 UI(런타임 재설치/v1.3.0 복구)를 표시한다.

## 3. v2 Updater의 마이그레이션 트랜잭션 (v1.3.0 → v2.0.0)

```mermaid
sequenceDiagram
  participant D13 as v1.3.0 Desktop
  participant U2 as v2 Updater (runner 복사본)
  participant FS as 설치 폴더
  participant MS as .NET 배포 서버
  D13->>D13: 다운로드·SHA-256·100MB·필수파일·버전 검증(C1~C7)
  D13->>U2: 실행(레거시 인자) 후 종료
  U2->>U2: UpdateLock 획득, 진행 창 표시(WinForms)
  U2->>U2: 부모 종료 대기(기존 로직)
  U2->>FS: state=Preparing (★ v1.3.0이 복구 대상으로 보지 않는 상태)
  U2->>U2: 스테이징 app-files.json 해시 전수 검증
  U2->>MS: 런타임 필요 시 다운로드(SHA-512) → dotnet\10.0.15.staging → 원자적 이름 변경
  Note over U2: 여기까지 실패 = 기존 파일 무변경 → v1.3.0 재실행, state=Failed(사유)
  U2->>FS: 백업 backups\app\v1.3.0\ (ExplicitAppFiles + 영수증) + 마이그레이션 표식
  U2->>FS: state=Replacing (fromVersion=1.3.0)
  U2->>FS: app\2.0.0\ 복사(신규 폴더, 기존 무영향)
  U2->>FS: 루트 파일 교체(Updater, manifest, DLL, 문서…, 마지막에 Desktop.exe 스텁)
  U2->>FS: desktop-install.json format 3 (format 2 필드 유지)
  U2->>FS: state=Verifying
  U2->>FS: 스텁 실행 --verify-update <file>
  FS-->>U2: 앱이 OK|2.0.0 기록(메인 창 표시 + 브리지 selftest 결과와 무관하게 UI 준비 기준)
  U2->>FS: state=Committed, HKCU 등록 갱신, 스테이징 삭제
  Note over U2: 마이그레이션 백업(v1.3.0)은 Prune 대상에서 제외(롤백 보장)
```

- 핸드셰이크 타임아웃: 마이그레이션 시 120초(레거시 인자에 없으므로 v2 Updater 내부 기본값을 대상 메이저 변경 시 상향).
- 실패 시 자동 롤백: 루트 ExplicitAppFiles + 영수증을 백업에서 복원 → v1.3.0 재실행. `app\2.0.0\`, `dotnet\`는 **남겨 둔다**(v1.3.0은 무시, 재시도 시 재사용, 저장공간 관리에서 정리 가능).
- 상태 `Preparing`은 v1.3.0 `RecoverInterruptedUpdateIfNeeded`가 무시(Replacing/Verifying만 복구)하므로 안전. `Replacing` 이후 크래시 시: 사용자가 루트 exe를 실행 →
  - 아직 v1.3.0 exe라면 v1.3.0이 기존 방식으로 복구(루트 파일 복원) → 정상.
  - 이미 v2 스텁이라면 스텁이 상태를 읽고 `Updater.exe --recover` 실행(v2 Updater가 백업에서 복원) → v1.3.0 재실행.
- 기존 사용자 데이터: `runtime\`, `WebView2\`, `logs\`, `config.v3.toml`, 엔진 `pdf2zh_files` 모두 손대지 않는다.

## 4. 롤백 (v2.0.0 → v1.3.0)
- 앱 "이전 버전으로 복구" → v2 Updater `--rollback --backup-dir backups\app\v1.3.0` → 루트 파일 복원 → v1.3.0 exe `--verify-update` → v1.3.0이 기존 방식으로 `OK|1.3.0` 기록.
- 롤백 후 v1.3.0 환경에서 남는 것: `app\`, `dotnet\`, `userdata\`, `app-files.json` — v1.3.0은 사용하지 않으며 데이터 보존을 위해 그대로 둔다. v1.3.0 제거 기능은 허용 목록 파일만 지우므로 이 폴더가 남는다(문서화).
- v2 데이터는 하위 스키마 앱이 읽을 수 있도록 schemaVersion 규칙(09 문서 6절) 적용.
- 재업그레이드: v1.3.0 → v2.0.0 다시 진행 시 기존 `app\2.0.0`, `dotnet\`를 해시 검증 후 재사용.

## 5. Plan B: 중간 호환 버전 v1.3.1 (Phase 0 실패 시에만)
조건: MIG 테스트에서 v1.3.0 → v2.0.0 직접 경로가 해결 불가능하게 실패(예: 런처 FileVersion 검증 문제, 100MB 초과 불가피).
- `main` 브랜치에서 v1.3.1 유지보수 릴리스: v1.3.0과 동일 + 앱 업데이트 시 `app-files.json` 기반 트리 업데이트·런타임 프로비저닝 지원.
- 사용자 경로: v1.3.0 → v1.3.1(기존 방식) → v2.0.0. v2.0.0 Updater는 v1.3.0 직접 경로도 계속 시도.
- 기존 v1.3.0 릴리스/태그는 수정하지 않는다.

## 6. 신규 설치 (Setup.exe v2)
- 마법사 단계: 환영 → 라이선스 → 설치 경로 → 환경 점검(x64, WebView2, VC++, 디스크, **.NET 런타임: 앱 전용 설치 예정/전역 발견**) → 엔진 선택 → 옵션 → 진행(앱 트리 추출 → 런타임 다운로드·검증 → 엔진 → 바로가기·HKCU) → 완료.
- 기존 설치 감지 시 유지보수 관리자(기존 동작). 기존이 v1.x이면 "v2.0.0으로 업그레이드" 버튼 = 3절 트랜잭션을 Setup이 Updater를 호출해 수행.
- 오프라인: 런타임 zip을 Setup 옆에 두면(`windowsdesktop-runtime-*.zip`) 해시 검증 후 사용(기존 엔진 로컬 소스 탐색과 동일 패턴).
- `Install.ps1`: 앱 파일 복사를 `app-files.json` 기반으로 변경, 런타임은 `PDFMathTranslate-Updater.exe --provision-runtime` 호출.

## 7. 기존 기능 유지 매핑
| v1.x 기능 | v2.0.0 |
|---|---|
| Setup.exe 8단계 | 유지(런타임 단계 추가) |
| EngineManager | 공유 소스로 앱·Updater·Setup 공통 사용 |
| AppUpdateManager | 공유 소스, v2 패키지 검증(트리+매니페스트) 추가, **v1 규칙(C5~C7)도 계속 만족** |
| Updater.exe | net48 유지, 신규 모드: `--provision-runtime`, `--migrate`(내부), `--recover` 확장 |
| UpdateCoordinator | ExplicitAppFiles → `app-files.json` + 레거시 목록 병합, 상태 스키마에 `Preparing`, `Phase`, `MigrationBackup` 추가(기존 필드 유지) |
| 유지보수 관리자 | Updater 내 WinForms 유지, `app\`, `dotnet\`, `userdata\` 인식 |
| HKCU 등록 | 유지(DisplayIcon은 루트 스텁) |
| 저장공간 관리 | 항목 추가: 앱 버전 폴더(현재/이전), .NET 런타임, 사용자 데이터, 이전 결과물 |
| 진단 | 항목 추가: .NET 런타임 존재·버전·해시, 브리지 selftest, userdata 쓰기 권한, 활동 상태 |
| 앱·엔진 롤백 | 유지 + v1.3.0 롤백 경로 |
| 콘솔 미표시 | 브리지 python.exe 포함 `CREATE_NO_WINDOW`, Test-NoConsoleWindows 확장 |

## 8. 앱 업데이트 (v2.0.0 → v2.0.x 이후)
- 패키지 = 루트 파일 + `app\<새 버전>\` 트리. Updater가 새 폴더를 만든 뒤 루트 파일 교체 + 영수증의 `activeAppDir` 변경 → 핸드셰이크 → 커밋. 이전 앱 폴더는 1세대 보존(즉시 롤백 = 포인터 되돌림).
- 런타임 패치(10.0.x): 매니페스트 버전 변경 시 Updater가 새 런타임 폴더 프로비저닝 후 전환, 이전 런타임 1세대 보존.

## 9. 개발·테스트 격리 및 Git 정책 (사용자 지시 반영)
- 작업 브랜치: `develop/v2.0.0`(이미 생성·원격 존재, `main`과 동일 커밋 `600ac7f`에서 시작). `main`은 v1.3.x 유지보수 전용으로 보존.
- 기존 태그 `v1.0.0`~`v1.3.0`, 기존 GitHub Releases 수정·삭제 금지. 강제 push·이력 재작성 금지.
- 구현은 Phase별 독립 커밋(15 문서), 사용자 승인 전 `main` 병합 금지.
- 개인 PC v1.3.0 설치본(`%LOCALAPPDATA%\PDFMathTranslate-Desktop`)은 변경하지 않는다. 개발·테스트는:
  - 설치 루트: `%LOCALAPPDATA%\PDFMathTranslate-Desktop-Dev\`(또는 테스트별 `%TEMP%\pmt-test-<guid>\`)
  - HKCU 등록: `--reg-subkey Software\...\Uninstall\PDFMathTranslate-Desktop-Dev` 또는 `--skip-registry`
  - 바로가기: `--desktop-dir/--startmenu-dir`를 테스트 폴더로
  - 사용자 데이터: `PMT_USERDATA_ROOT`
  - 단일 인스턴스/UpdateLock 이름은 설치 경로 해시 기반이어야 함(v2 스텁·앱 모두) → Dev와 운영 동시 실행 가능.
  - 원본 설정 `~/.config/pdf2zh`는 엔진이 고정 경로로 사용(엔진 수정 불가). v2 브리지는 이 파일을 쓰지 않으며 읽지도 않는다(가져오기 기능 제외). 레거시 WebUI 테스트는 운영 설정을 바꿀 수 있으므로 **테스트 전 `config.v3.toml` 사본 백업 후 비교** 절차를 따른다.
  - F-06: 브리지 오프라인 에셋 복원 시 `USERPROFILE` 하위 `.cache\babeldoc`에 약 **336 MB**가 생성된다(테스트 격리 홈마다 소요). 운영 환경은 기존 캐시를 재사용한다.
- 업데이트 실증 테스트: 공개 저장소의 Release를 쓰지 않고, 격리 설치본의 `engine-manifest.json` `desktopRepo`를 **테스트 전용 저장소**(예: 사용자 소유 `PDFMathTranslate-Desktop-staging`)로 바꿔 v1.3.0 공개 바이너리가 그 저장소의 v2.0.0 테스트 릴리스로 업데이트되는지 검증(MIG-01). v1.3.0은 manifest의 `desktopRepo`를 그대로 사용함(확인됨: `new AppUpdateManager(root, engineManager.DesktopAppVersion, engineManager.DesktopRepo)`).
- v2.0.0 개발 실패 시: 개인 PC 설치본은 변경되지 않았으므로 복구 작업 불필요. 테스트 루트 삭제로 종료.
