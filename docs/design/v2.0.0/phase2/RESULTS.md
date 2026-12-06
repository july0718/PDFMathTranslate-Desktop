# Phase 2 구현 및 검증 결과 (백엔드 연동 계층)

- 실행일: 2026-12-06 · 브랜치 `develop/v2.0.0` (Phase 1 기준 커밋 `1cf912f`)
- 격리 개발 루트: `<repo>\.devenv\` (`PMT_DEV_ROOT`로 재지정 가능, `.git/info/exclude` 제외)
- 실엔진: `.devenv\runtime\versions\v2.10.2\pdf2zh\` (Python `3.13.3`, `pdf2zh_next 2.10.2`, `BabelDOC 0.7.1`) + `.devenv\home\`

## 1. 커밋 이력 (`[v2 Phase 2]`)

| 순서 | 커밋 | 요약 | 검증 |
|---|---|---|---|
| 1 | `d6e8453` | `[v2 Phase 2] extract JobObjectProcess and add dual-target Lifecycle.Tests` — `ServerJob` → `JobObjectProcess` 추출, `Lifecycle.Tests` `net48;net10.0-windows` 다중 타깃 및 `JsonCompat` 교차 호환 테스트 | `dotnet build` 0 경고/0 오류, `Lifecycle.Tests` `net48` 14/14 + `net10.0-windows` 14/14, LEG-01~06 PASS |
| 2 | `a67b9ab` | `[v2 Phase 2] implement backend/pmt_bridge and Python Bridge.Tests` — `pmt_bridge.py`, `protocol.py`, `redact.py`, `error_patterns.json`, `adapters/pdf2zh_next_2_10.py`, `tests/Bridge.Tests/test_bridge.py` | Python `Bridge.Tests` 8/8 OK, LEG-01~06 PASS |
| 3a | `a6549ed` | `[v2 Phase 2] add EngineErrorClassifier, LogRedactor, UT-ERR-01, and UT-SEC-01` — 공유 `error_patterns.json` 내장 리소스 기반 `EngineErrorClassifier`, `LogRedactor`, `UT-ERR-01` 30종, `UT-SEC-01` | `Core.Tests` 33/33, `Infrastructure.Tests` 1/1, `Lifecycle.Tests` 14+14, LEG-01~06 PASS |
| 3b | `15e2dfb` | `[v2 Phase 2] implement Infrastructure/Backend and C# IT-BR-01 tests` — `PythonBridgeBackend`, `BridgeSession`, `BridgeProcessLauncher`, `JsonLinesChannel`(F-01 BOM-free UTF-8), `BridgeMessages`, Fake 엔진 기반 C# `IT-BR-01` | `Infrastructure.Tests` 5/5, 전체 `dotnet test` PASS, LEG-01~06 PASS |
| 4 | `56dad85` | `[v2 Phase 2] add RealEngine integration tests (IT-BR-02~09) and CI bridge test steps` — `tests/Integration` (`[Trait("Category","RealEngine")]`), `Run-RealEngineTests.ps1`, `.github/workflows/release.yml` CI 보강, `PeakMemory` 부동소수점 역직렬화 및 `result` 경로 마스킹 분리 수정 | `Bridge.Tests` 8/8, CI `dotnet test` 66/66, 실엔진 `IT-BR-02~09` 6/6 PASS, LEG-01~06 PASS |

## 2. `Backend.cs` → `JobObjectProcess` 교체 전후 플래그 비교

| 항목 | 변경 전 (`Backend.ServerJob`) | 변경 후 (`JobObjectProcess`) | 비고 |
|---|---|---|---|
| 레거시 서버 `CreateProcess` 플래그 | `CREATE_NO_WINDOW (0x08000000) \| CREATE_UNICODE_ENVIRONMENT (0x00000400) \| CREATE_SUSPENDED (0x00000004)` | **동일** (`CREATE_NO_WINDOW \| CREATE_UNICODE_ENVIRONMENT \| CREATE_SUSPENDED`) | F-07 경합 제거(`AssignProcessToJobObject` → `ResumeThread`) 기존 구현 보존 |
| 레거시 서버 Job 제한 플래그 | `JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE` **미설정** (핸들 닫힘 시 detach, 명시적 `Stop`만 종료) | **동일** (`killOnJobClose: false`) | `LEG-01`(dispose leaves server online / explicit stop) 및 `LEG-06`(콘솔 창 0건)으로 동일 동작 검증 완료 |
| 브리지 `StartWithPipes` (신규) | 없음 | `CREATE_NO_WINDOW \| CREATE_UNICODE_ENVIRONMENT \| CREATE_SUSPENDED` + `JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE (0x00002000)` + 익명 파이프(`CreatePipe`) | 호스트 비정상 종료 시 브리지·엔진 워커 즉시 소멸(F-07) |

## 3. 테스트 결과

