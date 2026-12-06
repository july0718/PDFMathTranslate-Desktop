namespace PDFMathTranslate.Infrastructure.Viewer;

public enum ViewerNavigationDecision
{
    Allow,
    Block,
    PromptExternalBrowser
}

/// <summary>
/// Enforces WebView2 navigation allowlist and external link policy for the PDF viewer
/// (10_PDF_VIEWER_DESIGN.md §4).
/// </summary>
public static class WebViewSecurityPolicy
{
    public const string ViewerHost = "pmt-viewer.local";
    public const string ViewerOrigin = "https://pmt-viewer.local";
    public const string DocumentHost = "pmt-doc.local";
    public const string DocumentOrigin = "https://pmt-doc.local";

    public static ViewerNavigationDecision EvaluateNavigation(string? rawUri)
    {
        if (string.IsNullOrWhiteSpace(rawUri))
        {
            return ViewerNavigationDecision.Block;
        }

        string trimmed = rawUri.Trim();
        if (trimmed.Equals("about:blank", StringComparison.OrdinalIgnoreCase))
        {
            return ViewerNavigationDecision.Allow;
        }

        if (!Uri.TryCreate(trimmed, UriKind.Absolute, out Uri? uri))
        {
            return ViewerNavigationDecision.Block;
        }

        // Block top-level blob: navigation unconditionally (PDF.js worker/image blobs are
        // subresources covered by CSP worker-src/img-src, never top-level navigations).
        if (!uri.Scheme.Equals("https", StringComparison.OrdinalIgnoreCase) &&
            !uri.Scheme.Equals("http", StringComparison.OrdinalIgnoreCase))
        {
            return ViewerNavigationDecision.Block;
        }

        // Allow strictly https://pmt-viewer.local/* and https://pmt-doc.local/*
        if (uri.Scheme.Equals("https", StringComparison.OrdinalIgnoreCase) &&
            (uri.Host.Equals(ViewerHost, StringComparison.OrdinalIgnoreCase) ||
             uri.Host.Equals(DocumentHost, StringComparison.OrdinalIgnoreCase)) &&
            uri.IsDefaultPort)
        {
            return ViewerNavigationDecision.Allow;
        }

        // External http/https links from PDF annotations -> cancel in-frame and prompt user
        return ViewerNavigationDecision.PromptExternalBrowser;
    }

    public static ViewerNavigationDecision EvaluateFrameNavigation(string? rawUri)
        => EvaluateNavigation(rawUri);

    public static bool IsAllowedWebMessageSource(string? sourceUri)
    {
        if (string.IsNullOrWhiteSpace(sourceUri)) return false;
        return sourceUri.Trim().StartsWith(ViewerOrigin + "/", StringComparison.OrdinalIgnoreCase);
    }

    public static bool ShouldCancelDownload(string? rawUri) => true;

    public static bool ShouldCancelNewWindow(string? rawUri) => true;
}
