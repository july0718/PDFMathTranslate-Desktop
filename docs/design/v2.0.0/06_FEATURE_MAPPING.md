# 06. 원본 WebUI 기능 매핑

출처: `pdf2zh_next/gui.py` v2.10.2 (Gradio 컴포넌트 및 이벤트 바인딩). 분류:
- **B** 기본 UI 필수 구현 / **A** 고급 설정에서 지원 / **L** 레거시 WebUI에서 지원 / **D** 향후 버전 연기 / **X** 원본 엔진 미지원(또는 해당 없음)
- 연동: **BR** = 브리지 `start.options/provider` 필드, **APP** = 앱 자체 처리, **LEG** = 레거시 WebUI

## 1. 원본 기능 매핑

| 원본 기능 | 원본 설정명(UI 컴포넌트 → 엔진 필드) | v2.0.0 화면 | 분류 | 연동 |
|---|---|---|---|---|
| 파일 입력(다중) | `file_input`(file_count=multiple) | 문서 번역 | B | APP(경로 직접 전달, 업로드 없음) |
| 링크(URL) 입력 | `file_type=Link`, `link_input`(`download_with_limit`) | – | D (L) | LEG. 사유: 원격 다운로드는 보안 검토(크기·리다이렉트·콘텐츠 검증) 필요 |
| 원문/번역 언어 | `lang_from`, `lang_to` → `translation.lang_in/out` | 문서 번역 | B | BR |
| 언어 교체 | `swap_lang_btn` | 문서 번역 | B | APP |
| 번역 서비스 선택 | `service` → `translate_engine_settings` | 문서 번역 / 설정-서비스 | B | BR(provider) |
| 서비스 상세 필드(키, 모델, URL 등) | `<service>_detail` 동적 필드 | 설정-서비스(동적 폼) | B | BR + DPAPI |
| 요청 제한 모드 RPM/동시요청/사용자정의 | `rate_limit_mode`, `rpm_input`, `concurrent_threads_input`, `custom_qps_input`, `custom_pool_max_workers_input` → `qps`, `pool_max_workers` | 설정-요청 제한 | A | APP 계산(원본과 동일 공식: RPM→`qps=max(1,rpm//60)`, `pool=min(1000,qps*10)`) → BR |
| 자동 용어 추출 on/off | `enable_auto_term_extraction` → `no_auto_extract_glossary` | 문서 번역-고급 / 설정 | A | BR |
| 용어 추출 전용 서비스·요청 제한 | `term_service`, `term_*` → `term_extraction_engine_settings`, `term_qps`, `term_pool_max_workers` | 설정-서비스(용어 추출 서비스 지정) | A | BR(termProvider) |
| 페이지 범위 All/First/First 5/Range | `page_range`, `page_input` → `pdf.pages` | 문서 번역(문서별 범위) | B | APP 변환("1", "1-5", 사용자 문자열) → BR |
| 번역된 페이지만 포함 | `only_include_translated_page` | 고급 | A | BR |
| Mono/Dual 출력 | `no_mono`, `no_dual` | 문서 번역 | B | BR |
| Dual 번역문 우선 | `dual_translate_first` | 고급 | A | BR |
| Dual 페이지 교차 | `use_alternating_pages_dual` | 고급 | A | BR |
| 워터마크 모드 | `watermark_output_mode` | – | X (F-03, BabelDOC 0.7.1에서 deprecated) | UI 비노출 (Phase 0 F-03 실증) |
| 사용자 시스템 프롬프트 | `custom_system_prompt` | 고급 | A | BR |
| (숨김) 사용자 프롬프트 | `prompt`(visible=False) | – | X | 원본에서 비노출 |
| 최소 텍스트 길이 | `min_text_length` | 고급 | A | BR |
| 레이아웃 RPC | `rpc_doclayout` | 고급(엔진 원시 옵션) | A | BR |
| 자동 추출 용어집 저장 | `save_auto_extracted_glossary` | 고급 | A | BR |
| 주 글꼴 | `primary_font_family` | 고급 | A | BR |
| 용어집 파일 | `glossary_file` → `translation.glossaries` | 용어집 / 문서 번역 | B | BR(경로 목록) |
| PDF 정리 생략 | `skip_clean` | 고급 | A | BR |
| 서식 있는 텍스트 번역 비활성 | `disable_rich_text_translate` | 고급 | A | BR |
| 호환성 향상 | `enhance_compatibility`(연동 체크 변경 로직 포함) | 고급 | A | BR + APP(원본과 동일 연동: 켜면 skip_clean·disable_rich_text 강제) |
| 짧은 줄 분할 + 계수 | `split_short_lines`, `short_line_split_factor` | 고급 | A | BR |
| 표 텍스트 번역 | `translate_table_text` | 고급 | A | BR |
| 스캔 감지 생략 | `skip_scanned_detection` | 고급 | A | BR |
| OCR 우회 / 자동 OCR 우회 | `ocr_workaround`, `auto_enable_ocr_workaround` | 고급 | A | BR |
| 파트당 최대 페이지 | `max_pages_per_part` | 고급(대용량 권장 안내) | A | BR |
| 수식 글꼴/문자 패턴 | `formular_font_pattern`, `formular_char_pattern` | 고급 | A | BR |
| 캐시 무시 | `ignore_cache` | 고급 | A | BR |
| 교차 줄번호 병합 / 비수식 선 제거 / IOU / 그림·표 보호 / 수식 오프셋 계산 생략 | `merge_alternating_line_numbers`, `remove_non_formula_lines`, `non_formula_line_iou_threshold`, `figure_table_protection_threshold`, `skip_formula_offset_calculation` | 고급 | A | BR |
| 번역 시작 | `translate_btn` → `translate_files` | 문서 번역 | B | APP 대기열 → BR |
| 번역 취소 | `cancel_btn` → `stop_translate_file` | 대기열 | B | BR `cancel` |
| 진행률 표시 | `gr.Progress` | 대기열/상태 표시줄 | B | BR `progress` |
| 결과 파일(Mono/Dual/용어집) 다운로드 | `output_file_mono/dual/glossary` | 대기열·기록(열기/폴더) | B | APP(출력 폴더로 이동) |
| 다중 파일 결과 ZIP | `output_file_zip*` | – | X(불필요) | 결과가 로컬 폴더에 직접 저장되므로 ZIP 불필요. 기록에서 "결과 폴더 열기" 제공 |
| 결과 선택·미리보기 | `result_file_selector`, `preview`(gradio_pdf) | PDF 뷰어 | B | APP(PDF.js) |
| 설정 저장 | `save_btn` → `save_config`(config.v3.toml) | 설정(자동 저장) | B | APP(settings.json) — 원본 파일엔 쓰지 않음 |
| 저장된 설정 불러오기 | `load_saved_config_to_ui` | 최초 실행/설정-고급 "가져오기" | A | BR `import-config` |
| UI 언어 | `lang_selector` → `gui_settings.ui_lang` | 설정-일반 | B | APP(ko/en) |
| 서비스 표시 제한 | `--enabled-services` | – | D | 관리 정책 기능, 개인용 앱에 불필요 |
| 민감 입력 비활성화 | `--disable-gui-sensitive-input` | – | X | 해당 없음(로컬 앱) |
| 설정 자동 저장 비활성화 | `--disable-config-auto-save` | – | X | v2는 원본 설정에 쓰지 않음 |
| 인증 파일/환영 페이지/공유 | `--auth-file`, `--welcome-page`, `--share` | – | X | 서버 배포 기능 |
| 서버 포트 | `--server-port` | 설정-고급(레거시 포트) | L | LEG |
| 오프라인 에셋 생성/복원, warmup | `--generate-offline-assets`, `--restore-offline-assets`, `--warmup` | 엔진 관리(자동 복원) | A | BR 기동 시 자동 복원(PyStand와 동일) |
| 디버그 모드 | `--debug` | – | D | 디버그 시 메인 프로세스 번역(취소 경로 상이) → 미노출 |
| 번역 서비스 24종 | `TRANSLATION_ENGINE_METADATA` | 설정-서비스 | B(SiliconFlowFree 실검증) / A(그 외, 스키마 기반 동적) | BR describe |
| CLITranslator / ClaudeCode 서비스 | 외부 명령 실행형 | 설정-서비스 | A(경고: 외부 프로그램 실행) | BR |

