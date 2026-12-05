# 08. 백엔드 연동 인터페이스 명세

두 계층의 계약을 정의한다.
- **A. 앱 내부 C# 계약** (`PDFMathTranslate.Core`): UI/서비스가 의존.
- **B. 브리지 프로토콜 v1** (`pmt_bridge.py` ↔ `PythonBridgeBackend`): 프로세스 간 JSON Lines.

직렬화 공통: JSON은 camelCase, enum은 문자열, 시간은 ISO-8601 UTC(`DateTimeOffset`), 경로는 절대 경로 문자열(정규화된 Windows 경로). `System.Text.Json` source generator 사용.

---

## A. C# 계약

### A.1 `ITranslationBackend`
```csharp
public interface ITranslationBackend
{
    EngineDescriptor Engine { get; }                         // 태그, exe 경로, python 경로
    Task<BackendCapabilities> GetCapabilitiesAsync(bool refresh, CancellationToken ct);
    Task<EngineHealthStatus> CheckHealthAsync(CancellationToken ct);       // 브리지 --selftest
    Task<ProviderSchema> DescribeProvidersAsync(CancellationToken ct);      // 서비스별 필드 스키마
    Task<LegacyConfigImport> ImportLegacyConfigAsync(string tomlPath, CancellationToken ct);
    Task<ITranslationSession> StartTranslationAsync(TranslationRequest request, CancellationToken ct);
}
public interface ITranslationSession : IAsyncDisposable
{
    string JobId { get; }
    IAsyncEnumerable<BackendEvent> ReadEventsAsync(CancellationToken ct);
    Task RequestCancelAsync(TimeSpan grace, CancellationToken ct);
    Task<int> WaitForExitAsync(CancellationToken ct);
}
public abstract record BackendEvent;
public sealed record ProgressEvent(TranslationProgress Progress) : BackendEvent;
public sealed record LogEvent(LogLevel Level, string Message) : BackendEvent;       // 마스킹 후
public sealed record ResultEvent(TranslationResult Result) : BackendEvent;
public sealed record ErrorEvent(TranslationError Error) : BackendEvent;
public sealed record CancelledEvent : BackendEvent;
public sealed record ExitedEvent(int ExitCode, bool KilledByHost) : BackendEvent;
```
`BackendFactory.Create(EngineDescriptor)`가 엔진 태그에 맞는 구현을 반환한다. v2.0.0에는 `PythonBridgeBackend` 하나(+ 브리지 실패 시 Phase 0 결정에 따른 `CliFallbackBackend`, 선택).

### A.2 데이터 계약

#### `TranslationRequest`
| 필드 | 형식 | 필수 | 기본값 | 범위/검증 | 오류 |
|---|---|---|---|---|---|
| `jobId` | string | ✔ | – | `^\d{8}-\d{6}-[a-z2-7]{6}$` | ARG_INVALID |
| `inputPath` | string | ✔ | – | 절대경로, 존재, 확장자 `.pdf`(대소문자 무시), 파일 헤더 `%PDF-`, 크기 > 0, 재분석 지점 아님 | INPUT_NOT_FOUND / INPUT_NOT_PDF |
| `workDir` | string | ✔ | `userdata\jobs\<id>\out` | 앱이 생성, 쓰기 가능, 빈 폴더 | IO_* |
| `options` | TranslationOptions | ✔ | – | 아래 | OPTIONS_INVALID |
| `provider` | TranslationProviderConfig | ✔ | – | 아래 | PROVIDER_INVALID |
| `termProvider` | TranslationProviderConfig? | | null(=주 서비스) | | |
| `secrets` | IReadOnlyDictionary<string,string> | | {} | 메모리로만 전달, 직렬화 금지(`[JsonIgnore]`, 로그 금지) | |

