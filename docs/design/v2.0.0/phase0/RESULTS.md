# Phase 0 기술 검증 결과

- 실행일: 2026-12-06 · 브랜치 `develop/v2.0.0` (기준 `600ac7f`)
- 상태: **#1 브리지·#2 런타임·#4 PDF.js 확정, #3 마이그레이션은 MIG-02(오프라인) 통과 / MIG-01·03은 테스트 저장소 승인 대기**
- 스파이크 코드: `spikes/bridge/` (`pmt_bridge_poc.py`, `BridgeHarness.cs`, `make_sample_pdf.py`), `spikes/runtime/RtProbe/`, `spikes/migration/` (`Mig02Check.cs`, `StubVersion.cs`)
- 다운로드(사용자 승인, 모두 `<Dev>\downloads`, 해시 검증): .NET SDK 10.0.404 zip 303,618,098 B, windowsdesktop-runtime 10.0.15 zip 39,170,881 B, dotnet-runtime 10.0.15 zip 36,980,907 B (SHA-512 = `releases.json` 일치), pdf.js `pdfjs-6.5.438-dist.zip` 6,540,268 B (SHA-256 = GitHub asset digest 일치). 시스템 설치 없음(zip 해제만)

## 0. 격리 환경

| 항목 | 값 |
|---|---|
| 개발 루트 | `%LOCALAPPDATA%\PDFMathTranslate-Desktop-Dev` (운영 설치본과 별도) |
| 엔진 | `runtime\versions\v2.10.2` — 운영 설치본의 엔진을 robocopy로 **복사**(1.415 GB), 원본 미변경 |
| 사용자 홈 | 브리지 프로세스만 `USERPROFILE`/`HOME`=`<Dev>\home` 로 재지정 |
| 하네스 | .NET Framework 4.8 `csc.exe`로 빌드한 콘솔 EXE(테스트 전용). Job Object `KILL_ON_JOB_CLOSE`, `CreateNoWindow`, stdin/stdout/stderr 리다이렉트, 콘솔 창 감시(`ConsoleWindowClass`/`PseudoConsoleWindow`/`CASCADIA_HOSTING_WINDOW_CLASS`) |
| 번역 서비스 | SiliconFlowFree(키 없음). 전송 데이터는 생성한 영문 예문뿐 |
| 보호 확인 | 운영 `config.v3.toml` SHA-256 `abd93a9f…3f4dacdc` — **테스트 전후 동일**, 수정 시각 02:47(테스트 시작 전) 유지 |

## 1. 브리지 PoC (ADR-003) — 결과 요약

| 테스트 | 결과 | 근거 |
|---|---|---|
| 설정 생성(내부 API) | **PASS** | `build_args_parser → parse_dict_vars → CLIEnvSettingsModel.to_settings_model → validate_settings`로 `config.v3.toml` 무접근 설정 생성. 서비스 24종 열거 |
| IT-BR-02 1페이지 번역 | **PASS** | `start`→`result` 42.1 s, mono 183 KB·dual 185 KB·glossary CSV 생성, `bye exitCode 0` |
| IT-BR-03 진행률 | **PASS** | `stages`(단계명·가중치) 1회 + `progress` 37회(200 ms 스로틀), `overall` 0→100 단조 증가 |
| IT-BR-04 취소 | **PASS** | 20페이지, 첫 progress 5 s 후 `cancel` → `cancelled`+`bye` 0.73 s, 프로세스 종료까지 **0.95 s**, 출력 파일 0개, Job 잔존 0 |
| IT-BR-05 콘솔 창 | **PASS** | 4개 시나리오 전부 새 콘솔 창 0 (엔진 워커 `pythonw.exe` 포함) |
| IT-BR-07 설정 파일 불변 | **PASS** | 운영 `config.v3.toml` 해시 동일 |
| IT-BR-08 호스트 비정상 종료 | **PASS** | 번역 중 `Environment.FailFast` → Job 내 3개 PID(브리지·엔진 워커·하위) 2 s 내 전부 소멸. 별도로 `Stop-Process -Force`로 하네스 강제 종료 시에도 잔존 0 |
| 엔진 버전 감지 | PASS | `hello`: engine 2.10.2, BabelDOC 0.7.1, 어댑터 `pdf2zh_next_2_10` |

### 1.1 측정치

| 구간 | 시간 |
|---|---|
| 프로세스 시작 → `hello` | 7.9–8.4 s (오프라인 에셋 복원 1.8 s + import 5.7–6.2 s) |
| `start` → `accepted` | 0.04 s |
| `start` → `stages` (엔진 하위 프로세스 기동·모델 로드) | 12–14.6 s |
| selftest 전체(설정 생성까지) | 14.8 s |

