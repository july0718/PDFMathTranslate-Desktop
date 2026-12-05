# 17. Architecture Decision Records

상태: Proposed(Phase 0 검증 대기) / Accepted.

## ADR-001 UI 프레임워크는 WPF
- 상태: Accepted
- 맥락: 기존 C# 자산, Windows 전용, 디자인 자유도, AI 유지보수성.
- 결정: WPF + XAML + MVVM(CommunityToolkit.Mvvm) + WPF UI.
- 대안: WinForms 확장, WinUI 3, Avalonia, WPF+React, Tauri, Electron, PySide6(02 문서 비교).
- 결과: 기존 net48 로직 재사용, Fluent 스타일. WinForms는 수명주기 도구에만 잔존.

## ADR-002 .NET 10 LTS framework-dependent + 앱 전용 런타임
- 상태: **Accepted** (Phase 0 RT-01 PASS)
- 맥락: self-contained는 v1.3.0 업데이트 100MB 상한 초과(MIG-02 B 확인), 전역 런타임 설치는 관리자 권한 필요.
- 결정: `<installRoot>\app\2.0.0\` + `<installRoot>\dotnet\` 레이아웃. `AppHostDotNetSearch=AppRelative`, `AppHostRelativeDotNet=..\..\dotnet`. `windowsdesktop-runtime` + `dotnet-runtime` **두 zip 모두** SHA-512 검증 후 `<installRoot>\dotnet\`에 해제(R-1). net48 Launcher 스텁은 실행 전 `dotnet\host\fxr\10.*` 및 `shared\Microsoft.WindowsDesktop.App\10.*`를 확인하고 누락 시 자체 복구 UI를 띄워 apphost 기본 오류 대화상자를 노출하지 않는다(R-2).
- 대안(보류): `DOTNET_ROOT_X64`, `dotnet exec`, WPF net48 Plan B — RT-01 통과로 불필요.
- 결과: 런타임 패치 책임을 앱/Updater가 짐(R-18).

## ADR-003 백엔드 연동은 임베디드 Python 브리지(stdio JSON Lines)
- 상태: **Accepted** (Phase 0 IT-BR-02~08 PASS)
- 맥락: 공식 HTTP API 없음, Gradio API 불안정, CLI는 진행률·오류 구분 불가. 공개 Python API는 진행 이벤트·취소·결과를 제공.
- 결정: 앱 소유 `backend/pmt_bridge/`를 엔진 `python.exe -I -X utf8`로 실행, 작업당 1프로세스, `CREATE_SUSPENDED` → `AssignProcessToJobObject(KILL_ON_JOB_CLOSE)` → `ResumeThread`(F-07), `CREATE_NO_WINDOW`. 호스트 stdin은 BOM 없는 UTF-8, 브리지는 선행 U+FEFF 무시(F-01), `start→accepted` 30s 타임아웃 및 시작 전 프로토콜 오류 시 즉시 Job 종료(F-02), stdout fd 분리(F-08).
- 측정: 기동→`hello` 약 8s, `start`→`stages` 12~15s(엔진 고유 비용).
- 대안: 상주형 브리지 — 장애 격리·단순성을 위해 v2.0.0 미채택(파일 선택 시 pre-warm은 Phase 3 선택).
- 결과: 엔진 무수정, 포트 미사용, 버전 차이는 어댑터로 흡수.

## ADR-004 수명주기 도구는 .NET Framework 4.8 유지, 로직은 공유 소스
- 상태: Accepted
- 맥락: v1.3.0이 스테이징된 Updater를 단일 파일로 복사해 실행(C8), 앱 손상 시에도 유지보수 동작 필요, .NET 10 런타임 손상 시 복구 필요.
- 결정: Launcher/Updater/Setup은 net48 단일 파일. Lifecycle 코드는 다중 타깃 프로젝트 + net48 EXE에 소스 링크.
- 결과: JSON 처리 shim(`JsonCompat`) 필요.

## ADR-005 v1.3.0 → v2.0.0은 v2 Updater가 수행하는 직접 마이그레이션
- 상태: **Proposed 유지** (MIG-02 PASS; MIG-01/03은 Phase 7a 완료 게이트, 테스트 저장소 사용자 승인 후 실행)
- 결정: 루트 런처 스텁(FileVersion 2.0.0.0) + 루트 필수 파일 8종(WebView2 WinForms DLL 포함)으로 v1.3.0 검증 통과, 런타임은 앱 zip에 넣지 않고 Updater가 별도 프로비저닝(R-3), 빌드에 해제 합계 90MB 경고·100MB 실패 검사 추가(R-4). 스테이징 v2 Updater가 런타임 프로비저닝 → 백업 → 트리 배치 → 핸드셰이크 → 커밋, 실패 시 v1.3.0 복원.
- 대안: v1.3.1 중간 버전(Plan B), Setup.exe 수동 업그레이드.
- 결과: 중간 버전 없이 업그레이드 가능(Phase 7a MIG-01/03 최종 검증).

## ADR-006 PDF 뷰어는 PDF.js + WebView2
- 상태: **Accepted (예비)** (Phase 0 PT-01 예비 PASS: pdf.js 6.5.438, 1,000p 첫 페이지 118~163 ms; 전체 PT-02/03은 Phase 5 측정)
- 결정: pdf.js `6.5.438` 고정. 숨겨진 뷰어 탭은 백그라운드 스로틀링으로 렌더 지연되므로 탭 활성화 시 재렌더 트리거.
- 대안: Edge 내장 뷰어(동기 제어 불가), Windows.Data.Pdf/PDFium(직접 구현 부담).

## ADR-007 데이터 저장: JSON 설정 + SQLite 기록 + DPAPI 비밀, 원본 설정은 읽기 전용
- 상태: Accepted
- 결과: 원본 `config.v3.toml`과 충돌 없음, 키 평문 저장 회피.

## ADR-008 원본 WebUI는 레거시 모드로 유지
- 상태: Accepted
- 결정: 명시적 실행, 별도 창, 동의·경고, 자체 기능과 설정 비동기화.

## ADR-009 사용자 데이터는 `<installRoot>\userdata`
- 상태: Accepted
- 맥락: 사용자별 설치, 단일 위치에서 유지보수·제거 정책 적용 용이. 제거 시 기본 보존.
- 대안: `%APPDATA%`(로밍) — DPAPI 키가 로밍되는 장점 있으나 위치 분산, 기각.

## ADR-010 작업 동시성 기본 1
- 상태: Accepted
- 맥락: 엔진이 내부적으로 병렬 요청(pool_max_workers), 서비스 요청 제한·메모리.
- 결정: 기본 1, 최대 2.

## ADR-011 Activity 기반 fail-closed 업데이트/제거 차단
- 상태: Accepted
- 맥락: v1.3.0 `IsTranslationBusy`는 대기열만 감지·fail-open.
- 결정: named mutex + activity.json, 판정 불가 시 차단.