#### `TranslationOptions`
| 필드 | 형식 | 기본값 | 범위/검증 | 엔진 매핑(v2.10.2) |
|---|---|---|---|---|
| `langIn` | string | `en` | 엔진 언어 목록에 존재 | `translation.lang_in` |
| `langOut` | string | `ko` | 동일, `langIn`과 달라야 함(경고만) | `translation.lang_out` |
| `pages` | string? | null(전체) | `^\s*\d+(\s*-\s*\d*)?(\s*,\s*\d+(\s*-\s*\d*)?)*\s*$`, 1-base, 문서 페이지 수 이내(알 때) | `pdf.pages` |
| `outputMono` | bool | true | mono/dual 중 최소 하나 true | `pdf.no_mono = !` |
| `outputDual` | bool | true | | `pdf.no_dual = !` |
| `dualTranslateFirst` | bool | false | | `pdf.dual_translate_first` |
| `useAlternatingPagesDual` | bool | false | | `pdf.use_alternating_pages_dual` |
| `watermarkMode` | enum `Watermarked/NoWatermark/Both` | Watermarked | 내부 호환 필드(F-03: BabelDOC 0.7.1에서 워터마크 미적용, UI 비노출) | `pdf.watermark_output_mode` |
| `qps` | int | 4 | 1~100 | `translation.qps` |
| `poolMaxWorkers` | int? | null | 1~1000 | `translation.pool_max_workers` |
| `ignoreCache` | bool | false | | `translation.ignore_cache` |
| `customSystemPrompt` | string? | null | ≤ 8,000자 | `translation.custom_system_prompt` |
| `glossaryPaths` | string[] | [] | 각 파일 존재, CSV 헤더 `source,target[,tgt_lng]` | `translation.glossaries`(쉼표 결합; 경로에 쉼표 있으면 작업 폴더로 복사 후 전달) |
| `autoExtractGlossary` | bool | true | | `translation.no_auto_extract_glossary = !` |
| `saveAutoExtractedGlossary` | bool | false | | `translation.save_auto_extracted_glossary` |
| `minTextLength` | int? | 엔진 기본 | 0~1000 | `translation.min_text_length` |
| `primaryFontFamily` | string? | null | 엔진 허용값(`serif/sans-serif/script` 등, describe로 수신) | `translation.primary_font_family` |
| `onlyIncludeTranslatedPage` | bool | false | | `pdf.only_include_translated_page` |
| `maxPagesPerPart` | int? | null(자동 권장: 300p 초과 문서에 100 제안) | 1~10,000 | `pdf.max_pages_per_part` |
| `translateTableText` | bool | false | (F-04: `table_model`은 BabelDOC 0.7.1에서 deprecated/무시되므로 UI 비노출) | `pdf.translate_table_text` |
| `skipScannedDetection` / `ocrWorkaround` / `autoEnableOcrWorkaround` | bool | 엔진 기본 | | `pdf.*` |
| `enhanceCompatibility` / `skipClean` / `disableRichTextTranslate` | bool | false | | `pdf.*` |
| `splitShortLines` + `shortLineSplitFactor` | bool / double | false / 엔진 기본 | 0.1~1.0 | `pdf.*` |
| `formularFontPattern` / `formularCharPattern` | string? | null | 정규식 컴파일 가능(.NET 검사 + 엔진 오류 매핑) | `pdf.*` |
| `mergeAlternatingLineNumbers` / `removeNonFormulaLines` | bool | true | | `pdf.no_* = !` |
| `nonFormulaLineIouThreshold` / `figureTableProtectionThreshold` | double? | 엔진 기본 | 0~1 | `pdf.*` |
| `skipFormulaOffsetCalculation` | bool | false | | `pdf.*` |
| `rpcDoclayout` | string? | null | URL(http/https) | `translation.rpc_doclayout` |
| `extra` | Dictionary<string, JsonElement> | {} | 고급 사용자용 엔진 원시 필드(`section.field`), describe로 받은 필드명만 허용 | 그대로 |

`TranslationOptionsValidator`(Core, 순수 함수)가 위 규칙을 검사하고 `ValidationResult{field, messageKey}` 목록을 반환한다. 엔진 기본값은 `describe` 응답으로 받아 UI 초기값에 사용한다(하드코딩 최소화).

#### `TranslationProviderConfig`
| 필드 | 형식 | 필수 | 설명 |
|---|---|---|---|
| `profileId` | Guid | ✔ | 앱의 서비스 프로필 ID |
| `engineType` | string | ✔ | 엔진의 `translate_engine_type` (예: `SiliconFlowFree`, `OpenAI`) — describe 목록에 존재해야 함 |
| `fields` | Dictionary<string, JsonElement> | ✔ | 비밀이 아닌 필드(모델명, base_url 등). 필드명은 describe 스키마 기준 |
| `secretRefs` | Dictionary<string, string> | | 비밀 필드명 → `ISecretStore` 키 |
| `qpsOverride` / `poolMaxWorkersOverride` | int? | | 서비스별 요청 제한 |

#### `TranslationProgress`
| 필드 | 형식 | 설명 |
|---|---|---|
| `stage` | string | BabelDOC 단계명(원문). UI는 `StageNameLocalizer`로 번역, 미등록 이름은 원문 표시 |
| `stageIndex` / `stageCount` | int? | stage_summary 기준 |
| `stageCurrent` / `stageTotal` | int | 단위는 단계마다 다름(페이지 단위로 표시 금지) |
| `overall` | double | 0~100 |
| `partIndex` / `totalParts` | int | 분할 번역 시 |
| `timestamp` | DateTimeOffset | 수신 시각 |

