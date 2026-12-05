# 07. 번역 작업 관리 및 상태 머신

## 1. 확정 상태 (엔진 인터페이스로 실제 구분 가능한 것만)

| 상태 | 의미 | 판정 근거 |
|---|---|---|
| `Queued` | 대기열 등록 완료(입력 검증 통과) | 앱 내부 |
| `Starting` | 브리지 프로세스 기동 ~ `hello` 수신 + `start` 전송 | 앱 내부 + 브리지 `hello` |
| `Running` | 엔진 번역 진행 중. 하위 표시로 `stage`(BabelDOC 단계명), `part` | 첫 `progress`/`stage_summary` 이벤트 |
| `Finalizing` | `result` 수신 후 결과 파일 검증·출력 폴더 이동 | 브리지 `result` |
| `Completed` | 결과 파일 1개 이상 확보 | 앱 내부 |
| `CancelRequested` | 사용자가 취소, 브리지에 `cancel` 전송, 유예 대기 | 앱 내부 |
| `Cancelled` | 취소 확인(`cancelled` 이벤트) 또는 유예 만료 후 강제 종료 | 브리지/Job |
| `Failed` | 엔진 오류, 브리지 비정상 종료, 결과 없음, 디스크 부족 등 | `error` 이벤트, 종료 코드 |
| `Interrupted` | 앱 비정상 종료/재부팅으로 실행 상태가 끊긴 작업(재시작 시 감지) | DB 상태가 활성인데 실행 주체 없음 |

> 기획의 `Created`, `Preparing`, `Translating`, `GeneratingOutput`은 다음처럼 대응한다: Created → 저장 전 메모리 상태(영속화하지 않음), Preparing → `Starting`, Translating/GeneratingOutput → `Running`의 **stage 표시**(예: "Typesetting", "Save PDF")로만 구분. 엔진이 별도 상태 신호를 주지 않으므로 독립 상태로 만들지 않는다.

## 2. 상태 전이

```mermaid
stateDiagram-v2
  [*] --> Queued: Enqueue(검증 통과)
  Queued --> Starting: 슬롯 확보
  Queued --> Cancelled: Cancel
  Starting --> Running: 첫 진행 이벤트
  Starting --> Failed: 기동 실패/hello 비호환/타임아웃(60s)
  Starting --> CancelRequested: Cancel
  Running --> Finalizing: result
  Running --> Failed: error / 프로세스 종료 / 무이벤트 타임아웃
  Running --> CancelRequested: Cancel
  CancelRequested --> Cancelled: cancelled 이벤트 또는 유예(10s) 만료 후 Job 종료
  CancelRequested --> Finalizing: 취소 직전 result 도착(결과 보존)
  Finalizing --> Completed: 결과 검증·이동 성공
  Finalizing --> Failed: 결과 없음/이동 실패(디스크 등)
  Running --> Interrupted: (앱 재시작 시 감지)
  Starting --> Interrupted: (앱 재시작 시 감지)
  CancelRequested --> Interrupted: (앱 재시작 시 감지)
  Finalizing --> Interrupted: (앱 재시작 시 감지)
  Failed --> Queued: Retry(새 시도 번호)
  Cancelled --> Queued: Retry
  Interrupted --> Queued: Retry
  Completed --> [*]
```

전이 규칙은 `JobStateMachine.TryTransition(from, trigger, out to)` 순수 함수로 구현하고 표 기반 단위 테스트(14 문서 UT-SM-*)로 전부 검증한다. 허용되지 않은 전이는 무시 + 경고 로그.

