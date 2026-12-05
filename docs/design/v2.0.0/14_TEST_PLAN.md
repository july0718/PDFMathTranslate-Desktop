# 14. 테스트 계획

표기: 자동화 = A(CI 자동) / N(야간·수동 트리거 자동) / M(수동). 구분 = Mock(대역) / Real(실엔진·실서비스·실OS).

## 0. 기존 테스트 유지 (회귀)
| ID | 대상 | 처리 |
|---|---|---|
| LEG-01 | `Run-BackendTests.ps1`(Job Object, busy 판정) | `tests/legacy`로 이동, Lifecycle 소스 경로로 수정, A |
| LEG-02 | `Run-EngineManagerTests.ps1`(19건) | A |
| LEG-03 | `Run-AppUpdateTests.ps1`(33건) | A, v2 규칙 케이스 추가 |
| LEG-04 | `Run-MaintenanceTests.ps1` | A, 신규 폴더 케이스 추가 |
| LEG-05 | `Test-Installer.ps1`, `Test-Setup.ps1` | A |
| LEG-06 | `Test-NoConsoleWindows.ps1` | A, 브리지·런처 포함 |
| LEG-07 | `Test-TranslationSmoke.py`(레거시 WebUI 실번역) | N, Real |

## 1. Unit Test (A, Mock)
| ID | 목적 | 입력 | 예상 결과 / 통과 기준 |
|---|---|---|---|
| UT-SM-01 | 상태 전이 표 전체 | 모든 (상태, 트리거) 조합 | 07 문서 표와 100% 일치, 미허용 전이는 상태 불변 |
| UT-SM-02 | 취소 경합 | CancelRequested 중 result 도착 | Finalizing→Completed, "취소 전 완료" 플래그 |
| UT-OPT-01 | 페이지 범위 파서 | `"1-3,5"`, `" 7- "`, `"0"`, `"3-1"`, `"a"` | 유효/무효 판정 및 정규화 문자열 일치 |
| UT-OPT-02 | 옵션 검증 | Mono=Dual=false, qps=0, 잘못된 정규식 | 해당 필드 오류 키 반환 |
| UT-OPT-03 | 요청 제한 계산 | RPM 240 / 동시 8 / 사용자 | 원본 공식과 동일 `(qps, pool)` |
| UT-Q-01 | 대기열 정렬·우선순위 | 우선순위 혼합 5건 | 기대 순서 |
| UT-Q-02 | 동시 실행 제한 | Max=1, 3건 | 동시에 Running 1건 |
| UT-Q-03 | 일시중지 | 대기 중 Pause | 새 작업 시작 없음, 실행 중 유지 |
| UT-PR-01 | 진행률 정규화·ETA | 스크립트 이벤트 열 | overall 표시 단조, 3분 정지 시 "계산 중" |
| UT-ERR-01 | 오류 분류 | 엔진 오류 문자열 샘플 30종 | 기대 ErrorCode 100% |
| UT-SET-01 | 설정 저장/복원·알 수 없는 필드 보존 | 확장 필드 포함 JSON | round-trip 동일 |
| UT-SET-02 | 손상 설정 | 깨진 JSON | 기본값 로드 + invalid 사본 생성 |
| UT-SEC-01 | 마스킹 | 키 포함 로그 | 키 원문 0회 등장 |
| UT-VER-01 | 버전 비교 | `v2.0.0`, `2.0.0.0`, `v1.10.0` | 기존 CompareSemver와 동일 결과 |
| UT-MIG-01 | 데이터 마이그레이션 | schema 0→1, 상위 스키마 | 백업 생성, 상위는 읽기 전용 |
| UT-VM-01 | TranslateViewModel 검증·시작 활성화 | Fake 서비스 | 조건별 CanExecute |
| UT-VM-02 | QueueViewModel 스냅샷 반영 | 이벤트 1,000건/초 | UI 갱신 ≤ 4회/초, 최종값 정확 |
| UT-GL-01 | 용어집 CSV 검증 | 헤더 누락, BOM, 중복 | 오류/경고 목록 |
| UT-PKG-01 | `app-files.json` 검증 | 해시 불일치/누락/추가 파일 | 거부 |
| UT-ACT-01 | ActivityRegistry | 보유/미보유/고아 파일 | EnsureIdle 판정 정확, fail-closed |