## 2. 자체 신규 기능 (원본에 없음)

| 기능 | 화면 | 비고 |
|---|---|---|
| 작업 대기열(다중 문서, 우선순위, 일시중지, 재시도) | 대기열 | 원본은 1회 실행에서 파일 목록 순차 처리만 |
| 번역 기록 DB, 동일 설정 재번역 | 기록 | |
| 원문/번역 좌우 비교 + 동기 스크롤 | 뷰어 | |
| 용어집 편집기 | 용어집 | 원본은 파일 업로드만 |
| 서비스 프로필 다중 관리 + DPAPI 키 보관 | 설정 | 원본은 평문 TOML |
| 대용량 문서 감지·분할 권장, 페이지 수 표시 | 문서 번역 | |
| 앱 재시작 후 작업 상태 복구 | 대기열 | 결과 복구 포함 |
| 완료 알림(토스트/트레이) | 셸 | |
| 엔진 "자체 UI 호환" 판정 | 엔진 관리 | 브리지 selftest |

## 3. 제공하지 않는 원본 기능과 사유 요약
- 링크 번역: 원격 파일 다운로드 보안 설계를 v2.0.0 범위에서 제외(레거시 WebUI로 사용 가능).
- ZIP 결과 묶음: 로컬 저장이라 불필요.
- 서버 배포 옵션(인증, 공유, 서비스 제한, 민감 입력 숨김): 데스크톱 단일 사용자 앱에 해당 없음.
- 디버그 모드: 엔진이 메인 프로세스에서 번역하여 브리지 취소 의미가 달라짐.
