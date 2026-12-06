# Phase 5 — PDF 뷰어 (PDF.js `6.5.438` + WebView2) 검증 결과

- 작성일: 2026-12-06
- 브랜치: `develop/v2.0.0`
- 개발 루트: `<repo>\.devenv` (`.NET SDK 10.0.404`, 앱 전용 런타임 `.NET 10.0.15`, `Microsoft.Web.WebView2` **`1.0.3537.50`** 유지)
- PDF.js 자산: `pdfjs-6.5.438-dist.zip` (`6,540,268 B`, SHA-256 `fcbe9ba21d9911843e3502adc178a7f549a524a4055f887bedc942e5490c6ba1`)
- 제품 버전: `1.3.0` 유지 (`VERSION` / `desktopAppVersion` 무변경)

## 1. 커밋 목록

| 순서 | 커밋 | 요약 |
|---|---|---|
| (Phase 4 잔여) | `2345254` | `[v2 Phase 4] split bridge stderr to bridge-stderr.log so job.log is never overwritten` |
| 1 | `5984d7e` | `[v2 Phase 5] add Restore-PdfJs.ps1 (6.5.438), pmt-bridge.js, same-origin doc spec, and packaging` |
| 2 | `4b3faf7` | `[v2 Phase 5] implement DocumentTokenRegistry, WebViewSecurityPolicy, PdfViewerHost, and UT-VIEW-01/02` |
| 3 | `fee2847` | `[v2 Phase 5] implement ViewerViewModel, ViewerPage, MainWindow/History/Translate wiring, and UT-VIEW-03` |
| 4 | `2e79ac1` | `[v2 Phase 5] switch to Option (b) pmt-doc.local CORS, add PDF.js notices, and record PT-01~03 results` |
| 5 | *(본 커밋)* | `[v2 Phase 5] harden WebView2 security policy, hide open/download buttons, and re-measure PT-01~03` |

## 2. 핵심 설계 결정 및 원본 패치 목록

### 2.1 문서 Origin 결정: Option (b) (`https://pmt-doc.local/<token>` + CORS)
- **실증 근거**: 초기 Option (a)(`https://pmt-viewer.local/doc/<token>`) 실측 시 WebView2의 `SetVirtualHostNameToFolderMapping("pmt-viewer.local", ...)`가 `WebResourceRequested`보다 먼저 요청을 가로채 파일 미존재 시 `net::ERR_FILE_NOT_FOUND`를 반환함을 확인.
- **해결**: 정적 뷰어 자산은 `https://pmt-viewer.local/`(가상 호스트 매핑)에서 제공하고, 문서 스트림은 별도 호스트 `https://pmt-doc.local/<token>`으로 `WebResourceRequested`에서 직접 응답.
- `?file=` 쿼리 파라미터(`viewer.mjs`의 `validateFileURL` 동일 origin 검사)를 쓰지 않고 `pmt-bridge.js`에서 `PDFViewerApplication.open({ url, rangeChunkSize: 65536 })`로 열며, `pmt-doc.local` 응답에 `Access-Control-Allow-Origin: https://pmt-viewer.local`, `Access-Control-Allow-Methods: GET, HEAD, OPTIONS`, `Access-Control-Allow-Headers: Range`, `Access-Control-Expose-Headers: Accept-Ranges, Content-Range, Content-Length`, `Cache-Control: no-store` 및 `OPTIONS` 204 preflight 응답을 부여.
- 설계 문서 [10_PDF_VIEWER_DESIGN.md](../10_PDF_VIEWER_DESIGN.md) §2·§4를 Option (b)에 맞게 일치시켰음.

### 2.2 토큰 수명 정책
- 128비트 암호학적 무작위 토큰(32자리 소문자 hex, `RandomNumberGenerator.GetBytes(16)`).
- 단일 파일 1개만 매핑(부모 폴더 노출 금지), 뷰 수명 동안 복수 HTTP `Range` (`206 Partial Content`) 요청 허용.
- 문서 전환 또는 뷰 닫힘 시 즉시 폐기(`Revoke`), 폐기 후 요청 시 `404 Not Found` 반환.

### 2.3 PDF.js `6.5.438` 원본 파일 패치 목록 (`scripts/Restore-PdfJs.ps1`)
- **`web/viewer.mjs`**: 패치 **0건** (무수정; `webviewerloaded` 이벤트의 `PDFViewerApplicationOptions`와 `web/pmt-bridge.js`로만 제어).
- **`web/viewer.html`**: 최소 **2개 지점** 패치:
  1. CSP `connect-src` 강화: `connect-src * blob: data:;` → `connect-src 'self' https://pmt-viewer.local https://pmt-doc.local blob: data:; object-src 'none'; frame-src 'none';`
  2. 브리지 스크립트 삽입: `<script src="viewer.mjs" type="module"></script>` 직전에 `<script src="pmt-bridge.js" type="module"></script>` 추가.