## 2. Integration Test
| ID | 목적 | 입력/조건 | 예상 결과 | 자동화 | 구분 |
|---|---|---|---|---|---|
| IT-BR-01 | 브리지 프로토콜 | fake engine 모듈(파이썬 대역)로 이벤트 재생 | 메시지 순서·필드 정확, stdout 오염 없음 | A | Mock |
| IT-BR-02 | 브리지 selftest | 실제 v2.10.2 엔진 | hello capabilities·버전 일치, 60s 이내 | N | Real |
| IT-BR-03 | 실번역 1페이지 | SiliconFlowFree, 샘플 PDF(`Test-TranslationSmoke.py`의 생성기 재사용) | mono/dual 생성, 한글 추출 | N | Real |
| IT-BR-04 | 취소 | 20페이지 문서 번역 중 취소 | 10s 이내 종료, 잔여 python 프로세스 0 | N | Real |
| IT-BR-05 | 앱 강제 종료 | 번역 중 앱 프로세스 kill | Job 종료로 python/pythonw 0개, 재시작 시 Interrupted | N | Real |
| IT-BR-06 | 오류 매핑 | 잘못된 OpenAI 키 | AUTH_FAILED | N | Real |
| IT-BR-07 | 무콘솔 | 번역 전 과정 창 열거 | 콘솔/PowerShell 창 0 | N | Real |
| IT-BR-08 | config.v3.toml 불변 | 번역 전후 해시 | 동일 | N | Real |
| IT-BR-09 | describe 스키마 | v2.10.2 | 24개 서비스·필드 추출 | N | Real |
| IT-ST-01 | SQLite 동시성·복구 | 상태 전이 중 프로세스 kill | DB 무결성 OK | A | Mock |
| IT-SEC-01 | DPAPI 라운드트립 | 키 저장/조회/삭제 | 동일, 파일 평문 미포함 | A | Real(OS) |
| IT-LC-01 | 엔진 설치·롤백 | 로컬 HTTP 가짜 GitHub | 기존 테스트 + 브리지 selftest 단계 | A | Mock |
| IT-LC-02 | 앱 업데이트 v2→v2.0.1 | 로컬 HTTP | 새 app 폴더 전환·핸드셰이크·롤백 | A | Mock |
| IT-RT-01 | 런타임 프로비저닝 | 로컬 HTTP + 실제 런타임 zip 사본 | SHA-512 검증·원자적 배치, 손상 zip 거부 | A | Mock |

## 3. Migration Test (구현 시작 전 Phase 0 필수 포함)
| ID | 목적 | 조건 | 통과 기준 | 자동화 |
|---|---|---|---|---|
| MIG-01 | **공개 v1.3.0 바이너리 → v2.0.0 실제 업데이트** | 격리 설치(공개 v1.3.0 Setup `--silent --install-root <test> --skip-registry`), manifest `desktopRepo`=테스트 저장소, 테스트 저장소에 v2.0.0 후보 릴리스 | v1.3.0 UI의 업데이트로 v2.0.0 기동, 핸드셰이크 OK, 엔진·WebView2·logs 무변경 | M→N |
| MIG-02 | 100MB/경로 규칙 | v2 ZIP | `Test-PackageRules.ps1` 통과(v1.3.0 정규식 그대로) | A |
| MIG-03 | 오프라인 업데이트 | 네트워크 차단 상태에서 MIG-01 | 런타임 단계 실패 → 루트 파일 무변경, v1.3.0 재실행 | M |
| MIG-04 | 핸드셰이크 실패 자동 롤백 | v2 앱이 FAIL 기록하도록 테스트 빌드 | v1.3.0 복원·재실행 | N |
| MIG-05 | 수동 롤백 v2→v1.3.0 | v2 설치 후 "이전 버전 복구" | v1.3.0 정상 실행·번역(레거시) | M |
| MIG-06 | 크래시 복구 | Replacing 단계에서 Updater kill | 스텁/v1.3.0 어느 쪽 실행해도 v1.3.0으로 복구 | N |
| MIG-07 | 재업그레이드 | MIG-05 이후 다시 v2 | 기존 app/dotnet 재사용 | M |