#### `TranslationResult`
| 필드 | 형식 | 설명 |
|---|---|---|
| `monoPath` / `dualPath` | string? | 엔진 결과(작업 폴더 내). F-03: BabelDOC 0.7.1에서 `no_watermark_*` 경로가 일반 경로와 동일할 수 있으므로 결과 매핑 시 중복 경로를 제거 |
| `autoGlossaryPath` | string? | 자동 추출 용어집 |
| `totalSeconds` | double | |
| `peakMemoryBytes` | long? | |
| `tokenUsage` | TokenUsage? | `{main{total,prompt,completion,cacheHitPrompt}, term{…}}` |
| `finalPaths` | 이동 후 경로 목록 | `Finalizing`에서 채움 |

#### `TranslationError`
| 필드 | 형식 | 설명 |
|---|---|---|
| `code` | `ErrorCode` enum | 12 문서 오류 코드표 |
| `messageKey` | string | 사용자 메시지 리소스 키 |
| `engineErrorType` | string? | 엔진 `error_type`(BabeldocError 등) |
| `detail` | string | 개발자용(마스킹 완료), UI "자세히"에서만 표시 |
| `retryable` | bool | |
| `suggestedAction` | enum | `None/Retry/CheckApiKey/ChangeProvider/FreeDiskSpace/OpenLegacyWebUi/ReinstallEngine` |

#### `BackendCapabilities`
| 필드 | 형식 | 설명 |
|---|---|---|
| `protocolVersion` | int | 브리지 프로토콜(1) |
| `bridgeVersion` | string | 브리지 스크립트 버전(앱 버전과 동일) |
| `engineVersion` / `babeldocVersion` | string | import 결과 실제 버전 |
| `adapter` | string | 사용된 어댑터 id(예: `pdf2zh_next_2_10`) |
| `supportsCancel` / `supportsStructuredProgress` / `supportsTokenUsage` / `supportsGlossary` / `supportsAutoGlossary` / `supportsWatermarkBoth` / `supportsPartSplit` / `supportsTableTranslation` | bool | |
| `supportsPauseResume` | bool | 항상 false(현재 엔진) |
| `languages` | `[{code, name}]` | 엔진 언어 목록(가능 시, 없으면 앱 내장 목록) |
| `optionFields` | `[{section, name, type, default, description}]` | 엔진 설정 필드(동적 고급 옵션) |
| `warnings` | string[] | 예: "검증되지 않은 엔진 버전" |

#### `EngineHealthStatus`
`{ status: Healthy|Degraded|Incompatible|NotInstalled|Broken, engineTag, pythonPath, checkedAt, durationMs, problems:[{code, detail}] }`

---

## B. 브리지 프로토콜 v1

### B.1 실행
```text
<engineDir>\runtime\python.exe -I -X utf8 -B <appDir>\backend\pmt_bridge\pmt_bridge.py
    --engine-dir "<engineDir>" --mode (serve|selftest|describe|import-config) [--log-file …]
```
- 작업 디렉터리: 작업 폴더(`userdata\jobs\<id>`). 엔진 폴더를 cwd로 쓰지 않는다(원본 `pdf2zh_files` 오염 방지).
- 환경: `PYTHONUTF8=1`, `PYTHONIOENCODING=utf-8`, `PYTHONDONTWRITEBYTECODE=1`, `PYTHONNOUSERSITE=1`, `BROWSER`(기존 값과 동일 무력화). `PDF2ZH_*` 환경변수는 **상속에서 제거**(사용자 환경 오염 방지).
- 프로세스 생성·Job 할당(F-07): 호스트는 `CREATE_NO_WINDOW | CREATE_SUSPENDED`로 브리지를 생성한 뒤 `AssignProcessToJobObject`(KILL_ON_JOB_CLOSE) → `ResumeThread` 순서로 경합 없이 Job에 배정한다.
- stdin/stdout 인코딩(F-01, F-08): 호스트는 stdin을 **BOM 없는 UTF-8**(`new StreamWriter(stdin.BaseStream, new UTF8Encoding(false))`)로 작성한다. 브리지는 방어적으로 선행 `U+FEFF`를 무시한다. stdout fd 분리(`os.dup(1)` → fd1=stderr)는 Phase 0에서 검증 완료.
- 브리지 시작 순서: (1) 프로토콜 fd 확보(`os.dup(1)`), fd1→stderr 재지정 (2) `sys.path.insert(0, site-packages)` (3) `multiprocessing.set_executable(<engine>\runtime\pythonw.exe)` (4) `freeze_support` 가드 (5) 오프라인 에셋 복원 확인(엔진 폴더에 `offline_assets_*.zip`가 있고 미복원 시 `babeldoc.assets.assets.restore_offline_assets_package` 호출 — PyStand와 동일 동작) (6) import `pdf2zh_next` (7) 어댑터 선택 (8) `hello` 송신. (실측: 기동→`hello` 약 8s, `start`→`stages` 12~15s.)

