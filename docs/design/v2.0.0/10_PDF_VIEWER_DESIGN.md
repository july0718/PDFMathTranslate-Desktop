# 10. PDF 뷰어 아키텍처

## 1. 후보 비교

| 기준 | **PDF.js + WebView2** | WebView2 내장 Edge PDF 뷰어 | Windows.Data.Pdf (WinRT) | PDFium 래퍼(PDFiumCore/Docnet) | 상용 WPF 뷰어 |
|---|---|---|---|---|---|
| 라이선스 | Apache-2.0 | 런타임 내장 | OS | BSD/Apache(래퍼 다양) | 유료/제약 |
| 좌우 동시 표시 | ✅ 인스턴스 2개 | ✅ | ✅(직접 구현) | ✅(직접 구현) | ✅ |
| 동기 스크롤/페이지 이동 API | ✅ JS로 완전 제어 | ✕ 외부 제어 API 없음 | 직접 구현 | 직접 구현 | 제품별 |
| 지연 로딩(1,000p) | ✅ 가시 영역 페이지만 렌더(기본 동작), 범위 요청 로딩 | ✅ | 직접 구현(가상화) | 직접 구현 | 제품별 |
| 텍스트 검색 | ✅ 내장 find | ✅(사용자 조작) | ✕ | 텍스트 추출 직접 | 제품별 |
| 확대/축소 | ✅ | ✅ | 직접 | 직접 | ✅ |
| 설치 용량 | +약 6~10MB(`pdfjs-dist` legacy 빌드 + cmaps + standard_fonts) | 0 | 0 | +5~6MB 네이티브 | 큼 |
| WebView2 재사용 | ✅ 기존 의존성 | ✅ | – | – | – |
| 오프라인 | ✅ 번들 | ✅ | ✅ | ✅ | ✅ |
| 보안 | 로컬 가상 호스트 + 스크립트 실행은 우리가 번들한 viewer만, PDF 내 JS 미실행(PDF.js는 PDF JavaScript 미지원 기본) | Edge 정책 | 양호 | 네이티브 파서 취약점 노출 | 제품별 |
| 개발 난이도 | 중(JS 소량) | 하 | 상 | 상 | 하 |

**결정: PDF.js `6.5.438`(정식 릴리스 `pdfjs-6.5.438-dist.zip`의 `web/` 뷰어를 기반으로 한 최소 커스텀 viewer) + WebView2** (ADR-006 Accepted 예비).
보조: 사용자가 "외부 프로그램으로 열기" 시 OS 기본 연결 프로그램(`ShellExecute`).

## 2. 구조

```text
ViewerPage (WPF)
 ├─ PdfViewerHost(left)  ── WebView2 ─┐
 └─ PdfViewerHost(right) ── WebView2 ─┤ 동일 CoreWebView2Environment(userdata\WebView2Viewer 프로필)
                                      │
   가상 호스트 매핑:
     https://pmt-viewer.local/      → <appDir>\web\pdfviewer\   (읽기 전용, 번들)
     https://pmt-doc.local/<token>  → 문서별 128비트 무작위 토큰 매핑(WebResourceRequested로 **단일 파일 1개만** 스트리밍 응답 + CORS 허용 헤더; 부모 폴더 노출 금지)
```
- 문서 전달(Option (b) 채택 근거): WebView2의 `SetVirtualHostNameToFolderMapping`은 해당 가상 호스트(`pmt-viewer.local`)의 요청을 `WebResourceRequested`보다 먼저 가로채 파일이 없으면 404를 반환한다. 따라서 정적 뷰어 자산은 `https://pmt-viewer.local/`에 두고, 문서 스트림은 별도 호스트 `https://pmt-doc.local/<token>`으로 `WebResourceRequested`가 직접 응답한다. `?file=` 쿼리 파라미터(정식 `viewer.mjs`의 `validateFileURL` 동일 origin 검사)를 쓰지 않고 `pmt-bridge.js`에서 `PDFViewerApplication.open({ url, rangeChunkSize: 65536 })`로 열며, `pmt-doc.local` 응답에 `Access-Control-Allow-Origin: https://pmt-viewer.local`, `Access-Control-Allow-Headers: Range`, `Access-Control-Expose-Headers: Accept-Ranges, Content-Range, Content-Length` 및 `OPTIONS` 204 preflight 응답을 부여한다. 토큰은 뷰 수명 동안 유효(복수 Range `206` 요청 허용)하며 뷰 닫힘·문서 교체 시 즉시 폐기(폐기 후 `404`).
- C# ↔ JS 메시지(`postMessage` JSON): `open{url}`, `goToPage{n}`, `setScale{value|"page-width"}`, `find{query, next}`, 이벤트 `loaded{pageCount}`, `pageChanged{n}`, `scaleChanged{v}`, `error{code}`.
- 동기 스크롤: 한쪽 `pageChanged` → 다른 쪽 `goToPage`(재귀 방지 플래그, 100ms 디바운스). 페이지 수가 다르면 비활성.