- **추가 복사**: `assets/desktop.ico` → `favicon.ico` (404 콘솔 오류 방지).
- **번들 제외 파일**: 모든 `*.map`, `build/pdf.sandbox.mjs`, `web/debugger.css`, `web/debugger.mjs`, `web/compressed.tracemonkey-pldi-09.pdf`, `web/wasm/quickjs-eval.js`, `web/wasm/quickjs-eval.wasm`, `web/wasm/LICENSE_QUICKJS`, `web/wasm/LICENSE_PDFJS_QUICKJS`.

### 2.4 설계 10 §3·§4 옵션의 PDF.js `6.5.438` 실재 및 적용 표

| 옵션 | 6.5.438 실재 여부 | 적용 위치 및 값 | 비고 |
|---|---|---|---|
| `enableScripting` | 실재 (`viewer.mjs` `AppOptions`, `pdf.mjs`) | `pmt-bridge.js`: `PDFViewerApplicationOptions.set("enableScripting", false)` | PDF 내 JS 실행 차단, `pdf.sandbox.mjs` 및 `quickjs-eval.*` 번들 제외 |
| `disableAutoFetch` | 실재 (`viewer.mjs` `AppOptions`, `pdf.mjs`) | `pmt-bridge.js`: `AppOptions` + `app.open({ disableAutoFetch: true })` | 전체 선로딩 방지, 가시 영역 기반 범위 요청 |
| `disableStream` | 실재 (`viewer.mjs` `AppOptions`, `pdf.mjs`) | `pmt-bridge.js`: `AppOptions` + `app.open({ disableStream: false })` | 스트리밍 허용 |
| `rangeChunkSize` | `pdf.mjs` `getDocument()` 옵션 실재 (`viewer.mjs` `AppOptions`에는 없음) | `pmt-bridge.js`: `app.open({ url, rangeChunkSize: 65536 })` | 64 KB 범위 청크 |
| `maxCanvasPixels` | 실재 (`viewer.mjs` `AppOptions`) | `pmt-bridge.js`: 단일 모드 `16777216`, 비교 모드(`?mode=compare`) `8388608` | 고배율/비교 모드 메모리 상한 |
| `sidebarViewOnLoad` | 실재 (`viewer.mjs` `AppOptions`) | `pmt-bridge.js`: `PDFViewerApplicationOptions.set("sidebarViewOnLoad", 0)` | 썸네일 사이드바 기본 비활성(`SidebarView.NONE`) |
| `defaultUrl` | 실재 (`viewer.mjs` `AppOptions`) | `pmt-bridge.js`: `PDFViewerApplicationOptions.set("defaultUrl", "")` | 샘플 `compressed.tracemonkey-pldi-09.pdf` 미요청 |
| `externalLinkTarget` | 실재 (`viewer.mjs` `AppOptions`) | `pmt-bridge.js`: `PDFViewerApplicationOptions.set("externalLinkTarget", 0)` | 프레임 내 유지 후 WebView2 `NavigationStarting`이 확인 대화상자 표시 |
| `isEvalSupported` | **해당 없음** (`viewer.mjs` 및 `pdf.mjs` 6.5.438 모두 미존재) | 미설정 (CSP `script-src 'self' 'wasm-unsafe-eval'`로 `eval()` 원천 차단) | PDF.js v5+/v6에서 `eval` 기반 실행 경로가 제거됨 |

## 3. 자동 테스트 및 패키징 검증 결과

### 3.1 빌드 및 패키징 용량
- `scripts\Build.ps1`: **PASS** (경고 0, 오류 0)
- `scripts\Restore-PdfJs.ps1`: 로컬 `.devenv\downloads\pdfjs\pdfjs-6.5.438-dist.zip` SHA-256 검증 통과(`fcbe9ba2...`), 402개 파일 / 9.63 MB(비압축) 복원.
- `scripts\Package.ps1` (`web\pdfviewer` 포함 + `UnsafeZipRegex` 전수 검사 통과):
  - `PDFMathTranslate-Desktop-v1.3.0-win64.zip`: **3,986,813 B** (~3.80 MB; Phase 4 대비 **+3.39 MB**)
  - `PDFMathTranslate-Desktop-Setup-v1.3.0-win64.exe`: **4,134,912 B** (~3.94 MB; Phase 4 대비 **+3.38 MB**)
- `THIRD_PARTY_NOTICES.md`: PDF.js `6.5.438` Apache-2.0 고지, Adobe CMap, OpenJPEG/JBIG2/QCMS 고지 추가 완료.

