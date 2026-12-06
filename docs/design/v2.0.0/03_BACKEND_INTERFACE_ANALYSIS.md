# 03. 원본 번역 백엔드 인터페이스 분석

- 대상: PDFMathTranslate-next **v2.10.2**, BabelDOC **v0.7.1** (개인 PC 설치본 `runtime\versions\v2.10.2\pdf2zh\site-packages`를 읽기 전용 분석)
- 2026-12-06 GitHub API 조회: pdf2zh-next 최신 정식 = v2.10.2(2026-11-07), BabelDOC 최신 = v0.8.1(2026-11-30, 아직 pdf2zh-next 배포본 미포함)
- 표기: ✅ 실제 지원 확인 / ◐ 제한적 지원 / 🔧 어댑터 필요 / ✕ 미지원 / ? 미검증

## 1. 엔진 패키지 구조 (확인됨)

| 파일 | 줄 수 | 의미 |
|---|---|---|
| `pdf2zh_next/http_api.py` | **0** | 빈 파일. 공식 HTTP API 없음 |
| `pdf2zh_next/main.py` | 111 | CLI 진입점 `cli()` → `main()`; `--gui` 시 `gui.setup_gui()` |
| `pdf2zh_next/high_level.py` | 821 | 공개 Python API (`do_translate_async_stream`, `do_translate_file(_async)`, `create_babeldoc_config`) |
| `pdf2zh_next/gui.py` | 4,471 | Gradio 5.35.0 WebUI |
| `pdf2zh_next/config/{main,model,cli_env_model,translate_engine_model}.py` | | 설정 모델(pydantic 2), CLI 파서, TOML 병합 |
| `pdf2zh_next/__init__.py` | 70 | `__all__`에 `do_translate_async_stream`, `SettingsModel`, `ConfigManager` 등 공개 |
| `_pystand_static.int` | | PyStand 런처 스크립트: `multiprocessing.set_executable(runtime\pythonw.exe)`, 오프라인 에셋 복원, `asyncio.run(main())` |
| `runtime\python.exe`, `pythonw.exe` | | 임베디드 CPython 3.13 (`python313._pth` 존재) |

## 2. 방식별 조사

### A. 공식 HTTP API — ✕ 미지원
- `http_api.py`가 0바이트. FastAPI/uvicorn은 Gradio 의존성으로만 포함.

### B. Gradio API — ◐ 제한적(레거시 전용)
- `gui.py`의 이벤트 바인딩에 **`api_name` 지정이 전혀 없음** (`translate_btn.click(translate_files, inputs=[file_type, file_input, link_input, *ui_setting_controls], outputs=[…20개])`). Gradio 5는 함수명에서 엔드포인트를 자동 생성하므로 이름은 존재하나 **입력은 약 80개의 위치 인자 배열**이며 UI 컴포넌트 추가·순서 변경 시 즉시 깨진다.
- 진행률은 `gr.Progress`(SSE `/gradio_api/queue/data`)로만 전달되며 형식은 Gradio 내부 규약이다.
- 취소: `cancel_btn.click(stop_translate_file, inputs=[state])` — 세션 `gr.State`에 묶여 있어 API 호출자가 재현하기 어렵다.
- 결과: `gr.File` 출력(`/gradio_api/file=` 경로), 출력 폴더 `Path("pdf2zh_files")` (cwd 상대).
- 서버 바인딩 `0.0.0.0` 고정(결함 D-01).
- **결론**: 버전 간 계약이 없고 함수 인덱스/입력 순서가 버전마다 바뀔 수 있으므로 자체 UI의 백엔드로 채택하지 않는다. 레거시 WebUI 표시에만 사용한다.

