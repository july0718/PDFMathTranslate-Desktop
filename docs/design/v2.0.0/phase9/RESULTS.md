# Phase 9 배포 준비 및 RC 실증 결과

- 작성일: 2026-12-06
- 기준 커밋: `04c586f` (Phase 8) → `e0bbee6` (Phase 9 문서·워크플로 준비) → RC 실증 및 `Install.ps1` 결함 2건 수정 반영
- 대상 브랜치: `develop/v2.0.0` (원격 `main`, 공개 저장소 태그·Release 모두 **미실행 — 게이트 2/3 사용자 승인 대기**)
- 테스트 RC 저장소: `july0718/PDFMathTranslate-Desktop-MigrationTest` (`v2.0.0-rc.1` 게시 완료, 임시 `v2.0.0-failtest.1`은 검증 후 삭제 완료)

---

## 1. 배포 준비 산출물 요약

| 영역 | 대상 파일 | 주요 변경 내용 |
|---|---|---|
| CI / 릴리스 워크플로 | `.github/workflows/release.yml` | `v<ver>-*` RC 태그 버전 일치 허용, `prerelease: ${{ contains(github.ref_name, '-') }}` 적용(RC 태그가 `v1.3.0` 자동 업데이트에 노출되지 않도록 차단), `v2.0.0` 릴리스 본문(`UI-12` 부분 충족 및 `RE-02`/`RE-03` 미실행 명시, RC 검증 완료 반영) |
| 설치 스크립트 안정화 | `installer/Install.ps1` | 클린 Sandbox `RE-07`에서 포착된 2건의 실사용 결함 수정: (1) 578.9 MB 다운로드 루프 `Write-Progress` 비대화형 비활성·1% 스로틀링·1 MB 버퍼 적용(다운로드 >600초 → **16초**), (2) GUI `PDFMathTranslate-Updater.exe --provision-runtime` 호출을 `&`에서 `Start-Process -Wait -PassThru -WindowStyle Hidden`으로 수정 |
| 변경 이력 & 사용자 문서 | `CHANGELOG.md`, `README.md`, `README_ko.md`, `docs/INSTALL.md`, `docs/APP_UPDATES.md`, `docs/MAINTENANCE.md`, `docs/ENGINE_UPDATES.md` | `v2.0.0` 설치/아키텍처/데이터 경로/업그레이드·롤백/유지보수/검증 현황 전면 갱신 |
| 릴리스 노트 & RC 계획 | `docs/design/v2.0.0/phase9/RELEASE_NOTES_v2.0.0.md`, `RC_VERIFICATION_PLAN.md` | 한/영 릴리스 노트 및 3단계 승인 게이트 문서화 |

---

## 2. 최종 설치 패키지 (RC 수정본 확정)

| 아티팩트 | 크기 / 규칙 | SHA-256 |
|---|---|---|
| `PDFMathTranslate-Desktop-v2.0.0-win64.zip` | `9,299,891 B` (`8.87 MB` 압축 / `23.47 MB` 비압축 / `100 MB` 한도, `files=475`, `MIG-02` **PASS**) | `ce1a79cba4ca3d062cfcb4e27de198716628b2ea733ae8f74a6b5dc35e9b756f` |
| `PDFMathTranslate-Desktop-Setup-v2.0.0-win64.exe` | `9,476,096 B` (`Test-Installer` / `Test-Setup` / `Test-NoConsoleWindows` **ALL PASS**) | `ea1a025563be5590d83028b785ddd60fd6a79b6753d5d303be99a5578d7e1ac5` |

---

## 3. 게이트 1 RC 실증 결과 (`RE-08`, `MIG-01`, `RE-07` — ALL PASS)