### 3.2 .NET 단위·통합 테스트 (`dotnet test PDFMathTranslate-Desktop.sln -c Release --no-build --filter "Category!=RealEngine"`)
- 총 **140건 / 140건 PASS** (실패 0, 건너뜀 0)
  - `PDFMathTranslate.Lifecycle.Tests` (`net10.0-windows`): 17 / 17
  - `PDFMathTranslate.Lifecycle.Tests` (`net48`): 17 / 17
  - `PDFMathTranslate.Core.Tests` (`net10.0`): 56 / 56
  - `PDFMathTranslate.Infrastructure.Tests` (`net10.0-windows`): 38 / 38 (`UT-VIEW-01` 토큰/단일파일/Range 206/폐기 404, `UT-VIEW-02` 허용목록·`FrameNavigationStarting`·최상위 `blob:` 차단·`IsAllowedWebMessageSource`·`ShouldCancelDownload` 21케이스, Phase 4 `IT-BR-01` 2회차 `job.log` 보존 포함)
  - `PDFMathTranslate.App.Tests` (`net10.0-windows`): 12 / 12 (`UT-VIEW-03` 동기 스크롤 재귀 방지·100ms 디바운스·페이지 수 불일치 비활성·`LoadFromTranslation`)

### 3.3 보안 보강 내역 (커밋 5)
- `FrameNavigationStarting`: `WebViewSecurityPolicy.EvaluateFrameNavigation` 적용(CSP `frame-src 'none'`과 이중 방어).
- `WebMessageReceived`: `e.Source`가 `https://pmt-viewer.local/`로 시작하지 않으면 무시(`IsAllowedWebMessageSource`).
- `DownloadStarting`: 모든 다운로드 취소(`e.Cancel = true; e.Handled = true`) + `pmt-bridge.js`에서 PDF.js 내장 열기·다운로드·저장 버튼(`downloadButton`, `secondaryDownload`, `secondaryOpenFile`, `pdfjs-open-file-button`, `pdfjs-save-button`)을 DOM `hidden`/`disabled`로 비활성화(인쇄 버튼 유지, 인라인 스타일 미사용으로 CSP 콘솔 오류 0건).
- 최상위 `blob:` 내비게이션: 차단(`ViewerNavigationDecision.Block`). PDF.js 워커·이미지용 blob은 하위 리소스이므로 CSP `worker-src 'self' blob:; img-src 'self' blob: data:;`로 정상 동작하며 최상위 `blob:` 내비게이션은 불필요.
- `SetVirtualHostNameToFolderMapping`: 접근 수준을 `CoreWebView2HostResourceAccessKind.DenyCors`로 변경.

### 3.4 레거시 회귀 테스트 (`LEG-01~06`) 및 보호 기준선
- `Run-BackendTests`, `Run-EngineManagerTests`, `Run-AppUpdateTests`, `Run-MaintenanceTests`, `Test-Installer`, `Package.ps1`, `Test-Setup`, `Test-NoConsoleWindows`: **전 항목 PASS**
- `%USERPROFILE%\.config\pdf2zh\config.v3.toml` SHA-256: `abd93a9f8a671c749c760795dadda0526775fded4312f1e39813761d3f4dacdc` (**불변**)
- 레거시 `root\WebView2` 폴더: **미생성/무변경** 확인 (뷰어 프로필은 `userdata\WebView2Viewer`에만 격리 생성).

## 4. 실측 결과 (`RE-01` 뷰어 표시, `PT-01~03`, CSP 콘솔 오류 0건, 사용자 수동 시연)

### 4.1 자동화 실측 (격리 WPF WebView2 하네스 `.devenv\work\pt-viewer-probe`, 실제 `PdfViewerHost` + `vendor\pdfviewer`)

