# Phase 9 RC 검증 계획 (`MIG-01` 재시험 · `RE-07` 클린 설치 · `RE-08` 실 GitHub 실패 롤백)

- 작성일: 2026-12-06
- 대상 브랜치 / 패키지 기준: `develop/v2.0.0` (Phase 9 최종 빌드 `PDFMathTranslate-Desktop-v2.0.0-win64.zip` 및 `PDFMathTranslate-Desktop-Setup-v2.0.0-win64.exe`)
- 테스트 전용 원격 저장소: `july0718/PDFMathTranslate-Desktop-MigrationTest` (운영 저장소 `july0718/PDFMathTranslate-Desktop` 및 실사용자와 완전 분리)

---

## 1. 승인 게이트 및 게시 안전 원칙

사용자 승인 없이 어떠한 원격 릴리스·태그 생성·`main` 병합도 수행하지 않습니다.

| 단계 | 작업 | 승인 필요 여부 | 비고 |
|---|---|---|---|
| **게이트 1** | 테스트 저장소(`MigrationTest`)에 `RE-08` 실패 유도 패키지 및 최종 `v2.0.0-rc.1` 패키지 게시 | **승인 필수** | 공개 저장소 및 운영 사용자 무영향. 공개 저장소에 RC 태그를 올릴 경우 `.github/workflows/release.yml`의 `prerelease: true`로 `v1.3.0` 자동 업데이트에서 자동 차단됨. |
| **게이트 2** | RC 3종 검증(`RE-08`, `MIG-01`, `RE-07`) 결과 보고 후 `develop/v2.0.0` → `main` 병합 | **승인 필수** | 강제 push·이력 재작성 금지 |
| **게이트 3** | 공개 저장소(`july0718/PDFMathTranslate-Desktop`) 정식 `v2.0.0` 태그 생성 및 GitHub Release 게시 | **승인 필수** | `release.yml` 자동 빌드·감사 후 정식 릴리스 게시 |

> **중요 기술 메모 (`prerelease` 플래그와 `v1.3.0` 감지 규칙):**
> - 공개 저장소(`july0718/PDFMathTranslate-Desktop`)에 `v2.0.0-rc.1`을 게시할 때는 반드시 `prerelease: true`여야 기존 `v1.3.0` 운영 사용자에게 노출되지 않습니다(`.github/workflows/release.yml`에 `prerelease: ${{ contains(github.ref_name, '-') }}` 반영 완료).
> - 반면, **수정 없는 공개 `v1.3.0` 바이너리**의 앱 내 자동 업데이트로 테스트하는 `MIG-01` / `RE-08`은 `v1.3.0` `AppUpdateManager`가 `prerelease: true`를 필터링하므로, **격리된 테스트 저장소(`july0718/PDFMathTranslate-Desktop-MigrationTest`)에만** 일반 릴리스(`prerelease: false`)로 임시 게시하여 검증하고 검증 종료 후 정리합니다.

---

## 2. `RE-08`용 실패 유도 전용 패키지 필요 여부 및 설계

- **결론: 예, `RE-08`에는 별도의 실패 유도 전용 패키지가 필요합니다.**
- **사유:**
  - 최종 정상 RC 패키지(`PDFMathTranslate-Desktop-v2.0.0-win64.zip`)는 정상 기동 및 `--verify-update` 핸드셰이크(`OK|2.0.0`)를 통과하므로, 정상 패키지 자체만으로는 실제 GitHub 다운로드 경유 핸드셰이크 실패 자동 롤백을 발동시킬 수 없습니다.