## 4. UI Test (FlaUI, N 또는 M)
| ID | 시나리오 | 통과 기준 |
|---|---|---|
| UI-01 | PDF Drag & Drop(단일·다중·폴더) | 목록 반영, 비PDF 거부 메시지 |
| UI-02 | 언어 선택·교체 | 값 교체 |
| UI-03 | 서비스 선택·키 입력 | 동적 폼 표시, 저장 후 마스킹 |
| UI-04 | 번역 시작(Fake 백엔드 빌드) | 대기열 이동, 진행 표시 |
| UI-05 | 취소·재시도 | 상태 전환 |
| UI-06 | PDF 미리보기·비교·동기 스크롤 | 페이지 동기 |
| UI-07 | 결과 열기·폴더 열기 | 외부 프로세스 호출(ShellExecute 대역) |
| UI-08 | 설정 저장 후 재실행 | 값 유지 |
| UI-09 | 엔진·앱 업데이트 메뉴 | 화면 표시·작업 중 차단 메시지 |
| UI-10 | 유지보수 관리자 실행 | Updater `--maintenance` 창 |
| UI-11 | 키보드만으로 번역 시작 | 가능 |
| UI-12 | 한/영 전환 | 모든 문자열 전환(누락 키 0, 리소스 검사 자동화 A) |

## 5. 실환경·성능 테스트 (M/N, Real)
| ID | 목적 | 기준 |
|---|---|---|
| RE-01 | SiliconFlowFree 실번역 Mono/Dual | 두 파일 생성, 뷰어 표시 |
| RE-02 | 300~500페이지 문서 번역 | 완료 또는 서비스 오류 시 명확한 오류, 앱 메모리 < 500MB(앱 프로세스만) |
| RE-03 | 장시간(≥60분) 작업 UI 응답성 | UI 스레드 정지 0회 > 200ms(ETW/Dispatcher 측정), 최소화·복원 정상 |
| PT-01 | 1,000페이지 PDF 뷰어 첫 페이지 표시 | ≤ 3초(목표, 측정 후 확정) |
| PT-02 | 1,000페이지 임의 페이지 이동 | ≤ 1초 |
| PT-03 | 비교 모드 메모리 | WebView2 합계 ≤ 1.5GB(목표) |
| PT-04 | 앱 콜드 스타트 | ≤ 3초(엔진 selftest 제외) |
| RE-04 | 실제 오류(네트워크 차단, 잘못된 키, 429) | 12 문서 코드 매핑 |
| RE-05 | 사용자 설정 보존 | 업데이트·롤백 후 settings/secrets/jobs.db 동일 |
| RE-06 | 콘솔 미표시 전 과정 | 0건 |
| RE-07 | 클린 Windows 10/11(Sandbox/VM, WebView2·VC++·.NET 없음) 최초 설치 | Setup으로 설치·번역 성공 |
| RE-08 | 업데이트 실패 롤백(실 GitHub 테스트 저장소) | 이전 버전 복원 |

## 6. 단계별 필수 게이트
- 모든 Phase: 기존 LEG-01~06 통과 + 해당 Phase 단위 테스트 통과.
- Phase 0 종료: IT-BR-02~05, IT-BR-07, MIG-01, MIG-02, RT-01(런타임 구성), 02 문서 Phase 0 항목 통과.
- 릴리스 전: 전체 + RE-01~08, PT-01~04 결과 기록(미달 항목은 릴리스 노트 "미검증/제한"에 명시).