| 항목 | 측정 방식 / 목표 | 실측 결과 | 판정 |
|---|---|---|---|
| **CSP 콘솔 오류** | CDP `Log.enable` + `Runtime.enable` (`DenyCors` + 강화 CSP + 버튼 숨김 적용) | **`CONSOLE_ERRORS=0`** (`dl=true, sdl=true, sof=true, pr=false`) | **PASS** |
| **RE-01 뷰어 표시** | Phase 4 한글 번역본 `re04-a-1p.ko.dual.pdf` (184 KB, 1p) | `DocumentLoaded` **640 ms** (1페이지 정상 렌더) | **PASS** |
| **PT-01 (1,000p 첫 페이지)** | 1,000p 텍스트 PDF (354 KB), 목표 ≤ 3,000 ms | `DocumentLoaded` **206 ms** | **PASS** |
| **PT-02 (1→500, 500→999, 999→1)** | 뷰어 내부 `performance.now()` (`app.page = target` → `pagerendered`, 5회 반복; **2~5회차는 이미 렌더된 캐시 페이지이므로 첫 회 값이 대표값**), 목표 ≤ 1,000 ms | `1→500`: `[184.4, 0.3, 0.2, 0.2, 0.2]` (대표값 **184.4 ms**)<br>`500→999`: `[29.4, 0.6, 0.1, 0.1, 0.1]` (대표값 **29.4 ms**)<br>`999→1`: `[1.0, 0.7, 0.1, 0.1, 0.1]` (대표값 **1.0 ms**) | **PASS** |
| **PT-03 (비교 모드 메모리)** | `CoreWebView2.BrowserProcessId` 및 그 자식 프로세스만 합산(타 앱 WebView2 제외), 1,000p 2개 열고 양쪽 1,000p 끝까지 스크롤 후 측정, 목표 ≤ 1.5 GB (1,536 MB) | 단일(6 procs): Private **348.4 MB** / Working Set **507.1 MB**<br>비교(7 procs): Private **479.9 MB** / Working Set **670.8 MB** | **PASS** |
| **프로필 격리** | `userdata\WebView2Viewer` vs `root\WebView2` | `userdata\WebView2Viewer`만 생성, `root\WebView2` 미생성 | **PASS** |

### 4.2 사용자 GUI 수동 시연 결과 (2026-12-06 실시) — **PASS**
- 통과: 기록 화면에서 뷰어 열기, 원본/Mono/Dual 전환, 좌우 비교 및 동기 스크롤, 확대·검색, 외부 링크 확인 대화상자, `file:`/`javascript:` 링크 차단, 1,000p 열기 및 이동, 외부 프로그램으로 열기, `userdata\WebView2Viewer`만 생성, 레거시 `WebView2` 폴더 미생성, 앱 로그 경고·오류 0건, `config.v3.toml` 해시 불변.

## 5. 미실행 항목 (정직 기록)

| 항목 | 상태 | 사유 / 예정 |
|---|---|---|
| 원격 GitHub Actions CI | 미실행 | 사용자 push 승인 후 실행 및 결과 보고 예정 |

## 6. Phase 5 수동 시연 절차 (격리 환경)

1. 최신 앱을 `.devenv\rt-test\app\1.3.0`에 발행하고 격리 `userdata`로 실행합니다:
   ```powershell
   $dev = "C:\Users\july0\Desktop\PDFMathTranslate-Desktop\.devenv"
   $env:DOTNET_CLI_HOME = "$dev\clihome"
   $env:NUGET_PACKAGES  = "$dev\nuget"
   & "$dev\sdk\dotnet.exe" publish src\App\PDFMathTranslate.App.csproj -c Release -r win-x64 --self-contained false -o "$dev\rt-test\app\1.3.0"

   $env:PMT_ENGINE_ROOT = "$dev\runtime\versions\v2.10.2\pdf2zh"
   $env:PMT_BRIDGE_HOME = "$dev\home"
   & "$dev\rt-test\app\1.3.0\PDFMathTranslate.App.exe" --userdata "$dev\work\re05-userdata"
   ```
2. **단일 보기 / 검색 / 확대**: `PDF 뷰어` 탭에서 `[PDF 열기]`로 `.devenv\work\re04b-userdata\out\re04-a-1p.ko.dual.pdf` 또는 20페이지 PDF를 열어 한글/수식 렌더링, 배율 변경(`페이지 너비`, `150%`), 본문 검색(`[다음]`/`[이전]`)이 정상 동작하는지 확인합니다.
3. **좌우 비교 및 동기 스크롤**: `[좌우 비교]` 클릭 → `[비교 PDF 열기]`로 같은 페이지 수의 PDF를 열어 한쪽 스크롤 시 반대쪽이 동기 이동하는지 확인하고, 다른 페이지 수의 PDF를 열면 `동기 스크롤`이 자동 비활성화되는지 확인합니다.
4. **외부 링크 확인/차단**: 하이퍼링크가 있는 PDF에서 외부 `https://` 링크 클릭 시 확인 대화상자가 뜨고, `아니오` 선택 시 뷰어가 이탈하지 않으며 `예` 선택 시 기본 브라우저로 열리는지 확인합니다.
5. **번역 기록 → 뷰어 연동**: `번역 기록` 또는 `문서 번역` 완료 결과에서 `[뷰어에서 열기]` 클릭 시 뷰어로 이동하며 원본/Mono/Dual 빠른 전환 버튼이 동작하는지 확인합니다.
6. **격리 확인**: `.devenv\work\re05-userdata\WebView2Viewer`만 생성되고 레거시 `root\WebView2`와 `config.v3.toml` SHA-256(`abd93a9f8a671c749c760795dadda0526775fded4312f1e39813761d3f4dacdc`)이 불변인지 확인합니다.
