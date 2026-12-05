// PDFMathTranslate Desktop v2.0.0 — PDF.js 6.5.438 WebView2 Bridge
// Configures PDFViewerApplicationOptions on webviewerloaded (no viewer.mjs patches)
// and bridges C# <-> JS postMessage commands/events.

const params = new URLSearchParams(window.location.search);
const isCompareMode = params.get("mode") === "compare";
const maxCanvasPixels = isCompareMode ? 8388608 : 16777216;

let app = null;
let initialized = false;
let suppressPageEventUntil = 0;

function postToHost(payload) {
  try {
    if (window.chrome && window.chrome.webview) {
      window.chrome.webview.postMessage(payload);
    }
  } catch {
    // Running outside WebView2 host.
  }
}

function hideBuiltInFileAndDownloadButtons() {
  // Hide PDF.js built-in open/download/save buttons (print remains available);
  // uses DOM hidden attribute (zero inline styles -> 0 CSP issues).
  const idsToHide = [
    "openFile",
    "secondaryOpenFile",
    "downloadButton",
    "secondaryDownload",
    "pdfjs-open-file-button",
    "pdfjs-save-button",
  ];
  for (const id of idsToHide) {
    const el = document.getElementById(id);
    if (el) {
      el.hidden = true;
      el.setAttribute("disabled", "true");
    }
  }
}

document.addEventListener("webviewerloaded", () => {
  hideBuiltInFileAndDownloadButtons();
  const options = window.PDFViewerApplicationOptions;
  if (options) {
    options.set("defaultUrl", "");
    options.set("enableScripting", false);
    options.set("disableAutoFetch", true);
    options.set("disableStream", false);
    options.set("maxCanvasPixels", maxCanvasPixels);
    options.set("sidebarViewOnLoad", 0); // SidebarView.NONE
    options.set("externalLinkTarget", 0); // NONE: stay in-frame so WebView2 NavigationStarting intercepts
    options.set("workerSrc", "../build/pdf.worker.mjs");
  }

  app = window.PDFViewerApplication;
  if (!app || !app.initializedPromise) return;

  app.initializedPromise.then(() => {
    hideBuiltInFileAndDownloadButtons();
    initialized = true;
    const bus = app.eventBus;
    if (bus) {
      bus.on("documentloaded", () => {
        postToHost({
          type: "loaded",
          pageCount: app.pagesCount || 0,
        });
      });

      bus.on("pagesinit", () => {
        if (app.pdfViewer) {
          app.pdfViewer.currentScaleValue = "page-width";
        }
      });

      bus.on("pagechanging", (evt) => {
        if (Date.now() < suppressPageEventUntil) return;
        postToHost({
          type: "pageChanged",
          page: evt.pageNumber,
          pageCount: app.pagesCount || 0,
        });
      });

      bus.on("scalechanging", (evt) => {
        postToHost({
          type: "scaleChanged",
          scale: evt.scale,
          presetValue: evt.presetValue || null,
        });
      });

      bus.on("documenterror", (evt) => {
        postToHost({
          type: "error",
          code: "DOCUMENT_ERROR",
          message: evt && evt.message ? String(evt.message) : "Failed to load PDF document.",
        });
      });
    }

    postToHost({ type: "ready" });
  });
});

async function handleHostMessage(raw) {
  const msg = typeof raw === "string" ? JSON.parse(raw) : raw;
  if (!msg || typeof msg.type !== "string") return;

  if (!app) {
    app = window.PDFViewerApplication;
  }
  if (!app) return;
  if (!initialized && app.initializedPromise) {
    await app.initializedPromise;
  }

  switch (msg.type) {
    case "open": {
      if (!msg.url || typeof msg.url !== "string") return;
      try {
        await app.open({
          url: msg.url,
          rangeChunkSize: 65536,
          disableAutoFetch: true,
          disableStream: false,
        });
      } catch (err) {
        postToHost({
          type: "error",
          code: "OPEN_FAILED",
          message: err && err.message ? String(err.message) : String(err),
        });
      }
      break;
    }

    case "goToPage": {
      const target = Number(msg.page);
      if (!Number.isFinite(target) || target < 1) return;
      const clamped = Math.min(Math.max(1, Math.floor(target)), app.pagesCount || target);
      if (app.page !== clamped) {
        // Prevent recursive sync-scroll feedback loops
        suppressPageEventUntil = Date.now() + 180;
        app.page = clamped;
      }
      break;
    }

    case "setScale": {
      if (!app.pdfViewer || msg.value === undefined || msg.value === null) return;
      app.pdfViewer.currentScaleValue = String(msg.value);
      break;
    }

    case "find": {
      if (!app.eventBus) return;
      const query = typeof msg.query === "string" ? msg.query : "";
      const findPrevious = Boolean(msg.previous);
      app.eventBus.dispatch("find", {
        source: window,
        type: msg.again ? "again" : "",
        query,
        caseSensitive: false,
        entireWord: false,
        highlightAll: true,
        findPrevious,
      });
      break;
    }

    case "forceRender": {
      if (app.pdfViewer && typeof app.pdfViewer.update === "function") {
        app.pdfViewer.update();
      }
      if (typeof app.forceRendering === "function") {
        app.forceRendering();
      }
      break;
    }

    case "close": {
      if (typeof app.close === "function") {
        await app.close();
      }
      break;
    }
  }
}

if (window.chrome && window.chrome.webview) {
  window.chrome.webview.addEventListener("message", (event) => {
    handleHostMessage(event.data).catch((err) => {
      postToHost({
        type: "error",
        code: "BRIDGE_ERROR",
        message: err && err.message ? String(err.message) : String(err),
      });
    });
  });
}

// Phase 0 R-5: Re-trigger rendering when a hidden viewer tab becomes visible again.
document.addEventListener("visibilitychange", () => {
  if (document.visibilityState === "visible" && app && app.pdfViewer) {
    app.pdfViewer.update();
    if (typeof app.forceRendering === "function") {
      app.forceRendering();
    }
  }
});
