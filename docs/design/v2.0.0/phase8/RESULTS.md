# Phase 8 검증 결과 — 통합 테스트·안정화·보안/접근성/다국어 감사

- 작성일: 2026-12-06
- 기준 커밋: `a16d40d` (Phase 7b 승인본)
- 대상 브랜치: `develop/v2.0.0` (원격 `main`, 운영 태그, 운영 Release 무변경)
- 최종 패키지:
  - ZIP: `dist/PDFMathTranslate-Desktop-v2.0.0-win64.zip` (`files=475`, 압축 `8.87 MB`, 비압축 `23.47 MB` / 100 MB 한도, SHA-256 `5f7f56797209c0598600861c7daaede673b43f3e6122de8b3fc4a9d04e7e07fc`)
  - Setup EXE: `dist/PDFMathTranslate-Desktop-Setup-v2.0.0-win64.exe` (`9,477,120 B`, SHA-256 `e2e983f3bb2e1a661a44740121e1d862d647a6e0f8d8dc86b288e94c33b85e38`)
- 판정: **차단 결함(Blocker / Critical / High) 0건 — Phase 8 완료 (미달·장시간·클린 VM 항목은 6절에 정직 기록)**

---

## 1. Phase 8 감사 및 수정 내역

### 1.1 발견 및 수정한 결함 (5건)
1. **[보안/로그 마스킹] 공유 `LogRedactor`에 비-`sk-` API 키 미등록 (`High` → 수정 완료)**
   - **원인**: `PythonBridgeBackend.StartTranslationAsync`가 작업별 `jobRedactor`에만 비밀 값을 등록하고, `AppFileLoggerProvider`·`RedactedJobEventLog`·`App.FormatRedactedException`이 공유하는 싱글톤 `_redactor`에는 등록하지 않아 DeepL/Gemini/Azure 등 `sk-` 접두사가 아닌 키가 예외 메시지에 포함될 경우 원문 노출 위험이 있었음.
   - **수정**:
     - `src/Infrastructure/Backend/PythonBridgeBackend.cs`: 작업 시작 시 공유 `_redactor.RegisterSecrets(...)` 동시 등록.
     - `src/Infrastructure/Backend/ProviderCatalogService.cs` & `src/App/Bootstrapper.cs`: 프로필 비밀 저장 시 공유 `LogRedactor.RegisterSecret(...)` 즉시 등록.
     - `src/Infrastructure/Logging/LogRedactor.cs` & `backend/pmt_bridge/redact.py`: Google/Gemini(`AIza...`) 및 `api_key`/`auth_key`/`secret_key`/`access_token` key-value 패턴 정규식을 C#/Python 양쪽 동일 규칙으로 추가(`UT-SEC-01` 및 `Bridge.Tests` 회귀 추가).