### C. CLI — ◐ 제한적
- `pdf2zh.exe <files> [options]` (PyStand). 인자 목록은 `config.main.build_args_parser()`에서 생성되며 실제 조회 결과 약 250개 플래그 확인: `--lang-in --lang-out --output --pages --no-mono --no-dual --qps --pool-max-workers --glossaries --watermark-output-mode --max-pages-per-part --ignore-cache --config-file --<service> --<service>-api-key …`.
- 진행률: `rich` 진행 막대를 콘솔에 출력 → **기계 판독 불가**.
- 취소: 프로세스 종료 외 수단 없음(Job 종료로 가능하나 출력 정리 보장 없음).
- 결과 경로: 로그 텍스트 `Mono PDF: …`로만 노출. 종료 코드는 `main()`이 항상 0 반환(`do_translate_file_async(..., ignore_error=True)`) → **실패를 종료 코드로 구분 불가**.
- 설정 병합: CLI > 환경변수(`PDF2ZH_` 접두사) > `--config-file` > **항상 `config.v3.toml` 병합** → 사용자 파일의 다른 서비스 플래그가 섞일 위험.
- API 키를 인자로 넘기면 프로세스 명령줄에 노출된다.

### D. Python 라이브러리 직접 호출 — ✅ 지원(공개 API) + 🔧 설정 생성부 어댑터 필요
- `pdf2zh_next.do_translate_async_stream(settings: SettingsModel, file) -> AsyncGenerator[dict]` (공개, `__all__` 포함).
  - 내부에서 `multiprocessing.Process`로 번역 하위 프로세스를 띄우고 Pipe로 이벤트 전달(`_translate_in_subprocess`).
  - **취소**: 소비자 측 `asyncio` 태스크 취소 → `CancelledError` → 취소 파이프 전송 → 하위 프로세스에서 `config.cancel_translation()`(BabelDOC `progress_monitor.cancel()`) → 2초 후 terminate, 1초 후 kill. ✅
  - 이벤트 대기 타임아웃: `AsyncCallback(timeout=30*60)` → **30분 동안 이벤트가 없으면 `TimeoutError`**.
  - 오류: `TranslationError` 계열(`BabeldocError`, `SubprocessError`, `IPCError`, `SubprocessCrashError`)을 `{"type":"error","error","error_type","details"}` 이벤트로 yield 후 재발생.
- BabelDOC 진행 이벤트(`babeldoc/progress_monitor.py`, 확인됨):

| type | 필드 |
|---|---|
| `stage_summary` | `stages: [{name, percent}]`, `part_index`, `total_parts` |
| `progress_start` | `stage`, `stage_progress`(0), `stage_current`(0), `stage_total`, `overall_progress`, `part_index`(1-base), `total_parts` |
| `progress_update` | 동일 필드, `report_interval`(기본 0.1s) 간격 제한 |
| `progress_end` | 동일, `stage_progress`=100 |
| `finish` | `translate_result`(TranslateResult 객체), pdf2zh가 추가한 `token_usage{main,term}` |
| `error` | `error`(문자열/예외), pdf2zh 경유 시 `error_type`, `details` |