판단: 작업당 브리지 기동 비용은 **약 8 s**. 엔진은 v1.3.0(Gradio)에서도 번역마다 하위 프로세스를 새로 띄우므로(12–14 s) 추가 비용은 이 8 s뿐이다. → **v2.0.0은 작업당 프로세스 유지**(ADR-003 확정 제안). 체감 개선책으로 "파일을 고르면 브리지를 미리 띄워 `ready`에서 대기(pre-warm)"를 Phase 3 선택 항목으로 추가 제안.

### 1.2 발견 사항과 설계 반영 제안

| # | 발견 | 반영 제안 (문서) |
|---|---|---|
| F-01 | .NET Framework `Process.StandardInput`이 콘솔 코드페이지가 UTF-8일 때 **BOM을 앞에 붙여** 첫 줄이 `bad json`으로 거부됨 | 08 B: "호스트는 BOM 없는 UTF-8로 stdin 작성(`new StreamWriter(BaseStream, new UTF8Encoding(false))`), 브리지는 선행 U+FEFF 무시" 명문화. 브리지 PoC에 이미 반영 |
| F-02 | `start` 전 `BRIDGE_PROTOCOL_ERROR` 후 브리지는 계속 대기 → 호스트가 무한 대기 가능 | 08 B 타임아웃 표에 `start→accepted` 30 s 추가, 호스트는 시작 전 프로토콜 오류 시 즉시 Job 종료 |
| F-03 | BabelDOC 0.7.1: `watermark_output_mode`는 **더 이상 워터마크를 넣지 않고** 파일명·개수만 제어(경고 로그). `no_watermark_*` 경로 = 일반 경로 | 05/06: 워터마크 옵션 UI 제거(또는 "출력 파일 구성"으로 의미 변경). 결과 매핑 시 경로 중복 제거 |
| F-04 | `table_model` 옵션 deprecated(무시됨) | 06: 표 인식 관련 옵션 비노출 |
| F-05 | 엔진 import 시 `~/.config/pdf2zh/default\` **빈 폴더** 생성(config 파일은 미생성) | 09: 무해, 기록만 |
| F-06 | 오프라인 에셋 복원 결과 `~/.cache/babeldoc` 336 MB (폰트·레이아웃 모델·cmap). `USERPROFILE` 재지정 시 프로필마다 중복 | 11 §9: 테스트 격리 시 디스크 336 MB/홈 소요 명시. 운영은 기존 캐시 재사용 |
| F-07 | Job 할당은 `Process.Start` 직후라 경합 창이 존재(PoC 허용). 브리지는 import에 수 초가 걸려 실제 누락 없음 | 04/08: 제품 구현은 `CREATE_SUSPENDED` + `AssignProcessToJobObject` + `ResumeThread`(또는 `PROC_THREAD_ATTRIBUTE_JOB_LIST`)로 경합 제거 |
| F-08 | stdout 분리(`os.dup(1)`→fd1=stderr) 후 엔진/라이브러리의 print·로그가 프로토콜 스트림을 오염시키지 않음(43줄 전부 JSON) | 설계 그대로 확정 |

## 2. .NET 런타임 (RT-01, ADR-002) — **PASS**

조건: 이 PC에는 .NET 10이 설치되어 있지 않음(NETCore 6/8/9, WindowsDesktop 8/9만) → 앱 전용 런타임만으로 실행되는지 확인하기에 적합. `DOTNET_ROOT*` 미설정.

| 항목 | 결과 |
|---|---|
| zip 구성 | `windowsdesktop-runtime` zip = `shared/Microsoft.WindowsDesktop.App/10.0.15`**만**(287 엔트리). `dotnet.exe`·`host/fxr`·`Microsoft.NETCore.App`은 `dotnet-runtime` zip에만 있음 → **두 zip 모두 필요**(76.2 MB 다운로드, 해제 후 171.4 MB) |
| 빌드 | SDK 10.0.404, `net10.0-windows`, `UseWPF`, `RuntimeIdentifier=win-x64`, `SelfContained=false`, `AppHostDotNetSearch=AppRelative`, `AppHostRelativeDotNet=..\..\dotnet`. NuGet 다운로드 없이 복원 136 ms(SDK 내장 팩만 사용) |
| 레이아웃 | `<root>\app\2.0.0\PDFMathTranslate.App.exe`, `<root>\dotnet\` |
| 런타임 없음 | 실패: exit `0x80008083`, "You must install .NET…" |
| windowsdesktop zip만 | 실패: 같은 오류(hostfxr 없음) |
| 두 zip 모두 | **성공**: `.NET 10.0.15`, CoreLib·WPF 모두 `<root>\dotnet\shared\…`에서 로드, WPF 창 렌더링 확인. 실행~렌더링 1.59 s(cold)/1.45 s(warm) |
| apphost 버전 리소스 | FileVersion `2.0.0.0`, ProductVersion `2.0.0` 정상 기록 |

설계 반영:
- R-1: 11 §런타임 프로비저닝 = **windowsdesktop + dotnet-runtime 두 zip**을 `<root>\dotnet`에 해제(SHA-512 검증). 런타임은 앱 zip과 별도(아래 MIG-02 B 참고).
- R-2: apphost는 런타임이 없으면 **GUI 오류 대화상자**(다운로드 링크)를 띄운다(테스트에서는 `DOTNET_DISABLE_GUI_ERRORS=1`로 억제). → net48 Launcher 스텁이 앱 실행 전 `<root>\dotnet\host\fxr\10.*\hostfxr.dll`과 `shared\Microsoft.WindowsDesktop.App\10.*` 존재를 확인하고, 없으면 자체 복구 UI(런타임 재설치/v1.3.0 복구)를 띄운다.
- `DOTNET_ROOT_X64` 대안과 net48 Plan B는 불필요(보류).

## 3. 마이그레이션 (ADR-005)

### 3.1 MIG-02 패키지 규칙 — **PASS** (오프라인)
v1.3.0 `src/AppUpdateManager.cs`·`UpdateCoordinator.cs` 등을 **수정 없이** 함께 컴파일한 검사기(`spikes/migration/Mig02Check.cs`)로 `ExtractAppZipSafely`(100 MB 한도·`UnsafeZipRegex`·경로 탈출) + `ValidateStagedAppDirectory`(필수 루트 파일 8종·`desktopAppVersion`·EXE FileVersion)를 그대로 실행.

| 케이스 | 내용 | 결과 |
|---|---|---|
| 자산명 | `PDFMathTranslate-Desktop-v2.0.0-win64.zip` | v1.3.0 정규식 일치 |
| A | v2 레이아웃: 루트에 v1.3.0 필수 파일(스텁 EXE FileVersion 2.0.0.0, Updater, manifest `desktopAppVersion=2.0.0`, WebView2 DLL 3종·라이선스) + `app\2.0.0\` 트리 | **extract OK, validate OK** |
| B | A + `dotnet\` 런타임을 zip에 포함(해제 171 MB) | 거부: "100 MB 초과" (예상대로) |
| C | A에서 `desktopAppVersion=1.9.9` (음성 대조) | 거부: 매니페스트 버전 불일치 |

설계 반영:
- R-3: 런타임은 **절대 앱 zip에 포함하지 않는다**(B로 확인). v2 Updater가 별도로 다운로드·검증·배치(11 설계 그대로 확정).
- R-4: 앱 zip 해제 크기 예산 = 100 MB. 현재 최소 앱 0.3 MB; 실제 v2 앱(WPF UI, Sqlite 네이티브, WebView2 WPF, PDF.js 약 15 MB, 브리지)은 예상 40 MB 이하. 빌드 스크립트에 **해제 합계 90 MB 경고·100 MB 실패** 검사(`Test-PackageRules.ps1`) 추가.
- 루트 필수 파일 목록(`RequiredAppFiles`)은 v2에서도 **루트에 계속 둔다**(WebView2 WinForms DLL 포함 — v2 자체가 쓰지 않아도).

### 3.2 MIG-01/03 — **미실행 / 승인 대기**
- 실제 v1.3.0 바이너리가 GitHub Release를 받아 staged Updater를 실행하는 경로는 **사용자 소유 테스트 전용 저장소**(예: `PDFMathTranslate-Desktop-staging`) Release가 필요 → 외부 게시이므로 별도 승인 필요. v1.3.0의 GitHub API 호출이 비인증이라 저장소는 공개여야 할 가능성이 높음. 격리 설치본의 `engine-manifest.json` `desktopRepo`만 바꿔 사용.
- 구현 단계(Phase 7a Updater 마이그레이션 완성 후)에서 실행하는 것을 권장: 지금 실행하면 최소 스텁 Updater로는 "Preparing→런타임→app 배치→스텁 교체→핸드셰이크" 경로를 검증할 수 없음.

## 4. PDF.js 성능 (PT-01 예비, ADR-006) — **PASS(예비)**

- 환경: pdf.js 6.5.438 기본 뷰어(`web/viewer.html`), Chromium 156(앱 내 브라우저 창, WebView2와 같은 Blink 엔진), `127.0.0.1` 로컬 HTTP, 창 표시 상태.
- 표본: `make_sample_pdf.py`로 만든 1,000페이지 텍스트 PDF(924 KB), 참고용 pdf.js 동봉 14페이지 PDF, 번역 결과 dual PDF(185 KB, 한글 폰트 내장).

| 측정(5회) | 값 |
|---|---|
| 1,000p 열기 → 첫 페이지 렌더 | 118 / 125 / 131 / 149 / 163 ms (목표 ≤ 3 s 충족) |
| 1 → 500페이지 이동 렌더 | 40–256 ms |
| 500 → 1,000페이지 | 렌더 확인(캔버스 생성), 이벤트 타이밍은 측정 스크립트 문제로 미기록 |
| 메인 스레드 JS 힙 | 7–9 MB (워커 메모리 별도, 미측정) |
| dual PDF(한글 내장 폰트) 첫 페이지 | 116 ms |

- 주의: 창이 가려진 상태의 첫 측정은 22.5 s·1.0 s 이상치 → 백그라운드 스로틀링 때문. 제품에서도 **숨겨진 뷰어 탭은 렌더 지연**이 생기므로 탭 전환 시 재렌더 트리거 필요.
- 한계: 텍스트 위주 표본. 이미지·수식이 많은 실제 논문 1,000p와 WebView2 프로세스 총 메모리(PT-02/03)는 Phase 5에서 측정.
- 설계 반영 R-5: 10 문서 "예상치(미측정)"를 위 수치로 갱신, PT-01 목표 ≤ 3 s 유지(여유 큼). pdf.js 버전은 6.5.438로 고정·자산 해시 기록.

## 5. Phase 0 종료 판정

| 전제 | 상태 |
|---|---|
| 1. 브리지로 v2.10.2 번역·진행률·취소·무콘솔 | **확정(PASS)** — ADR-003 Accepted 제안 |
| 2. .NET 10 앱 전용 런타임 탐색 | **확정(PASS)** — ADR-002 Accepted 제안(두 zip 필요) |
| 3. v1.3.0 → v2.0.0 자동 업데이트 | **부분**: MIG-02 PASS, MIG-01/03은 Phase 7a에서 테스트 저장소로 실행(승인 필요) — ADR-005 Proposed 유지 |
| 4. PDF.js 1,000페이지 예비 측정 | **확정(PASS, 예비)** — ADR-006 Accepted 제안 |

판정: Phase 1 착수 가능(사용자 승인 조건). 잔여 위험 R-06(자동 업데이트)은 Phase 7a의 필수 게이트로 남긴다.

보호 확인(종료 시점): 운영 `config.v3.toml` SHA-256 `abd93a9f…3f4dacdc` 동일, 운영 설치본·레지스트리·바로가기 무변경(운영 WebView2 DLL은 읽기·복사만), Git 커밋 없음.

## 6. 재현 방법

```powershell
$dev="$env:LOCALAPPDATA\PDFMathTranslate-Desktop-Dev"; $eng="$dev\runtime\versions\v2.10.2\pdf2zh"
& "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319\csc.exe" /nologo /platform:x64 /out:"$dev\harness\BridgeHarness.exe" spikes\bridge\BridgeHarness.cs
& "$eng\runtime\python.exe" -I spikes\bridge\make_sample_pdf.py "$dev\work\sample-20p.pdf" 20
# scenario: selftest | translate | cancel(--cancel-after N) | hostcrash(--crash-after N)
& "$dev\harness\BridgeHarness.exe" --engine-dir $eng --bridge spikes\bridge\pmt_bridge_poc.py --home "$dev\home" --work "$dev\work" --scenario cancel --input "$dev\work\sample-20p.pdf" --cancel-after 5
```
로그: `<Dev>\work\harness-<scenario>.log`, `bridge-stderr-<scenario>.log`.

RT-01: SDK 환경변수 격리(`DOTNET_CLI_HOME=<Dev>\clihome`, `NUGET_PACKAGES=<Dev>\nuget`, `DOTNET_CLI_TELEMETRY_OPTOUT=1`) 후 `<Dev>\sdk\dotnet.exe publish spikes\runtime\RtProbe\RtProbe.csproj -c Release -o <Dev>\rt-test\app\2.0.0`, 두 런타임 zip을 `<Dev>\rt-test\dotnet`에 해제, `PDFMathTranslate.App.exe --probe <out.txt>`.

MIG-02: `csc /main:Mig02Check.Program spikes\migration\Mig02Check.cs src\AppUpdateManager.cs src\UpdateCoordinator.cs src\EngineManager.cs src\Backend.cs src\MaintenanceCore.cs` (+ Build.ps1과 같은 참조), `Mig02Check.exe <zip> 2.0.0 <scratch>`.

PT-01: `pdfjs-6.5.438-dist.zip` 해제 → `python -I -m http.server 8765 --bind 127.0.0.1` → `web/viewer.html?file=sample-1000p.pdf`, `PDFViewerApplication.eventBus`의 `pagerendered`로 시간 측정.