| ID | 환경 / 테스트 릴리스 | 결과 | 실측 근거 및 보존 증거 |
|---|---|---|---|
| **`RE-08`** | 실 GitHub `MigrationTest` `v2.0.0-failtest.1` (`prerelease: false`, SHA-256 `af7d4244...`), 공식 `v1.3.0` 바이너리, 프로필 격리 + `PMT_UPDATER_SKIP_REGISTRY=1` | **PASS** | 공식 `v1.3.0`이 실 GitHub에서 `v2.0.0-failtest.1` 감지·다운로드 → `.NET 10.0.15` 실다운로드·SHA-512 검증 → 교체 후 `FAIL\|Simulated RE-08 handshake failure` 감지 → **자동 롤백 완료**(`state=RolledBack`, `phase=AutoRollback`, `format=2`, `appVersion=1.3.0`, `FileVersion=1.3.0.0`, `dotnet=True`, `pdf=True`, `WebView2=True`, `logs=True`, `v1.3.0` 재실행). 증거: `evidence/re08/`. **검증 직후 `v2.0.0-failtest.1` 릴리스·태그 삭제 완료.** |
| **`MIG-01`** | 실 GitHub `MigrationTest` `v2.0.0-rc.1` (`prerelease: false`, 최종 ZIP SHA-256 `ce1a79cb...`), 공식 `v1.3.0` 바이너리, 프로필 격리 + `PMT_UPDATER_SKIP_REGISTRY=1` | **PASS** | 공식 `v1.3.0`이 실 GitHub에서 `v2.0.0-rc.1` 감지·다운로드 → `.NET 10.0.15` 실다운로드·SHA-512 검증 → `v1.3.0` 백업·교체 → `v2.0.0` `OK` 핸드셰이크 커밋(`state=Committed`, `phase=Completed`, `format=3`, `appVersion=2.0.0-rc.1`, `activeAppDir=app/2.0.0`, `previousAppVersion=1.3.0`, `stub=2.0.0.0`, `app=2.0.0.0`, `dotnet=True`, `v130Backup=True`, `pdf/WebView2/logs=True`) → 업그레이드된 v2 `--probe-pages` 전 11개 화면 `STATUS=OK`. 증거: `evidence/mig01/`. |
| **`RE-07`** | 클린 Windows 11 Sandbox (`10.0.26100.0`, `GlobalDotNet=False`, `VC++x64=False`, `WebView2=158.0.4370.61` OS 기본 내장), 실 GitHub `MigrationTest` `v2.0.0-rc.1` `Setup.exe` (`ea1a0255...`) | **PASS** | `Setup.exe --silent --auto-download --provision-runtime` **34.6초** 완료(578.9 MB 엔진 16초 다운로드·SHA-256 검증 + `.NET 10.0.15` SHA-512 설치 + `format=3` + HKCU `2.0.0` 등록 + 바로가기 생성). 문서화된 전제조건 `vc_redist.x64.exe` 설치 후 `--probe-pages` 전 11개 화면 `STATUS=OK` → 신규 설치된 `pmt_bridge.py` + `v2.10.2`(`SiliconFlowFree`) 실번역 **39.6초** 통과(Mono `177,023 B` `hangul=True`, Dual `178,174 B` `hangul=True`). 증거: `evidence/re07/`. |

### 호스트 보호 기준선 (RC 3종 전후 100% 불변)
- 호스트 `%USERPROFILE%\.config\pdf2zh\config.v3.toml` SHA-256: `4D28C6C498E987B346C4849BE89F20AAFB6C04A9CD605746722F846F43EF1F2A` (**전 테스트 `unchanged=True`**)
- `HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\PDFMathTranslate-Desktop*`: **`HkcuGuard.ps1` 전 회 PASS**
- `%LOCALAPPDATA%\PDFMathTranslate-Desktop`: 항목 **`18`개 불변**

---

## 4. 남은 승인 게이트 (미실행)
1. **[게이트 2 — 승인 대기]** `develop/v2.0.0` → `main` 병합
2. **[게이트 3 — 승인 대기]** 공개 저장소(`july0718/PDFMathTranslate-Desktop`) 정식 `v2.0.0` 태그 생성 및 GitHub Release 게시