## 3. 대용량(약 1,000페이지) 처리
- PDF.js 기본 뷰어는 페이지 플레이스홀더만 만들고 **가시 영역 ± 버퍼 페이지만 렌더링**, 캔버스는 LRU 캐시로 해제한다(뷰어 구현 특성). 추가 설정:
  - `disableAutoFetch=true`, `disableStream=false`, `rangeChunkSize=65536` → 범위 요청 기반 지연 로딩.
  - `maxCanvasPixels` 제한(예: 16,777,216) → 고배율 메모리 폭증 방지.
  - 썸네일 사이드바 비활성(초기 렌더 비용 제거).
  - 비교 모드 시 두 인스턴스 → 메모리 2배를 고려해 `maxCanvasPixels`를 절반으로.
- **Phase 0 실측치(PT-01 예비, R-5)**: `pdfjs-6.5.438-dist.zip`, 1,000p 텍스트 PDF(924 KB) 기준 첫 페이지 렌더 **118~163 ms**(5회 측정, 목표 ≤ 3 s 충족), 1→500p 이동 40~256 ms, 한글 내장 폰트 dual PDF 첫 페이지 116 ms, 메인 스레드 JS 힙 7~9 MB.
  - **숨겨진 탭 스로틀링 주의**: 창/탭이 가려진 상태에서는 백그라운드 스로틀링으로 렌더가 크게 지연되므로, 숨겨진 뷰어 탭이 활성화될 때 재렌더를 트리거한다.
  - **잔여 측정(Phase 5)**: 이미지·수식이 많은 실제 1,000p 논문 표본 및 WebView2 프로세스 총 메모리(PT-02/03). 기준 미달 시 대안: 단일 뷰 모드 권장, `maxCanvasPixels` 하향.

## 4. 보안 정책
- WebView2 설정: `AreDevToolsEnabled=false`(릴리스), `AreDefaultContextMenusEnabled=false`, `IsWebMessageEnabled=true`, `AreHostObjectsAllowed=false`, `IsGeneralAutofillEnabled=false`, `IsPasswordAutosaveEnabled=false`.
- 네비게이션 허용 목록: `https://pmt-viewer.local/*`, `https://pmt-doc.local/*`만. 그 외 `NavigationStarting` 취소, PDF 내 링크(http/https)는 사용자 클릭 시 확인 대화상자 후 기본 브라우저로. `file://`, `javascript:` 등 차단. `NewWindowRequested` 항상 처리(새 창 금지).
- CSP(viewer.html 메타): 정식 `viewer.html`의 CSP를 강화하여 `default-src 'none'; script-src 'self' 'wasm-unsafe-eval'; worker-src 'self' blob:; style-src 'self'; img-src 'self' blob: data:; media-src blob:; font-src 'self' data:; connect-src 'self' https://pmt-viewer.local https://pmt-doc.local blob: data:; object-src 'none'; frame-src 'none'; base-uri 'none'; form-action 'none';` 적용.
- PDF.js 6.5.438 설정: `enableScripting=false`, `disableAutoFetch=true`, `disableStream=false`, `sidebarViewOnLoad=0`, `defaultUrl=""`, `maxCanvasPixels`(16,777,216 / 비교 모드 8,388,608), `open({ url, rangeChunkSize: 65536 })`. (`isEvalSupported`는 PDF.js 6.5.438에 존재하지 않으며 CSP에서 `unsafe-eval` 미허용으로 원천 차단).
- 레거시 WebUI용 WebView2 환경과 **사용자 데이터 폴더를 분리**(`root\WebView2` 기존 유지 / 뷰어는 `userdata\WebView2Viewer`).

## 5. 업데이트·라이선스
- PDF.js 버전은 `web/pdfviewer/VERSION`에 **`6.5.438`**로 고정(`pdfjs-6.5.438-dist.zip`, 6,540,268 B, SHA-256 고정 검증), `THIRD_PARTY_NOTICES.md`에 Apache-2.0 고지 및 NOTICE 포함.
- 빌드 시 `pdfjs-dist` 정식 릴리스 zip을 SHA-256 고정값으로 검증 후 복사(스크립트 `scripts/Restore-PdfJs.ps1`), 저장소에는 커스텀 `viewer.html/js/css`만 커밋.
- ZIP 경로 규칙(v1.3.0 `UnsafeZipRegex`) 준수 여부를 패키징 단계에서 검사(11 문서).