- 단계 목록(`TRANSLATE_STAGES`, 가중치): Parse PDF and Create IR(14.12), 스캔 감지(2.45), 레이아웃(14.03), 표(1.0), 문단(6.26), 수식(1.66), **용어 추출(30.0)**, **번역(46.96)**, 조판(4.71), 폰트 추가(0.61), 그리기(1.96), 폰트 서브셋(0.92), PDF 저장(6.34). 설정에 따라 일부 단계 제거.
- `TranslateResult`: `original_pdf_path, total_seconds, mono_pdf_path, dual_pdf_path, no_watermark_mono_pdf_path, no_watermark_dual_pdf_path, peak_memory_usage, auto_extracted_glossary_path, total_valid_character_count, total_valid_text_token_count`.
- **페이지 단위 진행**: 이벤트에 "현재 페이지 번호" 필드는 없다. `stage_current/stage_total`의 단위는 단계마다 다르다(페이지·문단·요청 등). 큰 문서는 `max_pages_per_part` 지정 시 `part_index/total_parts`로 분할 진행이 보고된다. → UI는 "단계 + 단계 내 n/m + 전체 %"로 표시하고 "n페이지 번역 중"으로 표기하지 않는다.
- **일시정지/재개**: ✕ 미지원. 캐시(`translator/cache.py`, `ignore_cache` 옵션)로 재시도 시 이미 번역된 문장은 캐시 히트될 수 있으나 이는 "재개"가 아니다.
- 설정 객체: `SettingsModel{basic, translation, pdf, gui_settings, translate_engine_settings, term_extraction_engine_settings, report_interval}`. 서비스 설정은 `translate_engine_type` Literal로 구분되는 pydantic 모델 24종(OpenAI, Bing, Google, DeepL, DeepSeek, Ollama, Xinference, AzureOpenAI, ModelScope, Zhipu, SiliconFlow, **SiliconFlowFree**, TencentMechineTranslation, Gemini, Azure, AnythingLLM, Dify, Grok, Groq, QwenMt, OpenAICompatible, AliyunDashScope, ClaudeCode, CLITranslator).
- 설정 생성 경로: `CLIEnvSettingsModel`(플랫 CLI 형태) → `.to_settings_model()` → `validate_settings()`. 플랫 dict → 중첩 dict 변환은 `ConfigManager.parse_dict_vars()`(공개), 모델 생성은 `ConfigManager._build_model_from_args()`(**밑줄 내부 API**). → 버전별 어댑터에 격리.
- 임베디드 런타임 활용: `runtime\python.exe -I`로 실행해 `sys.path`에 `site-packages`를 추가하고 `pdf2zh_next.config.main.build_args_parser`를 import 하는 데 **성공함(이번 분석에서 읽기 전용으로 확인)**. 실제 번역 실행은 Phase 0에서 검증한다.
- 주의: `import pdf2zh_next.const`는 `~/.config/pdf2zh` 디렉터리를 생성하는 부작용이 있다(기존과 동일 경로, 파일은 생성하지 않음). `gui.py` import는 `config.fake.pdf` 생성 부작용 → 브리지는 `gui`를 import하지 않는다.
- Windows 무콘솔: `_translate_wrapper`가 loky의 powershell 팝업 회피 코드를 포함. 브리지는 PyStand와 동일하게 `multiprocessing.set_executable(pythonw.exe)`를 호출해야 한다.

### E. 별도 백엔드 어댑터 — 🔧 채택
원본 코드를 수정하지 않고 **임베디드 Python으로 실행되는 자체 브리지 스크립트**(`pmt_bridge.py`, 본 프로젝트 소유, AGPL-3.0)를 두어 D의 공개 API를 표준 JSON Lines 프로토콜로 노출한다.

## 3. 기능 지원 매트릭스

| 기능 | HTTP API | Gradio API | CLI | Python API | 근거 |
|---|---|---|---|---|---|
| PDF 입력 | ✕ | ◐ 업로드 API(위치 인자) | ✅ 파일 경로 | ✅ `file: Path` | `high_level.py:634`, `main.py` |
| 번역 실행 | ✕ | ◐ `translate_files` 자동 엔드포인트 | ✅ | ✅ `do_translate_async_stream` | `gui.py:3736`, `high_level.py:634` |
| 진행률 | ✕ | ◐ Gradio SSE 내부 형식 | ✕(rich 텍스트) | ✅ 구조화 이벤트 | `progress_monitor.py:60~241` |
| 작업 취소 | ✕ | ◐ 세션 State 의존 | ◐ 프로세스 종료만 | ✅ 태스크 취소 → `cancel_translation()` | `high_level.py:427~511`, `translation_config.py:526` |
| 일시정지/재개 | ✕ | ✕ | ✕ | ✕ | 해당 API 없음 |
| 번역 서비스 선택 | ✕ | ◐ | ✅ `--<service>` | 🔧 `translate_engine_settings` 생성 | `translate_engine_model.py` |
| 사용자 설정 | ✕ | ◐ `save_config`(config.v3.toml 기록) | ◐ 항상 config.v3.toml 병합 | 🔧 브리지가 설정 객체 직접 생성 | `config/main.py:557~613` |
| Mono/Dual 결과 | ✕ | ✅ 파일 출력 | ◐ 로그 텍스트 | ✅ `TranslateResult` 경로 | `translation_config.py:554` |
| 용어집 | ✕ | ✅ CSV 업로드 | ✅ `--glossaries a.csv,b.csv` | ✅ `translation.glossaries` | `high_level.py:520`, `babeldoc/glossary.py:153` |
| 자동 용어 추출 결과 | ✕ | ✅ | ◐ | ✅ `auto_extracted_glossary_path` | |
| 토큰 사용량 | ✕ | ◐ | ◐ 로그 | ✅ `finish.token_usage` | `high_level.py:184~271` |
| 오류 처리 | ✕ | ◐ `gr.Error` 문자열 | ✕ 종료코드 항상 0 | ✅ `error_type` 분류 | `high_level.py:668~685` |
| 버전 간 안정성 | – | ✕ 낮음 | ◐ 플래그는 비교적 안정 | ◐ 공개 함수 안정, 설정 생성부는 내부 API | |