- **안전한 전용 패키지 생성 방식 (제품 소스코드·브랜치 무수정):**
  1. 제품 소스코드(`develop/v2.0.0`)는 일절 수정하지 않습니다.
  2. 임시 로컬 폴더에서 최종 `dist/PDFMathTranslate-Desktop-v2.0.0-win64.zip`을 전개한 뒤, **`app/2.0.0/PDFMathTranslate.App.exe` 1개 파일만** `--verify-update` 인자를 받았을 때 핸드셰이크 파일에 `FAIL|Simulated RE-08 handshake failure`를 기록하고 종료 코드 `99`로 즉시 종료하는 경량 테스트 스텁 EXE(동일 `FileVersion = 2.0.0.0`)로 교체합니다.
  3. 교체된 트리에 대해 `app-files.json`과 ZIP SHA-256(`.sha256`)을 정상 재계산해 `PDFMathTranslate-Desktop-v2.0.0-win64.zip` + `.sha256`을 생성합니다. (ZIP 무결성·`app-files.json`·EXE `FileVersion` 검증을 모두 통과해야 `v1.3.0` 업데이터가 실제 파일 교체 → 신규 앱 기동 → 핸드셰이크 실패 → 자동 롤백 전체 트랜잭션을 수행함.)
  4. 이 전용 패키지는 **오직 `july0718/PDFMathTranslate-Desktop-MigrationTest`** 에만 `v2.0.0-failtest.1` 태그로 임시 게시하고, **`RE-08` 검증 완료 직후 해당 테스트 릴리스를 삭제**한 뒤 정상 RC 패키지(`v2.0.0-rc.1`)를 게시해 `MIG-01`을 수행합니다.

---

## 3. RC 3종 검증 시나리오 및 통과 기준 (Windows Sandbox 격리 실행)

모든 시나리오는 호스트 환경과 완전히 분리된 **Windows Sandbox**에서 수행하며, 호스트의 `HKCU Uninstall`, `%LOCALAPPDATA%\PDFMathTranslate-Desktop`, `%USERPROFILE%\.config\pdf2zh\config.v3.toml`에는 일절 접근하지 않습니다.

### 시나리오 1: `RE-08` — 실제 GitHub 테스트 저장소 경유 업데이트 실패 자동 롤백
- **선행 조건:** [게이트 1 승인] 후 `july0718/PDFMathTranslate-Desktop-MigrationTest`에 `RE-08` 실패 유도 전용 패키지(`v2.0.0-failtest.1`) 임시 게시.
- **절차:**
  1. 클린 Windows Sandbox에 공개 `v1.3.0` 설치(`PDFMathTranslate-Desktop-Setup-v1.3.0-win64.exe --silent`) + `engine-manifest.json`의 `desktopRepo`를 `july0718/PDFMathTranslate-Desktop-MigrationTest`로 지정.
  2. `v1.3.0` 앱 실행 → **도움말 → 데스크톱 앱 업데이트 확인** → `v2.0.0` 다운로드 및 업데이트 승인.
  3. Updater가 실제 GitHub에서 실패 유도 ZIP 다운로드 → SHA-256 검증 → `.NET 10.0.15` 프로비저닝 → `v1.3.0` 백업 → 교체 → `PDFMathTranslate.App.exe --verify-update` 실행 → `FAIL|Simulated RE-08 handshake failure` 감지 → 자동 롤백 수행.