## 3. 작업 데이터
- `JobId`: `yyyyMMdd-HHmmss-<6자리 base32 난수>` (정렬 가능, 사람이 읽을 수 있음).
- `Attempt`: 재시도마다 +1. 재시도는 **새 실행이며 이어서 번역이 아니다**. UI 문구: "다시 번역(처음부터)". 엔진 번역 캐시로 일부 문장은 빨라질 수 있음을 도움말에만 기재(보장하지 않음).
- 입력 문서: 원본 경로를 그대로 사용(복사하지 않음). 시작 직전 존재·크기·수정시각을 재확인하여 변경 시 경고. 경로에 비ASCII 문자가 있어도 그대로 전달(브리지가 UTF-8 처리).
- 작업 폴더: `userdata\jobs\<jobId>\` = `out\`(엔진 출력 대상), `job.log`. 완료 후 결과를 사용자 출력 폴더로 **이동**(같은 볼륨이면 rename, 아니면 복사+검증+삭제). 실패/취소 시 `out\` 정리(옵션: 디버그 보존).
- 옵션 스냅샷: 작업 생성 시점의 `TranslationOptions` + `ProviderProfileId` + 엔진 태그를 JSON으로 저장(비밀 제외) → "동일 설정으로 재번역"에 사용.

## 4. 대기열 정책
- 기본 순차 실행(`MaxConcurrentJobs = 1`). 설정에서 2까지 허용(경고: 서비스 요청 제한·메모리).
- 정렬 키: `(Priority desc, EnqueuedAt asc)`. 우선순위 변경·"맨 위로"는 `Queued` 상태에서만.
- 대기열 일시중지(새 작업 시작 보류)는 지원: 실행 중 작업은 계속. (엔진 작업 자체의 일시정지는 미지원)
- 엔진 변경/앱 업데이트 요청 시 대기열은 자동 일시중지, 실행 중 작업이 있으면 차단(12 문서).

## 5. 진행률 수집
- 브리지가 BabelDOC 이벤트를 정규화: `{stage, stageIndex, stageCount, stageCurrent, stageTotal, overall(0~100), partIndex, totalParts}`.
- `overall`은 엔진 계산값을 그대로 표시(단조 증가가 아닐 수 있어 UI는 `max(이전, 현재)`로 표시하되 저장은 원값).
- ETA: 최근 60초 `overall` 증가율 기반 추정, 증가가 3분 이상 없으면 "계산 중"으로 표시. "예상"임을 명시.
- 진행 저장: DB에는 2초에 1회, 상태 전이 시 즉시.

## 6. 취소
1. `CancelRequested` 기록 → 브리지 stdin에 `{"type":"cancel"}`.
2. 브리지: 번역 태스크 `cancel()` → 엔진이 하위 프로세스에 취소 신호 → `cancelled` 이벤트 후 종료(엔진 내부 최대 약 3초 대기 후 kill).
3. 앱: 10초 유예 후에도 종료되지 않으면 `TerminateJobObject`.
4. `Cancelled` 기록, `out\` 정리. 취소 직전에 `result`가 도착했다면 결과를 보존하고 `Completed` 처리(사용자에게 "취소 전에 완료됨" 안내).

## 7. 실패·재시도
- 자동 재시도 없음(번역 서비스 비용·요청 제한 고려). 단, **기동 단계 오류 중 `retryable` 표시된 것(BRIDGE_START_TIMEOUT 등)은 1회 자동 재시도**.
- 수동 재시도: `Failed/Cancelled/Interrupted`에서 가능, 같은 옵션 스냅샷 사용, 사용자 옵션 수정 후 재시도("설정 변경 후 재번역")도 제공.

## 8. 복구 (앱 강제 종료 / 시스템 재시작)
- 시작 시 `JobRecovery.Run()`:
  1. DB에서 상태가 `Starting/Running/CancelRequested/Finalizing`인 작업 조회.
  2. 해당 작업의 브리지 프로세스는 `KILL_ON_JOB_CLOSE`로 이미 종료됨(앱 종료와 함께). 확인 불가 시에도 실행 주체가 없으므로 `Interrupted`로 전이.
  3. `Finalizing`이었고 `out\`에 결과 PDF가 있으면 "결과 복구" 시도(크기>0, `%PDF-` 헤더) → 성공 시 `Completed`(복구됨 표시).
  4. `Queued` 작업은 그대로 유지하되 **대기열은 일시중지 상태로 시작**하고 "N개의 대기 작업이 있습니다. 재개할까요?" 안내(무인 재시작으로 과금 방지).
- 기록 DB는 WAL 모드, 상태 전이마다 트랜잭션 → 재부팅 후에도 기록 보존.

## 9. 이벤트 흐름 (취소 포함)

```mermaid
sequenceDiagram
  participant UI as QueueViewModel
  participant JC as JobCoordinator
  participant BS as BridgeSession
  participant PY as pmt_bridge
  UI->>JC: Cancel(jobId)
  JC->>JC: Running → CancelRequested (DB)
  JC->>BS: RequestCancelAsync(10s)
  BS->>PY: {"type":"cancel"}
  alt 협조적 종료
    PY-->>BS: {"type":"cancelled"}
    PY-->>BS: (프로세스 종료, exit 0)
  else 유예 만료
    BS->>BS: TerminateJobObject
  end
  BS-->>JC: Exited(cancelled)
  JC->>JC: CancelRequested → Cancelled, out\ 정리
  JC-->>UI: JobStateChanged
```
