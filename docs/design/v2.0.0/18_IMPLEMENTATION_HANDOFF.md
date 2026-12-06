# 18. IMPLEMENTATION_HANDOFF — 구현 담당 AI 인수인계

> 이 문서만 읽고 작업을 시작할 수 있도록 작성했다. 세부는 괄호 안 문서 번호를 참조한다.

## 1. 현재 상태와 진입 가능 여부
- 설계 완료. 단, **핵심 전제 4건이 실증 전(Proposed)** 이므로 **Phase 0(기술 검증)부터 시작**하고 결과를 사용자에게 보고·승인받은 뒤 Phase 1로 진행한다.
  1. Python 브리지로 v2.10.2 번역·진행률·취소·무콘솔 동작 (ADR-003)
  2. .NET 10 앱 전용 런타임 탐색 (ADR-002)
  3. 공개 v1.3.0 → v2.0.0 자동 업데이트 (ADR-005)
  4. PDF.js 1,000페이지 성능 예비 측정 (ADR-006)

## 2. 최종 기술 스택
- WPF / .NET 10 LTS (`net10.0-windows`, x64, framework-dependent, 런타임은 `<root>\dotnet\` 앱 전용) / CommunityToolkit.Mvvm / WPF UI(lepoco) / Microsoft.Extensions.Hosting / Microsoft.Data.Sqlite / DPAPI / Microsoft.Web.WebView2 + PDF.js
- 수명주기 EXE(Launcher=`PDFMathTranslate-Desktop.exe`, `PDFMathTranslate-Updater.exe`, Setup): **.NET Framework 4.8, WinForms, 단일 파일, NuGet 금지**
- 엔진 연동: `backend/pmt_bridge/pmt_bridge.py`를 `<engine>\runtime\python.exe -I -X utf8`로 실행, stdio JSON Lines(08 B)

## 3. 개발 범위
- 신규: WPF 앱 전체(셸, 문서 번역, 대기열, 기록, 뷰어, 용어집, 설정, 엔진/업데이트/유지보수 페이지, 레거시 WebUI 창, 최초 실행 마법사), Core/Infrastructure, 브리지, PDF.js 뷰어, Launcher 스텁, Updater 마이그레이션·런타임 프로비저닝, ActivityRegistry, 패키지 매니페스트.
- 수정(Refactor): EngineManager, AppUpdateManager, UpdateCoordinator, Updater, MaintenanceCore, SetupApp, Install.ps1, Build/Package 스크립트, release.yml.
- 유지(Reuse): MaintenanceDialog(WinForms), 기존 테스트 하네스.
- 범위 밖(v2.0.0): 링크(URL) 번역, 일시정지/이어서 번역, 코드 서명, 상주형 브리지, 연결 테스트 전용 API.

## 4. 기존 코드 재사용 정책 (01 §6, 13 §3)
- 첫 커밋은 `git mv`로 **이동만**(내용 변경 금지) → 이후 변경 커밋.
- Lifecycle 로직의 동작 변경은 결함 수정(D-02, D-04, D-05, D-07, D-08)과 v2 레이아웃 지원에 한정. 기존 테스트(LEG-01~06)는 모든 커밋에서 통과해야 한다.
- v1.3.0 호환 규칙(11 §1 C1~C11)을 깨는 변경 금지: 자산명 규칙, 루트 필수 파일, `desktopAppVersion`, FileVersion, 레거시 Updater 인자, 상태 파일 기존 필드.

## 5. 백엔드 연동 규약 (03, 08)
- 엔진 소스·엔진 폴더 수정 금지. `pdf2zh_next.gui` import 금지(부작용). 브리지 cwd는 작업 폴더.
- 브리지 시작 즉시 프로토콜 fd 분리(`os.dup(1)` 후 fd1→stderr), `multiprocessing.set_executable(<engine>\runtime\pythonw.exe)`, 오프라인 에셋 복원 확인, 어댑터 선택 후 `hello`.
- 설정은 `config.v3.toml`을 **읽지 않고 쓰지 않는다**(가져오기 모드 제외). 비밀은 `start.secrets`로만.
- 메시지·종료 코드·타임아웃은 08 B 표를 그대로 구현. 모르는 필드는 무시.
- 진행률은 단계·퍼센트로 표시하고 "페이지 n" 표기 금지. 일시정지/재개 UI 금지. 재시도는 "처음부터"로 표기.
- 모든 자식 프로세스: Job Object + `CREATE_NO_WINDOW`(브리지 Job은 KILL_ON_JOB_CLOSE).

## 6. 구현 순서 (15)
Phase 0 → 1 → 2 → 3 → 4 → (5, 7a는 Phase 1 이후 병렬 가능) → 6 → 7b → 8 → 9. Phase마다 `[v2 Phase N]` 커밋, 완료 기준·필수 테스트 충족 후 다음 단계.

## 7. 금지 사항
- `main` 브랜치 커밋·병합(사용자 승인 전), 강제 push, 이력 재작성(rebase/amend of pushed commits), 기존 태그·Release 수정/삭제, 사용자 승인 없는 태그·Release 생성.
- 개인 PC 운영 설치본 `%LOCALAPPDATA%\PDFMathTranslate-Desktop` 및 HKCU `...\Uninstall\PDFMathTranslate-Desktop` 변경, 운영 바로가기 변경.
- `%USERPROFILE%\.config\pdf2zh\config.v3.toml` 수정(테스트 전후 해시 비교로 확인).
- 공개 저장소 Release를 업데이트 테스트에 사용(테스트 전용 저장소 사용).
- 엔진/BabelDOC 소스 수정, 자체 번역 알고리즘 구현.
- API 키를 로그·명령줄·환경변수·평문 파일에 기록.
- 확인되지 않은 엔진 기능을 지원한다고 UI에 표시.
- 콘솔/PowerShell 창이 보이는 프로세스 실행.
- 사용자 파일 영구 삭제(휴지통 또는 확인 없는 삭제 금지).

## 8. 개발·테스트 격리 (11 §9)
- 설치 루트 `%LOCALAPPDATA%\PDFMathTranslate-Desktop-Dev` 또는 `%TEMP%\pmt-test-<guid>`, `--reg-subkey …-Dev` 또는 `--skip-registry`, 바로가기 디렉터리 지정, `PMT_USERDATA_ROOT` 지정.
- mutex/파이프 이름은 설치 경로 해시 포함(운영과 동시 실행 가능).

## 9. 필수 검증 조건 (릴리스 후보 기준, 14)
- LEG-01~07, UT 전체, IT-BR-01~09, IT-ST/SEC/LC/RT, MIG-01~07, UI-01~12, RE-01~08, PT-01~04 결과 기록.
- 콘솔 창 0, `config.v3.toml` 불변, 키 원문 로그 0, v1.3.0 → v2.0.0 → v1.3.0 → v2.0.0 왕복 성공, 클린 Windows 설치 성공.
- 미달 항목은 Release Notes "미검증/제한"에 명시하고 사용자 승인을 받는다.

## 10. 참조 문서
| 필요할 때 | 문서 |
|---|---|
| 기존 코드 위치·결함 | 01 |
| 스택·버전·라이선스 | 02 |
| 엔진 API 근거 | 03 |
| 계층·의존성·흐름 | 04 |
| 화면 명세 | 05 |
| 원본 기능 체크리스트 | 06 |
| 상태머신 | 07 |
| C# 계약·브리지 프로토콜 | 08 |
| 저장 구조·스키마 | 09 |
| 뷰어 | 10 |
| 업데이트·마이그레이션·Git/격리 정책 | 11 |
| 보안·오류 코드 | 12 |
| 폴더·프로젝트 | 13 |
| 테스트 ID | 14 |
| Phase 상세 | 15 |
| 위험 | 16 |
| ADR | 17 |