- **통과 기준:**
  - `updates\app\update-state.json`: `state=RolledBack`, 자동 롤백 사유 기록.
  - `desktop-install.json`: `format=2`, `appVersion=1.3.0` 복원.
  - `PDFMathTranslate-Desktop.exe` `FileVersion=1.3.0.0` 복원 및 `v1.3.0` 창 자동 재기동 확인.
  - `runtime\` 엔진·`logs\`·`WebView2\`·`dotnet\` 보존 확인.
- **정리:** 검증 완료 직후 `MigrationTest`에서 실패 유도 릴리스 삭제.

### 시나리오 2: `MIG-01` (재시험) — 최종 패키지의 공개 `v1.3.0` → `v2.0.0` 업데이트
- **선행 조건:** [게이트 1 승인] 후 `july0718/PDFMathTranslate-Desktop-MigrationTest`에 **최종 정상 RC 패키지**(`PDFMathTranslate-Desktop-v2.0.0-win64.zip` + `.sha256`, Phase 9 최종 빌드 산출물) 게시.
- **절차:**
  1. 클린 Windows Sandbox에 공개 `v1.3.0` 설치 + `desktopRepo = july0718/PDFMathTranslate-Desktop-MigrationTest` 지정 + `v2.10.2` 엔진 배치.
  2. `v1.3.0` 앱에서 **도움말 → 데스크톱 앱 업데이트 확인** → `v2.0.0` 업데이트 승인.
  3. 실제 GitHub 다운로드 → SHA-256 및 `app-files.json` 검증 → 앱 전용 `.NET 10.0.15` 다운로드·SHA-512 검증 → v2 앱 기동 및 핸드셰이크 `OK|2.0.0` 커밋 확인.
  4. 전환된 v2 네이티브 앱에서 `문서 번역` (`SiliconFlowFree` 1p 실번역) + `PDF 뷰어` 확인 + `업데이트·유지보수` 화면 확인.
- **통과 기준:**
  - `desktop-install.json`: `format=3`, `appVersion=2.0.0`, `activeAppDir=app/2.0.0`, `previousAppVersion=1.3.0`.
  - `updates\app\update-state.json`: `state=Committed`.
  - 기존 `runtime\versions\v2.10.2`, `WebView2\`, `logs\` 무손실 보존 및 v2 네이티브 번역 성공.
  - `backups\app\v1.3.0` 존재(롤백 가능 상태 유지).

### 시나리오 3: `RE-07` — 클린 Windows 최초 설치 (`Setup.exe`) 및 실번역
- **대상 아티팩트:** Phase 9 최종 `PDFMathTranslate-Desktop-Setup-v2.0.0-win64.exe` (및 `.sha256` 검증).
- **환경:** WebView2 Runtime·VC++ 2015–2022 x64·.NET 10이 사전 설치되어 있지 않은 클린 Windows Sandbox(기본 OS 이미지).
- **절차:**
  1. Sandbox 내부로 `PDFMathTranslate-Desktop-Setup-v2.0.0-win64.exe` 복사 후 더블클릭 실행(GUI 8단계 마법사).
  2. **환경 점검(Step 4)**에서 미설치 전제조건(VC++ x64 / WebView2 등) 감지 및 안내 확인 → 필요 전제조건 설치 후 진행.
  3. **설치 진행(Step 7)**에서 v2 앱 파일 추출, 앱 전용 `.NET 10.0.15` 자동 다운로드·SHA-512 검증, `v2.10.2` 엔진 설치, 바로가기 및 HKCU `설치된 앱` 등록 완료(콘솔 팝업 0건 확인).
  4. 설치 완료 후 **PDFMathTranslate Desktop v2.0.0** 실행 → 최초 실행 마법사 확인 → `SiliconFlowFree` 영→한 1페이지 PDF 실번역 수행.
  5. 생성된 Mono/Dual PDF를 내장 `PDF 뷰어`에서 열어 한글 렌더링 확인.
- **통과 기준:**
  - 관리자 권한 없이 설치 완료(전제조건 VC++/WebView2 설치가 필요한 경우만 별도 안내에 따라 설치).
  - 콘솔 창 0건(`RE-06`), 앱 로그 Error/Critical 0건.
  - Windows 설정 → `설치된 앱`에 `PDFMathTranslate Desktop (Unofficial)` `2.0.0` 정상 등록.
  - 실번역 Mono/Dual PDF 생성 및 내장 PDF 뷰어 정상 표시.

---

## 4. RC 검증 결과 기록 형식
게이트 1 승인 후 위 3종 시나리오를 실행하면, 각 시나리오의 Sandbox 로그(`app-updates.log`, `setup-*.log`, `app-*.log`, `update-state.json`, `desktop-install.json`)와 결과를 `docs/design/v2.0.0/phase9/RESULTS.md`에 추가 기록하고 게이트 2(`main` 병합)·게이트 3(정식 `v2.0.0` 태그/Release) 승인을 요청합니다.