## 4. 최종 백엔드 연동 방식 (결정: ADR-003)

**Python 브리지 어댑터(stdio JSON Lines, 작업당 1 프로세스)**

```text
WPF App (C#) ──CreateProcess(Job Object, CREATE_NO_WINDOW)──▶ <engine>\runtime\python.exe -I -X utf8 pmt_bridge.py
     ▲  stdin: 명령 JSON Lines (start / cancel / shutdown)              │
     └── 프로토콜 전용 fd: 이벤트 JSON Lines ◀───────────────────────────┘
                                         (stdout fd는 시작 즉시 dup → 일반 print/로그는 stderr로 재지정)
                                         pdf2zh_next.do_translate_async_stream()
                                                └─ multiprocessing(pythonw.exe) 번역 하위 프로세스
```

선정 이유: 구조화 진행률·취소·결과 경로·오류 유형을 모두 얻는 유일한 방법이며, 포트를 열지 않고(D-01 회피), 원본 소스를 수정하지 않으며, 엔진 버전 차이는 브리지의 버전별 어댑터 함수로 흡수할 수 있다.

### 실패 시 대응(우선순위)
1. Phase 0에서 브리지가 v2.10.2로 번역/취소/무콘솔을 통과하지 못하면 → **구현 착수 금지**, 원인별 대안 검토.
2. 설정 생성 내부 API(`_build_model_from_args`)가 막히면 → 공개 경로인 `build_args_parser().parse_args(argv)` + `CLIEnvSettingsModel(**vars)` 대체(브리지 내부 변경만).
3. 임베디드 Python 직접 실행이 막히면(예: `_pth` 제약) → `pdf2zh.exe` 대신 CLI 모드로 강등: 진행률 "불확정(indeterminate)", 취소=Job 종료, 결과는 출력 폴더 스캔(`*.mono.pdf`, `*.dual.pdf`).
4. 특정 신규 엔진 버전에서 브리지 `hello`가 비호환을 보고하면 → 해당 엔진에서 자체 UI 번역 비활성 + "레거시 WebUI 모드로 열기" 안내.

## 5. 원본 엔진 지원 한계 (UI에 반영해야 할 제약)
- 일시정지/이어서 번역 없음 → "재시도(처음부터, 캐시 활용 가능)"만 제공.
- 페이지 단위 진행률 없음 → 단계/퍼센트 표시.
- 30분 무이벤트 시 엔진 내부 타임아웃.
- 동일 엔진 프로세스 내 다중 파일 병렬 번역 API 없음 → 병렬성은 작업 프로세스 수로만 제어(기본 1).
- 출력 파일명은 BabelDOC 규칙(`<stem>.<lang_out>.mono.pdf`/`.dual.pdf`, 워터마크 변형)에 따르며 결과 이벤트의 경로를 신뢰한다.
- 서비스별 설정 필드 집합은 엔진 버전에 따라 변한다 → 브리지 `describe` 명령으로 런타임 스키마를 받아 동적 폼 생성.