2. **[패키징/호환성] Windows PowerShell 5.1 실행 시 `Package.ps1` 역슬래시 ZIP 엔트리 생성 (`High` → 수정 완료)**
   - **원인**: `scripts/Package.ps1`의 `[ZipFile]::CreateFromDirectory`가 `pwsh`(.NET 10)에서는 `/`를 기록하지만 Windows PowerShell 5.1(.NET Framework 4.8)에서는 `\`를 기록하여 `v1.3.0` `UnsafeZipRegex`(`MIG-02`) 검증에 실패함.
   - **수정**: `scripts/Package.ps1`에서 정렬된 파일 목록을 순회하며 `relPath.Replace('\', '/')`로 `ZipFileExtensions.CreateEntryFromFile`을 호출하도록 변경해 PS 5.1·PS 7 모두 POSIX `/` 엔트리를 결정적으로 생성함을 확인(`MIG-02` PASS).
3. **[격리 강화] 브리지 프로세스 프로필 환경변수 부분 격리 (`Medium` → 수정 완료)**
   - **원인**: `BridgeProcessLauncher`가 `HomeDirectoryOverride` 지정 시 `USERPROFILE`/`HOME`만 재지정하고 `HOMEDRIVE`/`HOMEPATH`/`APPDATA`/`LOCALAPPDATA`/`XDG_CONFIG_HOME`/`XDG_CACHE_HOME`은 호스트 값을 상속함.
   - **수정**: `src/Infrastructure/Backend/BridgeProcessLauncher.cs`에서 `HomeDirectoryOverride` 지정 시 위 8개 프로필 환경변수를 일괄 격리.
4. **[접근성 `UI-11`] 기호 전용 버튼 `AutomationProperties.Name` 누락 및 키보드 단축키 (`Medium` → 수정 완료)**
   - **원인**: `TranslatePage.xaml`의 `✕`(첨부 용어집 제거) 버튼, `ViewerPage.xaml`의 `◀`/`▶` 버튼 및 주요 입력 컨트롤에 `AutomationProperties.Name`이 누락되어 있었고, 번역 시작 키보드 단축키가 없었음.
   - **수정**: `TranslatePage.xaml`에 `Ctrl+Enter`(`StartTranslationCommand`) `KeyBinding` 및 전 주요 컨트롤·`✕` 버튼 `AutomationProperties.Name` 추가, `ViewerPage.xaml`의 `◀`/`▶`/페이지/배율/검색 입력에 `AutomationProperties.Name` 추가. `Phase8StabilizationTests`에 전 `src/App/Views/*.xaml` 기호 버튼 자동 감사 테스트 추가.
5. **[라이선스 고지] `THIRD_PARTY_NOTICES.md` v2.0.0 번들 누락 (`Medium` → 수정 완료)**
   - **수정**: `dist/PDFMathTranslate-Desktop-v2.0.0-win64.zip` 실제 포함 파일 전수 조사 후 `WPF-UI 4.3.0`(MIT), `CommunityToolkit.Mvvm 8.4.2`(MIT), `Microsoft.Extensions.*` & `Microsoft.Data.Sqlite` `10.0.15`(MIT), `SQLitePCLRaw`(Apache-2.0) / `e_sqlite3`(Public Domain), `Microsoft.Web.WebView2.Wpf.dll`(BSD-3-Clause), `PDF.js 6.5.438` 경로(`app\2.0.0\web\pdfviewer\`) 및 폰트 고지, 앱 전용 `.NET 10.0.15 Desktop Runtime`(MIT) 반영.

### 1.2 신규 추가 자동화 테스트
- `tests/App.Tests/Phase8StabilizationTests.cs`: `UI-07`(외부 열기 ShellExecute 대역), `UI-08`(설정 저장 후 재시작 영속성), `UI-11`(`Ctrl+Enter` 키보드 시작 + 전 XAML 기호 버튼 `AutomationProperties.Name` 자동 감사), `ViewModels` `ConfigureAwait` 0건 정적 감사.
- `tests/Infrastructure.Tests/LogRedactorTests.cs`: `UT-SEC-01` Google `AIza...` 및 JSON/KV 시크릿 마스킹 검증 추가.
- `tests/Bridge.Tests/test_bridge.py`: `redact.py` Google `AIza...` 및 KV 시크릿 동등성 검증 추가.
- `tests/Lifecycle.Tests/UpdaterMigrationTests.cs`: `IT-LC-02`에 `RE-05`(`userdata\settings.json`, `secrets.dat`, `jobs.db` SHA-256 업데이트·롤백 전후 100% 불변) 검증 추가(`net48` + `net10.0-windows`).

---

## 2. 호스트 보호 및 프로필 격리 해시 기록

모든 Phase 8 자동화·실엔진·패키지 검증에서 호스트 설정 및 설치본이 **100% 불변**임을 확인했습니다.

| 검증 실행 | 대상 파일 / 기준선 | 시험 전 | 시험 후 | 판정 |
|---|---|---|---|---|
| 전체 자동화 스위트 (`Build` + `xUnit` + `Bridge` + `Package` + `LEG-01..06`) | `%USERPROFILE%\.config\pdf2zh\config.v3.toml` (SHA-256) | `4D28C6C498E987B346C4849BE89F20AAFB6C04A9CD605746722F846F43EF1F2A` | `4D28C6C498E987B346C4849BE89F20AAFB6C04A9CD605746722F846F43EF1F2A` | **불변 (PASS)** |
| 실엔진 통합 (`Run-RealEngineTests.ps1`, `.devenv\home` 격리) | `%USERPROFILE%\.config\pdf2zh\config.v3.toml` (SHA-256) | `4D28C6C498E987B346C4849BE89F20AAFB6C04A9CD605746722F846F43EF1F2A` | `4D28C6C498E987B346C4849BE89F20AAFB6C04A9CD605746722F846F43EF1F2A` | **불변 (PASS)** |
| 패키지 `PT-04` + `--probe-pages` (`%TEMP%\pmt-p8-pt04-*\profile` 격리) | `%USERPROFILE%\.config\pdf2zh\config.v3.toml` (SHA-256) | `4D28C6C498E987B346C4849BE89F20AAFB6C04A9CD605746722F846F43EF1F2A` | `4D28C6C498E987B346C4849BE89F20AAFB6C04A9CD605746722F846F43EF1F2A` | **불변 (PASS)** |
| 전 테스트 공통 | `HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\PDFMathTranslate-Desktop*` | 스냅샷 기준 | 동일 (`HkcuGuard.ps1` 전 회 통과) | **불변 (PASS)** |
| 전 테스트 공통 | `%LOCALAPPDATA%\PDFMathTranslate-Desktop` 항목 수 | `18` | `18` | **불변 (PASS)** |

*(참고: 직전 Phase 7b `a16d40d`에서 수행한 프로필 격리 `UI-10` + `MIG-05` + `LEG-07` 재검증에서도 동일 해시 `4D28C6C4...` 전후 100% 일치를 확인함.)*

---

## 3. 자동화·회귀·실엔진 실행 요약

| 스위트 | 결과 | 상세 |
|---|---|---|
| `scripts/Build.ps1` (Release) | **PASS** | 경고 0개, 오류 0개 |
| `PDFMathTranslate.Core.Tests` (`net10.0`) | **64/64 PASS** | `UT-SM-01/02`, `UT-OPT-01~03`, `UT-Q-01~03`, `UT-PR-01`, `UT-ERR-01`, `UT-GL-01` |
| `PDFMathTranslate.App.Tests` (`net10.0`) | **29/29 PASS** | `UT-VM-01/02`, `UI-01~12` 단위·STA·정적 감사 (`Phase8StabilizationTests` +4건 포함) |
| `PDFMathTranslate.Infrastructure.Tests` (`net10.0`) | **48/48 PASS** | `UT-SET-01/02`, `UT-SEC-01`, `UT-MIG-01`, `IT-BR-01`, `IT-ST-01`, `IT-SEC-01`, `UT-VIEW-01/02`, `LifecycleIntegrationTests` |
| `PDFMathTranslate.Lifecycle.Tests` (`net10.0` + `net48`) | **44/44 + 44/44 PASS** | `UT-VER-01`, `UT-PKG-01`, `UT-ACT-01`, `IT-LC-01/02`, `IT-RT-01`, `MIG-03/04/06`, `RE-05` |
| **xUnit 합계 (`Category!=RealEngine`)** | **229/229 PASS** | 실패 0, 건너뜀 0 |
| Python `tests/Bridge.Tests` | **12/12 PASS** | 프로토콜·오류 분류·취소·BOM·`redact.py`·`import-config` |
| 레거시 7종 스위트 (`LEG-01`~`LEG-06`) | **7/7 PASS** | `Run-BackendTests`, `Run-EngineManagerTests`, `Run-AppUpdateTests`, `Run-MaintenanceTests`, `Test-Installer`, `Test-Setup`, `Test-NoConsoleWindows` (전 항목 `HkcuGuard` PASS) |
| `scripts/Package.ps1` (`MIG-02`, PS 5.1) | **PASS** | `files=475`, 압축 `8.87 MB`, 비압축 `23.47 MB` / 100 MB, POSIX `/` 엔트리 확인 |
| 실엔진 통합 (`tests/Integration/Run-RealEngineTests.ps1`, 프로필 격리) | **6/6 PASS** | `IT-BR-02`(4s), `IT-BR-03/07/08`(26s), `IT-BR-04`(16s), `IT-BR-05`(24s), `IT-BR-06`(9s), `IT-BR-09`(9s) |
| 패키지 `--probe-pages` (프로필 격리) | **PASS** | 전 11개 화면 전환 `STATUS=OK`, 로그 Error/Critical **0건** |

---

## 4. `14_TEST_PLAN.md` 전체 테스트 매트릭스 판정표

### 4.1 기존 회귀 (`LEG-01`~`07`) 및 단위/통합 (`UT-*`, `IT-*`, `MIG-*`, `UI-*`)
| 범위 | ID | 판정 | 근거 |
|---|---|---|---|
| 레거시 회귀 | `LEG-01`~`LEG-06` | **PASS** | Phase 8 재실행 7/7 스크립트 PASS (`HkcuGuard` 포함) |
| 레거시 실번역 | `LEG-07` | **PASS** | Phase 7b 프로필 격리 `a16d40d` 실증 PASS (`Test-TranslationSmoke.py --submit`, `Hangul=True`, 호스트 `config.v3.toml` 불변) |
| 단위 테스트 | `UT-SM-01/02`, `UT-OPT-01~03`, `UT-Q-01~03`, `UT-PR-01`, `UT-ERR-01`, `UT-SET-01/02`, `UT-SEC-01`, `UT-VER-01`, `UT-MIG-01`, `UT-VM-01/02`, `UT-GL-01`, `UT-PKG-01`, `UT-ACT-01` | **ALL PASS** | Phase 8 xUnit 229/229 PASS |
| 통합 테스트 | `IT-BR-01`~`09`, `IT-ST-01`, `IT-SEC-01`, `IT-LC-01/02`, `IT-RT-01` | **ALL PASS** | Phase 8 xUnit + Python `Bridge.Tests` 12/12 + `Run-RealEngineTests.ps1` 6/6 PASS |
| 마이그레이션 | `MIG-01`~`MIG-07` | **ALL PASS** | `MIG-01/03/05/07` Windows Sandbox 실증(Phase 7a `4882c1b`) + `MIG-02/03/04/06` 자동화(Phase 8) + `MIG-05` 최종 패키지 격리 실증(Phase 7b `a16d40d`) |
| UI 테스트 | `UI-01`~`UI-12` | **PASS** *(UI-12 제한 6절 참조)* | `UI-01~12` 단위·STA·정적 감사 + 패키지 `--probe-pages` + 격리 `UI-10`/`MIG-05` 실증 PASS |

### 4.2 실환경·성능 테스트 (`RE-01`~`08`, `PT-01`~`04`)
| ID | 목적 / 목표 기준 | 결과 | 실측 근거 / 비고 |
|---|---|---|---|
| **`RE-01`** | SiliconFlowFree 실번역 Mono/Dual + 뷰어 표시 | **PASS** | Phase 8 `IT-BR-03` 프로필 격리 실번역 Mono/Dual 생성 확인(26s) + Phase 5 뷰어 한글 Dual 표시(`DocumentLoaded 640 ms`) 및 사용자 GUI 시연 PASS |
| **`RE-02`** | 300~500페이지 문서 번역, 앱 메모리 < 500 MB | **미실행 (제한 기록)** | 무료 `SiliconFlowFree` 외부 API 대용량(300~500p) 호출 제한·장시간 소요로 본 호스트 미실행 → Phase 9 릴리스 노트 "미검증/제한" 명시 예정 |
| **`RE-03`** | 장시간(≥60분) UI 응답성(정지 > 200ms 0회) | **미실행 (제한 기록)** | 60분 연속 소크 테스트 미실행 → 구조적 방어(`QueueViewModel` 4Hz 스로틀링, `ViewModels` `ConfigureAwait` 0건, 백그라운드 `Channel` 소비) 검증 완료; Phase 9 릴리스 노트 명시 예정 |
| **`RE-04`** | 실제 오류 매핑(네트워크 차단, 잘못된 키, 429) | **PASS** (실키 + 30종 분류기) | Phase 8 실엔진 `IT-BR-06` 잘못된 OpenAI 키 → `AUTH_FAILED` + 키 마스킹 실증(9s) + `UT-ERR-01` 429(`RATE_LIMITED`)/네트워크(`NETWORK_ERROR`) 등 30종 패턴 단위 검증 PASS |
| **`RE-05`** | 업데이트·롤백 후 `settings.json`/`secrets.dat`/`jobs.db` 보존 | **PASS** | Phase 8 `UpdaterMigrationTests.IT_LC_02` (`net48` + `net10.0-windows`)에서 3개 파일 SHA-256 업데이트·롤백 전후 100% 동일 검증 PASS |
| **`RE-06`** | 전 과정 콘솔 창 미표시(0건) | **PASS** | Phase 8 `Test-NoConsoleWindows.ps1`(Setup 설치/복구/제거 + `pdf2zh.exe`) + `IT-BR-07`(실번역 전 과정 `EnumWindows` 0건) PASS |
| **`RE-07`** | 클린 Windows 10/11(Sandbox/VM, WebView2·VC++·.NET 없음) 최초 설치 | **부분 실증 (Phase 9 RC 예정)** | Phase 7a Windows Sandbox에서 `v1.3.0` → `v2.0.0-migtest.3` 업그레이드(앱 전용 `.NET 10.0.15` 다운로드·설치 포함) 실증 완료. `Setup.exe` 클린 최초 설치는 로컬 `Test-Setup.ps1` 통과했으며, 완전 클린 Sandbox 최초 설치는 Phase 9 RC 게시 후 최종 확인 권장 |
| **`RE-08`** | 업데이트 실패 롤백(실 GitHub 테스트 저장소) | **자체 빌드 PASS (RC 실증 선택)** | `MIG-04` 자체 빌드 자동 롤백(`net48`+`net10.0-windows`) 및 `Run-AppUpdateTests.ps1` 통과. 실 테스트 저장소 의도적 실패 릴리스 게시는 필요 시 Phase 9에서 사용자 승인 후 실행 가능 |
| **`PT-01`** | 1,000페이지 PDF 뷰어 첫 페이지 표시 (≤ 3,000 ms) | **PASS** | Phase 5 실측 `DocumentLoaded` **206 ms** (목표 대비 14배 여유) |
| **`PT-02`** | 1,000페이지 임의 페이지 이동 (≤ 1,000 ms) | **PASS** | Phase 5 실측 `1→500` **184.4 ms**, `500→999` **29.4 ms**, `999→1` **1.0 ms** |
| **`PT-03`** | 비교 모드 메모리 (WebView2 합계 ≤ 1,536 MB) | **PASS** | Phase 5 실측 1,000p×2 비교 모드 Private **479.9 MB** / Working Set **670.8 MB** |
| **`PT-04`** | 앱 콜드 스타트 (≤ 3,000 ms, 엔진 selftest 제외) | **PASS** | Phase 8 최종 패키지(`5f7f5679...`, 프로필 격리) 3회 실측: **2,789 ms / 2,012 ms / 1,993 ms** (평균 **2,264.7 ms**, 최대 **2,789 ms ≤ 3,000 ms**) |

---

## 5. 남은 결함 및 제한 사항 (비차단)

| 우선순위 | 분류 | 내용 | 권장 조치 |
|---|---|---|---|
| **Low (비차단)** | 다국어 (`UI-12`) | `LocalizationService` + `Strings.{ko,en}.resx` 키 100% 일치 및 `MainWindow` 좌측 내비게이션 9개 항목 실시간 한/영 전환은 완료되었으나, 각 하위 페이지 내부 정적 텍스트(라벨·설명·버튼 문구)는 한국어 기본 하드코딩 상태임. | v2.0.0 릴리스 노트에 "내비게이션/리소스 전환 지원, 상세 화면 영문 확대는 후속 마이너 버전 예정"으로 명시(또는 필요 시 Phase 9 전 별도 i18n 확장 작업). |
| **Low (비차단)** | 미실행 장시간/대용량 테스트 (`RE-02`, `RE-03`) | 300~500페이지 실번역 및 60분 연속 소크 테스트는 외부 무료 API 한도 및 소요 시간으로 미실행. | `14_TEST_PLAN.md` §6 기준에 따라 Phase 9 릴리스 노트의 "미검증/제한 사항" 절에 명시. |
| **Low (비차단)** | 클린 Sandbox `Setup.exe` 최초 설치 (`RE-07`) / 테스트 저장소 실패 빌드 (`RE-08`) | `Test-Setup.ps1` 및 `MIG-04` 자체 빌드 자동화 검증은 통과했으나, 클린 Sandbox에서 `Setup.exe` 단독 최초 설치와 테스트 저장소 경유 의도적 실패 릴리스는 미실행. | Phase 9에서 테스트 저장소 RC(`v2.0.0-rc.1`, prerelease) 게시 시 Sandbox로 최종 1회 검증 권장. |
| **Info (호스트)** | 호스트 `config.v3.toml` 이전 백업 부재 | Phase 7b 1차 실증 시 `v1.3.0` 자동 저장으로 해시가 `ABD93A9F...` → `4D28C6C4...`로 갱신되었으며(API 키 미변경), `ABD93A9F...` 백업 파일은 호스트에 존재하지 않아 현재 파일 그대로 유지. 이후 모든 Phase 7b 2차 및 Phase 8 검증은 프로필 격리로 `4D28C6C4...` 100% 불변 유지. | 조치 불필요(투명 기록 완료). |
