# Third-Party Notices

**PDFMathTranslate Desktop** is an unofficial Windows desktop client that wraps and launches the official upstream PDFMathTranslate-next and BabelDOC engine. It does not modify upstream translation engine source code.

---

## 1. Bundled Components (Redistributed in the Desktop Package)

### Microsoft Edge WebView2 SDK
- **Version:** `1.0.3537.50`
- **Files included in release package:**
  - Root (legacy v1.3.0 rollback compatibility): `Microsoft.Web.WebView2.Core.dll`, `Microsoft.Web.WebView2.WinForms.dll`, `WebView2Loader.dll`, `WebView2-LICENSE.txt`
  - App tree (`app\2.0.0\`): `Microsoft.Web.WebView2.Core.dll`, `Microsoft.Web.WebView2.WinForms.dll`, `Microsoft.Web.WebView2.Wpf.dll`, `WebView2Loader.dll`
- **Copyright:** Copyright (C) Microsoft Corporation. All rights reserved.
- **License:** BSD-3-Clause (see `WebView2-LICENSE.txt` included alongside the binaries and [Microsoft.Web.WebView2 on NuGet](https://www.nuget.org/packages/Microsoft.Web.WebView2)).

### WPF UI (`WPF-UI`)
- **Version:** `4.3.0`
- **Repository:** https://github.com/lepoco/wpfui
- **Files included in release package:** `app\2.0.0\Wpf.Ui.dll`, `app\2.0.0\Wpf.Ui.Abstractions.dll`
- **Copyright:** Copyright (c) Leszek Pomianowski and WPF UI Contributors
- **License:** MIT License

### CommunityToolkit.Mvvm
- **Version:** `8.4.2`
- **Repository:** https://github.com/CommunityToolkit/dotnet
- **Files included in release package:** `app\2.0.0\CommunityToolkit.Mvvm.dll`
- **Copyright:** Copyright (c) .NET Foundation and Contributors
- **License:** MIT License

### Microsoft.Extensions.* & Microsoft.Data.Sqlite (.NET Runtime Packages)
- **Version:** `10.0.15` (`Microsoft.Extensions.Hosting`, `Microsoft.Extensions.Configuration.*`, `Microsoft.Extensions.DependencyInjection.*`, `Microsoft.Extensions.Logging.*`, `Microsoft.Extensions.Options.*`, `Microsoft.Data.Sqlite`, `System.Security.Cryptography.ProtectedData`)
- **Repository:** https://github.com/dotnet/runtime and https://github.com/dotnet/efcore
- **Files included in release package:** `app\2.0.0\Microsoft.Extensions.*.dll`, `app\2.0.0\Microsoft.Data.Sqlite.dll`
- **Copyright:** Copyright (c) .NET Foundation and Contributors
- **License:** MIT License

### SQLitePCLRaw & SQLite (`e_sqlite3`)
- **Repository:** https://github.com/ericsink/SQLitePCL.raw and https://www.sqlite.org/
- **Files included in release package:** `app\2.0.0\SQLitePCLRaw.core.dll`, `app\2.0.0\SQLitePCLRaw.batteries_v2.dll`, `app\2.0.0\SQLitePCLRaw.provider.e_sqlite3.dll`, `app\2.0.0\e_sqlite3.dll`
- **Copyright / License:**
  - **SQLitePCLRaw:** Copyright (c) Eric Sink — Apache License, Version 2.0
  - **SQLite (`e_sqlite3.dll`):** Public Domain (https://www.sqlite.org/copyright.html)

### PDF.js (`pdfjs-dist` official release)
- **Version:** `6.5.438` (`pdfjs-6.5.438-dist.zip`, SHA-256 `fcbe9ba21d9911843e3502adc178a7f549a524a4055f887bedc942e5490c6ba1`)
- **Repository:** https://github.com/mozilla/pdf.js
- **Files included in release package:** `app\2.0.0\web\pdfviewer\` (`build/pdf.mjs`, `build/pdf.worker.mjs`, `build/pdf.renderer.mjs`, `web/viewer.html`, `web/viewer.mjs`, `web/viewer.css`, `web/cmaps/`, `web/standard_fonts/`, `web/locale/`, `web/images/`, `web/iccs/`, `web/wasm/`, and `LICENSE`)
- **Copyright:** Copyright 2012 Mozilla Foundation
- **License:** Apache License, Version 2.0 (see `app\2.0.0\web\pdfviewer\LICENSE` bundled with the package).
- **Subcomponent Notices (bundled inside `app\2.0.0\web\pdfviewer\`):**
  - **Adobe CMap resources:** Copyright 1990-2015 Adobe Systems Incorporated — Apache License, Version 2.0 / BSD-3-Clause (https://github.com/adobe-type-tools/cmap-resources)
  - **Standard Fonts (`LiberationSans-*`, `Foxit*`):** see `web/standard_fonts/LICENSE_LIBERATION` (SIL OFL 1.1) and `web/standard_fonts/LICENSE_FOXIT`.
  - **OpenJPEG (`openjpeg.wasm`), JBIG2 (`jbig2.wasm`), QCMS (`qcms_bg.wasm`), ICC profile (`CGATS001Compat-v2-micro.icc`):** see `web/wasm/LICENSE_*` and `web/iccs/LICENSE` included in the package.
- **Modifications:** Minimal 2-point modification to `web/viewer.html` applied at build time by `scripts/Restore-PdfJs.ps1` (tightening CSP `connect-src` to `https://pmt-viewer.local` / `https://pmt-doc.local` and adding `<script src="pmt-bridge.js" type="module"></script>`). Source maps, debugger, scripting sandbox (`pdf.sandbox.mjs`, `quickjs-eval.*`), and sample PDF are excluded.

---

## 2. Runtime & Upstream Engine Downloaded During Installation (Not Bundled in Standard Release ZIP)

### .NET 10 Windows Desktop Runtime (App-Local)
- **Version:** `10.0.15` (`windowsdesktop-runtime-10.0.15-win-x64.zip` and `dotnet-runtime-10.0.15-win-x64.zip`)
- **Source:** Official Microsoft builds (`https://builds.dotnet.microsoft.com`), verified by SHA-512 pinned in `engine-manifest.json` and installed privately under `<installRoot>\dotnet\`.
- **Copyright:** Copyright (c) .NET Foundation and Contributors
- **License:** MIT License (https://github.com/dotnet/runtime/blob/main/LICENSE.TXT)

During installation, `Install.ps1` either reuses a local copy or downloads the official upstream Windows release directly from GitHub (`pdf2zh-v2.10.2-BabelDOC-v0.7.1-with-assets-win64.zip`). These components remain governed by their respective upstream licenses:

### PDFMathTranslate-next (`pdf2zh-next`)
- **Version:** `2.10.2`
- **Repository:** https://github.com/PDFMathTranslate-next/PDFMathTranslate-next
- **License:** GNU Affero General Public License v3.0 (AGPL-3.0)

### BabelDOC
- **Version:** `0.7.1`
- **Repository:** https://github.com/funstory-ai/BabelDOC
- **License:** GNU Affero General Public License v3.0 (AGPL-3.0)

### Notable Python Dependencies in Upstream Distribution
- **PyMuPDF (`pymupdf`)** — AGPL-3.0 (or commercial license from Artifex Software)
- **Gradio (`gradio`)** — Apache-2.0
- **FastAPI (`fastapi`)** — MIT
- **ONNX Runtime (`onnxruntime`)** — MIT
- **OpenCV (`opencv-python-headless`)** — Apache-2.0
- **NumPy (`numpy`)**, **SciPy / scikit-image**, **httpx**, **Pydantic**, **Rich**, **tiktoken** — BSD / MIT / Apache-2.0 (see `site-packages/*.dist-info` in the installed runtime for full license texts)
- **Python 3.13 Runtime & PyStand** — PSF License / MIT

### Document Layout Model & Offline Assets in Upstream `with-assets` Distribution
- **DocLayout-YOLO (`doclayout_yolo_docstructbench_imgsz1024.onnx`)** — AGPL-3.0 (upstream DocLayout-YOLO project)
- **Bundled Fonts (`offline_assets_*.zip`)** — Including Source Han Sans / Source Han Serif (Adobe/Google, SIL OFL 1.1), Noto Sans / Noto Serif / GoNotoKurrent (SIL OFL 1.1), LXGW WenKai (SIL OFL 1.1), Klee One (SIL OFL 1.1), and MaruBuri (Naver, SIL OFL 1.1).
- **Adobe CMap resources** — BSD-3-Clause
- **Microsoft Visual C++ Redistributable** — Optional runtime installers included inside upstream release archives are subject to Microsoft Software License Terms.

---

## 3. Runtime Prerequisite (Installed Separately by User / OS)

### Microsoft Edge WebView2 Runtime
- Pre-installed on Windows 11 and most updated Windows 10 systems.
- Official download: https://developer.microsoft.com/en-us/microsoft-edge/webview2/
