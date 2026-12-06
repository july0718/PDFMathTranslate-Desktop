# Phase 9 배포 준비 결과

- 작성일: 2026-12-06
- 기준 커밋: `04c586f` (Phase 8 완료본)
- 대상 브랜치: `develop/v2.0.0` (원격 `main`, 공개 태그, 공개 Release, 테스트 저장소 RC 모두 **미게시 — 사용자 승인 대기**)

---

## 1. 배포 준비 산출물 요약

| 영역 | 대상 파일 | 주요 변경 내용 |
|---|---|---|
| CI / 릴리스 워크플로 | `.github/workflows/release.yml` | `v<ver>-*` RC 태그 버전 일치 허용, `prerelease: ${{ contains(github.ref_name, '-') }}` 적용(RC 태그가 `v1.3.0` 자동 업데이트에 노출되지 않도록 차단), `v2.0.0` 릴리스 노트 본문(`UI-12` 부분 충족 및 `RE-02`/`RE-03` 미실행 명시) 반영 |
| 변경 이력 | `CHANGELOG.md` | `v2.0.0` 항목 추가(네이티브 WPF/WPF-UI, 앱 전용 `.NET 10.0.15`, stdio 브리지, 대기열/SQLite, PDF.js 6.5.438 뷰어, 24종 동적 폼/DPAPI, 용어집, 통합 유지보수/레거시 WebUI, `v1.3.0` 업그레이드/롤백, 알려진 제한 사항 명시) |
| 사용자 문서 | `README.md`, `README_ko.md`, `docs/INSTALL.md`, `docs/APP_UPDATES.md`, `docs/MAINTENANCE.md`, `docs/ENGINE_UPDATES.md` | `v2.0.0` 설치(`Setup.exe` / `v1.3.0` 인앱 업데이트 / ZIP), 아키텍처, 데이터 경로(`app\2.0.0\`, `dotnet\`, `userdata\`), `v1.3.0` 업그레이드·롤백, 유지보수, 검증 현황 및 `UI-12` 부분 충족 / `RE-02`·`RE-03` 미실행 전면 반영 |
| 릴리스 노트 | `docs/design/v2.0.0/phase9/RELEASE_NOTES_v2.0.0.md` | 한/영 릴리스 노트 기준본(검증 완료 항목 + `UI-12` 부분 충족, `RE-02`/`RE-03` 미실행, RC 최종 검증 항목 명시) |
| RC 검증 계획 | `docs/design/v2.0.0/phase9/RC_VERIFICATION_PLAN.md` | `RE-08`(실 GitHub 실패 롤백 + 전용 실패 유도 패키지 필요성·설계), `MIG-01`(최종 패키지 `v1.3.0 → v2.0.0` 재시험), `RE-07`(클린 Windows Sandbox `Setup.exe` 최초 설치·실번역) 절차 및 3단계 승인 게이트 정리 |

---

## 2. 최종 설치 패키지 및 회귀 검증 결과

| 항목 | 결과 | 세부 내용 |
|---|---|---|
| `scripts/Package.ps1` (`MIG-02`) | **PASS** | `files=475`, 압축 `8.87 MB` (`9,299,777 B`), 비압축 `23.47 MB` / `100 MB` 한도, POSIX `/` 엔트리 |
| `PDFMathTranslate-Desktop-v2.0.0-win64.zip` | **검증 완료** | SHA-256 `37a4d21c42c2e20b74adc5f266102ac4e1cc32b5c31d9936d704ec38d1374dc5` |
| `PDFMathTranslate-Desktop-Setup-v2.0.0-win64.exe` | **검증 완료** | `9,476,096 B`, SHA-256 `a90559ac60c7bad10fdd2bfb41f9a0d35bfc5d9cd34c1144caef87fbb5beb357` |
| `tests/legacy/Test-Setup.ps1` | **PASS** | 무음 설치·복구·제거, `v1.2.0` 업데이터 호환 계약, `HkcuGuard` PASS |
| `tests/legacy/Test-NoConsoleWindows.ps1` | **PASS** | Setup 설치/복구/제거 + `pdf2zh.exe` 전 과정 콘솔 창 0건, `HkcuGuard` PASS |
| 호스트 `config.v3.toml` SHA-256 | **불변 (PASS)** | `4D28C6C498E987B346C4849BE89F20AAFB6C04A9CD605746722F846F43EF1F2A` (`unchanged=True`) |

---

## 3. 다음 승인 대기 항목 (미실행)

1. **[승인 게이트 1] 테스트 저장소(`july0718/PDFMathTranslate-Desktop-MigrationTest`) RC 및 `RE-08` 실패 유도 전용 패키지 게시** → Windows Sandbox에서 `RE-08`, `MIG-01`(최종 패키지 재시험), `RE-07`(클린 `Setup.exe` 최초 설치·실번역) 수행 및 본 문서에 실증 결과 추가.
2. **[승인 게이트 2] `develop/v2.0.0` → `main` 병합** (RC 검증 통과 후).
3. **[승인 게이트 3] 공개 저장소(`july0718/PDFMathTranslate-Desktop`) 정식 `v2.0.0` 태그 생성 및 GitHub Release 게시**.
