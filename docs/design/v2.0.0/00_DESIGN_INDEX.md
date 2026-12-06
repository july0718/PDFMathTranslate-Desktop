# PDFMathTranslate Desktop v2.0.0 설계 문서 색인

- 작성일: 2026-12-06 · 브랜치: `develop/v2.0.0` (기준 커밋 `600ac7f` = v1.3.0)
- 범위: 설계 단계(제품 코드 미구현). 구현은 `18_IMPLEMENTATION_HANDOFF.md`부터 읽는다.
- 상태: **설계 완료 / 핵심 전제 4건 Phase 0 실증 대기** (18 §1)

| 문서 | 내용 | 필수 |
|---|---|---|
| [01_EXISTING_SYSTEM_ANALYSIS](01_EXISTING_SYSTEM_ANALYSIS.md) | v1.3.0 구조, 클래스 역할, 재사용 매트릭스, 결함 D-01~12 | |
| [02_TECH_STACK_DECISION](02_TECH_STACK_DECISION.md) | 프레임워크 비교, .NET 10 + 앱 전용 런타임 | |
| [03_BACKEND_INTERFACE_ANALYSIS](03_BACKEND_INTERFACE_ANALYSIS.md) | HTTP/Gradio/CLI/Python API 조사, 최종 연동 방식 | |
| [04_ARCHITECTURE](04_ARCHITECTURE.md) | 최종 아키텍처 | ✔ |
| [05_UI_UX_DESIGN](05_UI_UX_DESIGN.md) | 화면별 와이어프레임·명세 | |
| [06_FEATURE_MAPPING](06_FEATURE_MAPPING.md) | 원본 WebUI 기능 매핑 | |
| [07_TRANSLATION_JOB_STATE_MACHINE](07_TRANSLATION_JOB_STATE_MACHINE.md) | 작업 상태머신·복구 | |
| [08_INTERFACE_SPECIFICATION](08_INTERFACE_SPECIFICATION.md) | C# 계약, 브리지 프로토콜 v1 | |
| [09_DATA_AND_SETTINGS](09_DATA_AND_SETTINGS.md) | 설정·비밀·DB 스키마·마이그레이션 | |
| [10_PDF_VIEWER_DESIGN](10_PDF_VIEWER_DESIGN.md) | PDF.js + WebView2 | |
| [11_MIGRATION_AND_COMPATIBILITY](11_MIGRATION_AND_COMPATIBILITY.md) | v1.3.0 업데이트 제약, 마이그레이션·롤백, Git·격리 정책 | |
| [12_SECURITY_AND_RECOVERY](12_SECURITY_AND_RECOVERY.md) | 보안, 동시성, 오류 코드표 | |
| [13_PROJECT_STRUCTURE](13_PROJECT_STRUCTURE.md) | 솔루션·폴더·파일 이동 매핑 | |
| [14_TEST_PLAN](14_TEST_PLAN.md) | 테스트 ID별 계획 | |
| [15_IMPLEMENTATION_PLAN](15_IMPLEMENTATION_PLAN.md) | Phase 0~9 | ✔ |
| [16_RISK_REGISTER](16_RISK_REGISTER.md) | 위험 R-01~20 | |
| [17_ARCHITECTURE_DECISIONS](17_ARCHITECTURE_DECISIONS.md) | ADR-001~011 | |
| [18_IMPLEMENTATION_HANDOFF](18_IMPLEMENTATION_HANDOFF.md) | 구현 AI 인수인계 요약 | ✔ |

## 미확정 항목(Phase 0에서 확정)
1. 브리지의 엔진 설정 생성 경로(내부 API vs 공개 파서) — ADR-003
2. windowsdesktop 런타임 zip 단독 충분 여부, AppRelative 탐색 — ADR-002
3. v1.3.0 직접 업데이트 성공 여부(Plan B: v1.3.1) — ADR-005
4. PDF.js 대용량 성능 목표치 — ADR-006
5. 브리지 작업당 기동 시간(상주형 필요 여부) — ADR-003 대안
