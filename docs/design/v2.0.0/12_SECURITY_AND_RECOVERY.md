# 12. 보안·데이터 보호 및 오류 처리·복구

## Part 1. 보안 설계

| 영역 | 위협 | 대책 |
|---|---|---|
| API 키 | 평문 저장·로그·프로세스 인자 노출 | DPAPI(`secrets.dat`), 브리지에는 stdin으로만 전달, 명령줄/환경변수/파일 기록 금지, `LogRedactor`(앱)·`redact` 목록(브리지) 이중 마스킹, 진단 보고서에서 제외, UI 마스킹 표시 |
| 원본 config.v3.toml | 평문 키(엔진 설계) | v2는 쓰지 않음, 가져오기 시 사용자 동의, 평문 잔존 안내 |
| localhost 서버 | 원본 Gradio가 0.0.0.0 바인딩(D-01) | 기본 경로 포트 없음(stdio). 레거시 모드만 서버 기동, 명시적 동의, 창 닫으면 종료, 상태 표시줄 경고 |
| 로컬 API 인증 | 다른 프로세스가 브리지 조작 | 브리지는 상속된 익명 파이프만 사용(네트워크·named pipe 없음) → 인증 불필요. 단일 인스턴스 활성화 named pipe는 현재 사용자 SID ACL + 경로 메시지만 허용(파일 경로 검증 후 추가 화면에 "제안"만) |
| 비정상 PDF | 파서 취약점, 거대 파일 | 엔진은 별도 프로세스(Job Object, 메모리 상한 옵션 `JOB_OBJECT_LIMIT_JOB_MEMORY` 기본 미설정·설정 화면 고급 옵션), 앱의 `PdfInspector`는 헤더/트레일러 일부만 읽음(최대 1MB 역방향 스캔), PDF.js는 스크립트 비활성 |
| 파일 경로 | 경로 조작, 예약어, 재분석 지점 | 모든 입력 경로 `Path.GetFullPath` 정규화, UNC/디바이스 경로(`\\?\`, `\\.\`) 거부, 출력 폴더가 설치 루트·엔진 폴더·시스템 폴더 내부면 거부(`IsSystemCriticalPath` 재사용), 쓰기 전 재분석 지점 검사 |
| ZIP 경로 탈출 | 업데이트·엔진·런타임 압축 | 기존 `UnsafeZipRegex` + 대상 경로 접두 검사 유지, 런타임 zip에도 적용, 해제 총량 상한(런타임 400MB, 엔진 기존 정책) |
| 재분석 지점 | 정리/삭제가 링크를 따라감 | 기존 `AssertNotReparsePoint`·`CalculateDirectorySizeSafe` 정책을 userdata·app·dotnet 삭제에도 적용, 재귀 삭제는 자체 구현(링크 미추적) |
| 사용자 파일 삭제 | 결과물·입력 손실 | 입력 원본은 읽기만. 결과 이동 시 대상 존재하면 이름 변경(`name (2).pdf`), 덮어쓰기는 확인 후. 기록 삭제 시 파일은 휴지통(`FileSystem.DeleteFile(UIOption.OnlyErrorDialogs, RecycleOption.SendToRecycleBin)`). 엔진 정리 전 `pdf2zh_files` 이동(D-02) |
| 업데이트 무결성 | 변조된 패키지 | 기존 SHA-256(Release digest/.sha256) + 신규 `app-files.json` 파일별 SHA-256 + 런타임 SHA-512(Microsoft releases.json 값, 매니페스트에 고정). 다운로드 호스트 허용 목록에 `builds.dotnet.microsoft.com` 추가(런타임 전용 URL 검증 함수 분리) |
| GitHub Asset 검증 | 자산 바꿔치기 | 자산명 정규식·크기·해시·`desktopAppVersion`·FileVersion 다중 일치(기존) + 매니페스트 해시 |
| 로그 민감정보 | 키·경로 | 마스킹 규칙(04 문서 13절), 진단 보고서 `<USER>` 치환(기존) |
| PDF 뷰어 | 외부 URL·스크립트 | 10 문서 4절(가상 호스트, CSP, 네비게이션 차단, 개발자 도구 비활성) |
| 레거시 WebUI 창 | 외부 이동 | 기존 Desktop.cs 네비게이션 제한 이식(해당 포트 localhost만) |
| 프로세스 권한 | 권한 상승 | 전 구성요소 asInvoker(매니페스트), 관리자 권한 불필요, 사용자별 설치(HKCU) |
| 공유 설정/캐시 | 다른 사용자 접근 | 모든 데이터 `%LOCALAPPDATA%`/`%USERPROFILE%` 하위(기본 ACL: 해당 사용자) |
| 동시성 | 업데이트·번역·제거 경합 | 아래 1.1 |

### 1.1 업데이트·번역·제거 간 동시성 보호 (v1.3.0 `IsTranslationBusy` 재검토 결과 반영)
- v1.3.0 판정: Gradio `queue_size`만 확인 → 처리 중 작업 미감지 가능, 오류 시 "바쁘지 않음"(fail-open). **신뢰 불가**로 결론.
- v2 `ActivityRegistry`(Lifecycle 공유 소스, net48/net10 공용):
  - 앱은 실행 중(Starting~Finalizing) 작업이 1개 이상이면 named mutex `Local\PDFMathTranslateDesktop.Activity.<installRootHash>`를 보유하고 `userdata\run\activity.json`(`{pid, jobs:[{id, state, since}], legacyWebUi: bool, updatedAt}`)을 갱신.
  - 레거시 WebUI 서버를 소유 중이면 동일하게 활동으로 간주(내부 작업 감지 불가 → 보수적).
  - `IActivityGate.EnsureIdle()`: mutex를 0ms로 획득 시도 → 실패하면 "작업 중" → 업데이트/엔진 변경/제거/복구 차단. 파일만 존재하고 mutex가 없으면 고아 상태로 판단하고 무시(크래시 후).
  - Updater·UninstallManager·RepairManager·StorageManager 정리 기능은 시작 시 `EnsureIdle` + 기존 `UpdateLock` 둘 다 요구.
  - 앱에서 업데이트 시작 순서: 대기열 일시중지 → EnsureIdle(실행 중이면 "완료 후 업데이트 예약" 또는 "취소 후 업데이트" 선택) → UpdateLock → Updater 실행 → 앱 종료.

## Part 2. 오류 처리 및 복구

공통 규칙: 사용자 메시지는 원인 + 조치 1문장. 개발자 로그에는 코드·예외·마스킹된 상세. 어떤 오류도 콘솔 창을 띄우지 않으며 앱을 종료시키지 않는다(치명적 시작 오류는 WPF 대화상자, 스텁 단계는 WinForms 대화상자).

| 코드 | 상황 | 사용자 메시지(요지) | 개발자 로그 | 재시도 | 자동 복구 | 사용자 조치 | 작업 상태 |
|---|---|---|---|---|---|---|---|
| `ENGINE_NOT_INSTALLED` | 활성 엔진 없음 | 번역 엔진이 설치되어 있지 않습니다 | active-engine.json 내용 | – | – | 엔진 관리에서 설치 | 시작 차단 |
| `ENGINE_INCOMPATIBLE` | 브리지 어댑터 없음/import 실패 | 이 엔진 버전은 새 화면에서 지원되지 않습니다 | 엔진/어댑터 버전, import 예외 | ✕ | – | 안정 버전 설치 또는 레거시 WebUI | Failed |
| `BRIDGE_START_FAILED` | python.exe 실행 실패 | 번역 엔진을 시작하지 못했습니다 | Win32 오류, 경로 | ✔ | 1회 | 복구(엔진 재설치) | Failed |
| `BRIDGE_START_TIMEOUT` | hello 미수신 | 번역 엔진 응답이 없습니다 | 경과, stderr 꼬리 | ✔ | 1회 | 재시도 | Failed |
| `BRIDGE_PROTOCOL_ERROR` | 잘못된 메시지/버전 | 엔진과 통신 중 오류가 발생했습니다 | 원문 줄(마스킹, 512자) | ✔ | – | 재시도·앱 업데이트 | Failed |
| `BRIDGE_CRASHED` | 예기치 않은 종료 | 번역 엔진이 예기치 않게 종료되었습니다 | 종료 코드, stderr 꼬리 | ✔ | – | 재시도·로그 | Failed |
| `ENGINE_STALLED` | 35분 무이벤트 | 번역이 오랫동안 진행되지 않았습니다 | 마지막 단계 | ✔ | – | 재시도·서비스 변경 | Failed |
| `PORT_IN_USE` | 레거시 포트 충돌 | 7860 포트를 다른 프로그램이 사용 중입니다 | 포트, 식별 결과 | ✔ | 빈 포트 제안 | 설정에서 포트 변경 | – |
| `LEGACY_SERVER_START_FAILED` | Gradio 기동 실패 | 원본 WebUI를 열 수 없습니다 | server 로그 경로 | ✔ | – | 로그 확인 | – |
| `AUTH_FAILED` | 401/403, invalid api key 패턴 | API 키가 올바르지 않거나 권한이 없습니다 | 엔진 오류 원문(마스킹) | ✕ | – | 설정에서 키 확인 | Failed |
| `RATE_LIMITED` | 429, rate limit 패턴 | 번역 서비스 요청 제한에 걸렸습니다 | 원문 | ✔ | – | QPS 낮춘 뒤 재시도 | Failed |
| `NETWORK_ERROR` | 연결/타임아웃/DNS | 네트워크에 연결할 수 없습니다 | 예외 형식 | ✔ | – | 연결 확인 후 재시도 | Failed |
| `INPUT_NOT_FOUND` | 원본 없음/변경 | 원본 PDF를 찾을 수 없습니다 | 경로 | ✕ | – | 파일 확인 | Failed(시작 전이면 등록 거부) |
| `INPUT_NOT_PDF` / `INPUT_CORRUPT` | 헤더 불일치, 엔진 파싱 실패 | PDF 파일이 손상되었거나 지원되지 않습니다 | 엔진 오류 | ✕ | – | 다른 파일·호환성 옵션 | Failed |
| `INPUT_ENCRYPTED` | 암호 PDF | 암호로 보호된 PDF입니다 | – | ✕ | – | 암호 해제 후 | Failed |
| `OUTPUT_NOT_PRODUCED` | finish에 경로 없음/파일 없음 | 결과 PDF가 생성되지 않았습니다 | result 원문 | ✔ | – | 옵션 확인 후 재시도 | Failed |
| `OUTPUT_MOVE_FAILED` | 이동 실패(잠금·권한) | 결과를 저장 폴더로 옮기지 못했습니다. 작업 폴더에 보관했습니다 | 예외 | ✔(이동만) | 3회 재시도 | 폴더 열기/다시 저장 | Completed(경고) |
| `DISK_FULL` | 여유 공간 부족(시작 전 점검·IOException HResult 0x70/0x27) | 저장 공간이 부족합니다 | 드라이브, 필요량 | ✔ | – | 공간 확보 | Failed/시작 차단 |
| `CANCELLED_BY_USER` | 사용자 취소 | 번역을 취소했습니다 | – | ✔ | – | – | Cancelled |
| `INTERRUPTED` | 앱/시스템 종료 | 앱이 종료되어 번역이 중단되었습니다 | 이전 상태 | ✔ | 결과 복구 시도 | 다시 번역 | Interrupted |
| `APP_UPDATE_FAILED` | 다운로드·검증·핸드셰이크 실패 | 앱 업데이트에 실패하여 이전 버전으로 복구했습니다 | update-state, app-updates.log | ✔ | 자동 롤백(기존) | 나중에 재시도 | – |
| `RUNTIME_PROVISION_FAILED` | .NET 런타임 다운로드/검증 실패 | 실행 구성요소를 설치하지 못했습니다. 기존 버전을 유지합니다 | URL, 해시 | ✔ | 무변경 보장 | 네트워크 확인 | – |
| `ENGINE_UPDATE_FAILED` | 엔진 설치/프로브 실패 | 엔진 업데이트에 실패하여 이전 엔진을 유지합니다 | 기존 로그 | ✔ | 자동 롤백(기존) | 재시도 | – |
| `ACTIVITY_BUSY` | 작업 중 업데이트/제거 시도 | 번역 작업이 진행 중입니다 | 활동 목록 | – | – | 완료 후 또는 취소 후 | – |
| `UNEXPECTED` | 분류 불가 | 예기치 않은 오류가 발생했습니다 | 전체 예외 | ✔ | – | 로그·진단 보고서 | Failed |

엔진 오류 분류(`EngineErrorClassifier`, 브리지와 앱 양쪽 동일 규칙 표 `error-patterns.json`): `error_type` + 메시지 정규식(예: `(?i)\b401\b|invalid.*api.?key|unauthorized` → AUTH_FAILED, `(?i)\b429\b|rate.?limit|too many requests` → RATE_LIMITED, `(?i)timed? ?out|connection (reset|refused|error)|name resolution` → NETWORK_ERROR, `(?i)password|encrypt` → INPUT_ENCRYPTED). 패턴은 앱 업데이트로 갱신, 단위 테스트로 고정.

### 2.1 복구 절차 요약
- 시작 시: (1) 스텁이 `update-state.json` 점검(Replacing/Verifying → Updater `--recover`) (2) 앱이 `DataMigrator` (3) `JobRecovery`(07 문서 8절) (4) 크래시 마커 → "이전 세션이 비정상 종료됨, 로그 보기" InfoBar.
- 앱 실행 불가 시: 루트 스텁이 런타임/앱 폴더 결손을 감지하면 WinForms 대화상자로 "복구"(Updater `--repair`) 또는 "이전 버전으로 복구"(`--rollback`) 제안. 스텁은 net48이므로 .NET 10 런타임이 손상되어도 동작.