### B.2 메시지 (공통: `{"v":1,"type":…,"seq":n}` — seq는 송신 측 단조 증가)

**브리지 → 앱**
| type | 필드 | 시점 |
|---|---|---|
| `hello` | `bridgeVersion, engineVersion, babeldocVersion, adapter, capabilities{…}, pid` | 기동 직후 1회 |
| `ready` | – | `start` 수락 가능 |
| `accepted` | `jobId` | `start` 검증 통과 |
| `stages` | `stages:[{name, weight}], partIndex, totalParts` | `stage_summary` |
| `progress` | `stage, stageCurrent, stageTotal, overall, partIndex, totalParts` | 엔진 `progress_*` (브리지에서 200ms 스로틀, start/end는 항상 전송) |
| `log` | `level, message` | 경고 이상 + 주요 정보(마스킹) |
| `result` | `mono, dual, monoNoWatermark, dualNoWatermark, autoGlossary, totalSeconds, peakMemory, tokenUsage` | 엔진 `finish` |
| `error` | `code, engineErrorType, message, detail, retryable` | 실패 |
| `cancelled` | – | 취소 완료 |
| `bye` | `exitCode` | 종료 직전 |

**앱 → 브리지**
| type | 필드 |
|---|---|
| `start` | `jobId, input, outputDir, options{…엔진 필드명 기준 정규화된 값}, provider{engineType, fields}, termProvider?, secrets{fieldName: value}, redact:[값들]` |
| `cancel` | – |
| `shutdown` | – (작업 없으면 즉시 종료) |

### B.3 어댑터 계약 (Python)
```python
class EngineAdapter(Protocol):
    id: str                                  # "pdf2zh_next_2_10"
    def matches(version: str) -> bool        # 허용 버전 범위
    def capabilities() -> dict
    def describe() -> dict                   # 서비스·옵션 스키마(엔진 pydantic 모델에서 추출)
    def build_settings(start_msg) -> object  # SettingsModel 생성 + validate_settings()
    async def run(settings, input_path, emit) -> None   # do_translate_async_stream 소비, 이벤트 정규화
```
- `pdf2zh_next_2_10` 어댑터의 `build_settings` (Phase 0 검증 경로): `build_args_parser()` → 플랫 CLI 키 dict 구성(`{engineType.lower(): True, "<field>": value, "lang_in": …}`) → `ConfigManager.parse_dict_vars(dict_vars=…)` → `CLIEnvSettingsModel.to_settings_model()` → `translation.output = outputDir` → `validate_settings()`. **`config.v3.toml`을 읽지 않고 쓰지도 않는다**.
- 버전 선택: 정확 일치 → 같은 minor 허용(경고 `warnings`에 "검증되지 않은 패치 버전") → 그 외 `Incompatible`.
- 엔진 import 실패/어댑터 없음 → `hello` 대신 `error{code:"ENGINE_INCOMPATIBLE"}` 후 종료 코드 3.

### B.4 종료 코드
| 코드 | 의미 |
|---|---|
| 0 | 정상(완료 또는 취소) |
| 2 | 프로토콜/인자 오류 |
| 3 | 엔진 비호환/import 실패 |
| 4 | 번역 실패(`error` 전송됨) |
| 5 | 예기치 않은 예외 |
| 기타/음수 | 강제 종료·크래시 → `ExitedEvent.KilledByHost` 판정 |

### B.5 타임아웃
| 구간 | 값 | 처리 |
|---|---|---|
| 기동 → `hello` | 60s(첫 실행 오프라인 에셋 복원 시 600s) | BRIDGE_START_TIMEOUT (retryable) |
| `start` → `accepted` | 30s | BRIDGE_PROTOCOL_ERROR (F-02: 시작 전 프로토콜 오류 수신 시 호스트는 즉시 Job 종료) |
| 이벤트 무수신 | 35분(엔진 내부 30분 + 여유) | ENGINE_STALLED |
| 취소 유예 | 10s | 강제 종료 |

### B.6 호환성 원칙
- 프로토콜에 필드 추가는 하위 호환(수신 측은 모르는 필드 무시). 의미 변경 시 `v` 증가.
- 앱은 `protocolVersion`이 다르면 해당 엔진에서 자체 번역을 비활성화하고 레거시 WebUI를 안내.
- 브리지 스크립트는 앱 패키지에 포함되어 앱과 함께 버전 관리된다(엔진 업데이트와 독립). 새 엔진 버전 지원은 **앱 업데이트(어댑터 추가)** 로 제공하며, 엔진 관리 화면은 "자체 UI 호환" 여부를 별도 표시한다.
