# 09. 사용자 설정 및 데이터 저장 구조

## 1. 책임 분리

| 데이터 | 소유 | 위치 | 형식 | 비고 |
|---|---|---|---|---|
| 앱 설정(언어, 테마, 기본 옵션, 출력 폴더, 동시 작업 수, 로그) | v2 앱 | `userdata\settings.json` | JSON(스키마 버전) | 원자적 쓰기(`.tmp` → `File.Replace`), `.bak` 1개 유지 |
| 번역 서비스 프로필(서비스 종류, 모델, base URL, QPS) | v2 앱 | `settings.json`의 `providers[]` | JSON | 비밀 제외 |
| API 키·토큰 | v2 앱 | `userdata\secrets.dat` | DPAPI(CurrentUser) + 엔트로피 | 아래 3절 |
| 작업·기록·결과 메타데이터 | v2 앱 | `userdata\jobs.db` | SQLite(WAL) | 아래 4절 |
| 용어집 | 사용자 | 사용자 지정 경로(관리 목록만 앱이 보관), 앱 내 생성분은 `userdata\glossaries\` | CSV(UTF-8) | 엔진 형식 그대로 |
| 엔진 설정 | 원본 엔진 | `%USERPROFILE%\.config\pdf2zh\config.v3.toml` | TOML | **v2는 쓰지 않음**. 읽기 전용 가져오기 |
| 엔진 번역 캐시 | 원본 엔진 | 엔진 기본 위치(BabelDOC/pdf2zh 캐시, `~/.cache/…` 등) | – | 앱은 관리하지 않음, 저장공간 화면에 "엔진 캐시(경로 표시)"만 |
| 엔진 상태 | 수명주기 | `runtime\active-engine.json` | JSON(format 1) | 기존 유지 |
| 앱 설치 영수증 | 수명주기 | `desktop-install.json` | JSON(format 3) | format 2 필드 유지 |
| 로그 | 앱/수명주기 | `userdata\logs\`(앱·작업), `<root>\logs\`(수명주기, 레거시 서버) | 텍스트 | 마스킹 |
| 임시 | 앱 | `userdata\jobs\<id>\`, `%TEMP%\pmt-*` | – | 시작 시 7일 지난 고아 폴더 정리(결과 PDF가 남아 있으면 정리하지 않고 "복구 가능 결과"로 표시) |
| 기능 캐시 | 앱 | `userdata\cache\capabilities-<engineTag>.json`, `describe-<engineTag>.json` | JSON | 엔진 변경 시 무효화 |
| UI 상태(창 크기, 열 너비, 최근 폴더) | 앱 | `userdata\ui-state.json` | JSON | 손상 시 무시 |

`userdata` 위치: 기본 `<installRoot>\userdata`. 개발/테스트는 환경변수 `PMT_USERDATA_ROOT` 또는 인자 `--userdata <path>`로 격리(테스트 필수).

## 2. `settings.json` 스키마 (v1)
```json
{
  "schemaVersion": 1,
  "ui": { "language": "ko", "theme": "System", "minimizeToTray": true, "notifyOnComplete": true },
  "translation": {
    "defaultLangIn": "en", "defaultLangOut": "ko",
    "defaultProviderProfileId": "…guid…",
    "defaultOptions": { /* TranslationOptions 부분 집합(08 문서) */ },
    "outputFolder": "%USERPROFILE%\\Documents\\PDFMathTranslate",
    "outputNaming": "EngineDefault",          // EngineDefault | Subfolder
    "conflictPolicy": "Rename",               // Rename | Overwrite(확인) | Skip
    "maxConcurrentJobs": 1,
    "autoStartQueue": true
  },
  "providers": [
    { "id": "…", "displayName": "SiliconFlow Free", "engineType": "SiliconFlowFree",
      "fields": { }, "secretRefs": { }, "qps": null, "poolMaxWorkers": null }
  ],
  "glossaries": [ { "id": "…", "name": "물리학", "path": "D:\\terms\\physics.csv", "enabledByDefault": false } ],
  "logging": { "level": "Information", "keepDays": 14 },
  "advanced": { "legacyWebUiPort": 7860, "keepJobWorkDirOnFailure": false, "bridgeStartTimeoutSec": 60 }
}
```
- 알 수 없는 필드는 보존(round-trip, `JsonExtensionData`).
- 검증 실패 필드는 기본값으로 대체하고 InfoBar로 알림, 원본은 `settings.invalid-<ts>.json`으로 보존.

## 3. 비밀 저장 (`ISecretStore`)
- 구현: `DpapiSecretStore` — `ProtectedData.Protect(UTF8(json), entropy=SHA256("PDFMathTranslate-Desktop/secrets/v1"), CurrentUser)`.
- 내용: `{ "<secretKey>": "<value>" }`, 키 형식 `provider/<profileId>/<fieldName>`.
- API: `Get(key)`, `Set(key, value)`, `Delete(key)`, `ListKeys()`(값 없이). 값은 `string`으로만 반환하고 `ToString`/로그에 노출 금지.
- UI는 저장된 키를 `••••••••1234`(마지막 4자)로만 표시, "표시" 버튼 없음(재입력만).
- 대안 검토: Windows Credential Manager(CredWrite) — 항목당 2.5KB 제한·열거 시 노출 범위가 넓어 기각. DPAPI 파일이 단순하고 백업·제거 정책을 통제하기 쉽다.
- 브리지 전달: `start` 메시지의 `secrets`로만(stdin 파이프). 명령줄·환경변수·파일에 쓰지 않는다.

## 4. SQLite 스키마 (`jobs.db`, `PRAGMA user_version = 1`)
```sql
CREATE TABLE jobs (
  id TEXT PRIMARY KEY,               -- JobId
  attempt INTEGER NOT NULL DEFAULT 1,
  parent_id TEXT NULL,               -- 재번역 원본
  state TEXT NOT NULL,               -- 07 문서 상태
  priority INTEGER NOT NULL DEFAULT 0,
  input_path TEXT NOT NULL,
  input_size INTEGER, input_mtime TEXT, input_page_count INTEGER NULL,
  output_folder TEXT NOT NULL,
  engine_tag TEXT NOT NULL, babeldoc_version TEXT, bridge_version TEXT,
  provider_profile_id TEXT, provider_engine_type TEXT, provider_display_name TEXT,
  options_json TEXT NOT NULL,        -- 비밀 제외 스냅샷
  enqueued_at TEXT NOT NULL, started_at TEXT, finished_at TEXT,
  progress_overall REAL, progress_stage TEXT,
  error_code TEXT, error_message TEXT, error_detail TEXT,
  token_usage_json TEXT, total_seconds REAL
);
CREATE INDEX ix_jobs_state ON jobs(state);
CREATE INDEX ix_jobs_finished ON jobs(finished_at DESC);
CREATE TABLE job_outputs (
  job_id TEXT NOT NULL REFERENCES jobs(id) ON DELETE CASCADE,
  kind TEXT NOT NULL,                -- Mono | Dual | MonoNoWatermark | DualNoWatermark | AutoGlossary
  path TEXT NOT NULL, size INTEGER, sha256 TEXT NULL,
  PRIMARY KEY(job_id, kind)
);
CREATE TABLE job_glossaries ( job_id TEXT NOT NULL, glossary_path TEXT NOT NULL );
```
- 기록 삭제는 DB 행만 삭제(결과 파일 삭제는 별도 확인 + 휴지통 이동 `FileSystem.DeleteFile(..., RecycleBin)`).
- DB 손상 시: `jobs.db`를 `jobs.corrupt-<ts>.db`로 이름 변경 후 새로 생성, 사용자 알림(결과 파일은 영향 없음).

## 5. 원본 `config.v3.toml`과의 관계
- v2는 **읽기만** 한다. 최초 실행 마법사와 설정 화면에 "기존 WebUI 설정 가져오기" 제공:
  - 브리지 `--mode import-config`가 엔진 자체 `tomlkit`으로 파일을 읽어 `{lang_in, lang_out, qps, 선택된 서비스, 서비스별 비밀이 아닌 필드, 비밀 필드 존재 여부}`를 반환.
  - 사용자가 체크한 항목만 가져오며, API 키는 "가져오기 동의" 시에만 브리지가 값을 반환 → 즉시 DPAPI 저장 → 메모리 폐기.
  - 원본 파일은 수정·삭제하지 않는다. 가져온 뒤 "원본 파일에 키가 평문으로 남아 있음"을 알리고 원본 WebUI 설정에서 지우는 방법을 안내(앱이 대신 지우지 않음).
- 레거시 WebUI 모드는 원본 설정을 그대로 사용(자체 설정과 동기화하지 않음, 화면에 명시).

## 6. 마이그레이션 정책
- `settings.json` `schemaVersion`, `jobs.db` `user_version`, `secrets.dat` 헤더 버전 각각 관리.
- 마이그레이션은 앱 시작 시 `DataMigrator`가 순차 함수(`V1ToV2(...)`)로 수행, 실행 전 `userdata\backups\<ts>\`에 복사본(비밀 제외 시 비밀 파일도 복사—DPAPI이므로 안전).
- 하위 버전 앱이 상위 스키마를 만나면 **읽기 전용 모드**로 열고 쓰지 않는다(롤백 안전).
- v1.3.0 → v2.0.0: 앱 설정이 없으므로 신규 생성. v1.3.0 결과물(`runtime\versions\*\pdf2zh\pdf2zh_files\`)은 "이전 번역 결과" 항목으로 기록 화면에서 조회만 가능하게 인덱싱(이동하지 않음). 엔진 정리 시 v2 `StorageManager`가 이 폴더를 `userdata\legacy-results\<tag>\`로 먼저 이동(D-02 해결).

## 7. 보존·삭제 정책 요약
| 작업 | settings | secrets | jobs.db | 결과 PDF | config.v3.toml |
|---|---|---|---|---|---|
| 앱 업데이트/롤백 | 보존 | 보존 | 보존 | 보존 | 보존 |
| 엔진 변경/정리 | 보존 | 보존 | 보존 | 보존(이동) | 보존 |
| 제거(앱만) | 보존 | 보존 | 보존 | 보존 | 보존 |
| 제거(앱+엔진) | 보존 | 보존 | 보존 | 보존 | 보존 |
| 제거(사용자 지정 전체) | 선택 | 선택(경고) | 선택 | 선택(기본 보존) | **항상 보존** |