### 3.1 단위·교차 호환·Fake 엔진 통합 테스트 (CI 자동 실행 대상)
| 테스트 | 결과 | 상세 |
|---|---|---|
| `Lifecycle.Tests` (`net48`) | **PASS (14/14)** | `UT-VER-01` 8건 + `JsonCompat` 2건 + `JsonCompatCrossTargetTests` 4건(`net48`↔`net10` 양방향, `\uXXXX` 한글 이스케이프·정수/long/실수/불리언/배열/중첩 객체) |
| `Lifecycle.Tests` (`net10.0-windows`) | **PASS (14/14)** | 동일 14건 양방향 교차 검증 통과 |
| `Core.Tests` (`net10.0`) | **PASS (33/33)** | `UT-ERR-01` 30종 오류 패턴 + unknown + 도메인 계약 2건 |
| `Infrastructure.Tests` (`net10.0-windows`) | **PASS (5/5)** | `UT-SEC-01`(비밀/경로 마스킹) + C# `IT-BR-01` 4건(selftest/describe/fixture import-config, 번역·진행·F-03 중복 제거, 취소, AuthFailed·비밀 비노출) |
| `tests/Bridge.Tests` (Python `unittest`) | **PASS (8/8)** | `selftest`, `describe`(F-03/F-04 제외), fixture `import-config`, `serve`(F-01 BOM 무시·F-08 stdout 격리·F-03 중복 제거), F-02 프로토콜 오류(exit 2), `AUTH_FAILED` 마스킹(exit 4), 취소(exit 0), 비호환 엔진(exit 3) |
| `LEG-01~06` | **PASS** | 커밋 1, 2, 3a, 3b, 4 전 커밋에서 전수 통과 |

- `import-config` 테스트는 임시 폴더의 가짜 fixture TOML만 사용했으며, 실제 `%USERPROFILE%\.config\pdf2zh\config.v3.toml`은 어떤 테스트에서도 읽지 않았다(해시 비교만 수행).

### 3.2 실엔진 통합 테스트 (`IT-BR-02~09`, `.devenv\runtime` + `.devenv\home`)
| 테스트 ID | 결과 | 측정 / 근거 |
|---|---|---|
| `IT-BR-02` (`selftest`) | **PASS** | 4 s (< 60 s), `Healthy`, `engineVersion=2.10.2`, `babeldocVersion=0.7.1`, `adapter=pdf2zh_next_2_10`, `supportsPauseResume=false` |
| `IT-BR-03` (1페이지 실번역) | **PASS** | 27 s, SiliconFlowFree + 생성 영문 예문 1p, mono/dual PDF 정상 생성(크기 > 0), 진행 이벤트 수신, 잔존 python 0 |
| `IT-BR-04` (20페이지 취소) | **PASS** | 18 s(전체), 첫 `progress` 수신 후 취소 요청 → 10 s 유예 내 종료, 잔존 python 0 |
| `IT-BR-05` (호스트 강제 종료 시 Job 정리) | **PASS** | 23 s(전체), 진행 중 세션/Job 강제 종료 후 잔존 `python`/`pythonw` **0개**. *참고: "재시작 시 Interrupted 상태 복구"는 Phase 4(`JobRecovery`·`SqliteJobStore`)에서 검증한다.* |
| `IT-BR-06` (잘못된 OpenAI 키 오류 매핑) | **PASS** | 10 s, 가짜 키 `sk-invalid-phase2-test` + 생성 예문 1p → `ErrorCode.AuthFailed` 매핑, 오류 상세 및 `job.log`에 키 원문 0회 등장 |
| `IT-BR-07` (무콘솔) | **PASS** | `IT-BR-03` 전 과정 동안 `ConsoleWindowClass`/`PseudoConsoleWindow`/`CASCADIA_HOSTING_WINDOW_CLASS` 신규 창 **0건** |
| `IT-BR-08` (`config.v3.toml` 불변) | **PASS** | 전후 SHA-256 동일: `abd93a9f8a671c749c760795dadda0526775fded4312f1e39813761d3f4dacdc` |
| `IT-BR-09` (`describe` 스키마) | **PASS** | 10 s, `v2.10.2`에서 24개 이상 서비스·필드 추출, `watermark_output_mode`(F-03)·`table_model`(F-04) 제외 확인 |

### 3.3 실엔진 검증 중 발견·수정한 사항
1. BabelDOC `0.7.1`의 `peak_memory_usage`가 부동소수점으로 직렬화되어 `BridgeFrame.PeakMemory`(`long?`) 역직렬화가 실패함 → `double?`로 수정 후 반올림 매핑.
2. `protocol.py`에서 `USERPROFILE` 치환을 전체 프레임에 적용하면 운영 환경에서 `result` 프레임의 출력 파일 경로가 `<USER>`로 오염될 수 있음 → 비밀 마스킹(`mask_secrets`)은 전 프레임 적용, 사용자 경로 마스킹(`mask`)은 `log`/`error` 프레임에만 적용하도록 분리.

### 3.4 미실행 항목
- **원격 GitHub Actions CI 실행**: 사용자 승인 전 `git push` 금지 규칙에 따라 미실행. `.github/workflows/release.yml`에 `actions/setup-python@v5`(Python 3.13), `tests/Bridge.Tests` 실행, `dotnet test --filter "Category!=RealEngine"`(실엔진 제외)를 반영했고, `Publish GitHub Release` 가드(`github.event_name == 'push' && startsWith(github.ref, 'refs/tags/v') && !contains(github.ref_name, 'phase')`)는 그대로 유지했다.

## 4. 보호 대상 확인
- `%USERPROFILE%\.config\pdf2zh\config.v3.toml` SHA-256: `abd93a9f8a671c749c760795dadda0526775fded4312f1e39813761d3f4dacdc` (전후 동일, 무변경)
- 운영 설치본 `%LOCALAPPDATA%\PDFMathTranslate-Desktop\`, HKCU 운영 레지스트리, 운영 바로가기 무변경.
- `.devenv\` 미커밋(`.git/info/exclude` 유지).
