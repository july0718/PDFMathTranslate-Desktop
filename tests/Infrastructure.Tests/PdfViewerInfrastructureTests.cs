using System.Text;
using PDFMathTranslate.Infrastructure.Viewer;
using Xunit;

namespace PDFMathTranslate.Infrastructure.Tests;

/// <summary>
/// UT-VIEW-01 (DocumentTokenRegistry: 128-bit tokens, single-file scope, Range 206, revocation -> 404)
/// and UT-VIEW-02 (WebViewSecurityPolicy: same-origin allowlist, dangerous scheme blocking, external link prompt).
/// </summary>
public sealed class PdfViewerInfrastructureTests
{
    [Fact]
    public void UT_VIEW_01_DocumentTokenRegistry_Enforces128BitTokens_SingleFileScope_Range206_AndRevocation()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"pmt-utview01-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            string pdfPath = Path.Combine(tempDir, "doc.pdf");
            byte[] content = Encoding.ASCII.GetBytes("%PDF-1.4\n0123456789ABCDEFGHIJKLMNOPQRSTUVWXYZ\n%%EOF\n");
            File.WriteAllBytes(pdfPath, content);

            using var registry = new DocumentTokenRegistry();
            (string token, string docUrl) = registry.Register(pdfPath);

            // 128-bit hex token (32 lowercase hex chars) on same-origin /doc/<token>
            Assert.Equal(32, token.Length);
            Assert.True(DocumentTokenRegistry.IsValidTokenFormat(token));
            Assert.Equal(DocumentTokenRegistry.DocumentUrlPrefix + token, docUrl);

            // Valid resolution (multiple requests allowed during view lifetime)
            Assert.True(registry.TryResolveFromUri(docUrl, out string resolved1));
            Assert.True(registry.TryResolveFromUri(docUrl + "?ts=123", out string resolved2));
            Assert.Equal(Path.GetFullPath(pdfPath), resolved1);
            Assert.Equal(resolved1, resolved2);

            // Path traversal / parent directory / unknown token rejected
            Assert.False(registry.TryResolveFromUri(DocumentTokenRegistry.DocumentUrlPrefix + "../doc.pdf", out _));
            Assert.False(registry.TryResolveFromUri(DocumentTokenRegistry.DocumentUrlPrefix + token + "/../other.pdf", out _));
            Assert.False(registry.TryResolveFromUri(DocumentTokenRegistry.DocumentUrlPrefix + new string('a', 32), out _));
            Assert.False(registry.TryResolveFromUri("https://evil.example/doc/" + token, out _));

            // HTTP Range 206 parsing + bounded stream slice
            ByteRangeResult range = DocumentTokenRegistry.ParseByteRange("bytes=9-18", content.Length);
            Assert.True(range.IsRangeRequest);
            Assert.True(range.IsSatisfiable);
            Assert.Equal(9, range.Start);
            Assert.Equal(18, range.End);
            Assert.Equal(10, range.Length);
            Assert.Equal($"bytes 9-18/{content.Length}", range.ContentRangeHeader);

            using (Stream slice = DocumentTokenRegistry.OpenSliceStream(resolved1, range.Start, range.Length))
            {
                var buf = new byte[64];
                int read = slice.Read(buf, 0, buf.Length);
                Assert.Equal(10, read);
                Assert.Equal("0123456789", Encoding.ASCII.GetString(buf, 0, read));
            }

            // Unsatisfiable range -> 416
            ByteRangeResult badRange = DocumentTokenRegistry.ParseByteRange($"bytes={content.Length + 10}-", content.Length);
            Assert.True(badRange.IsRangeRequest);
            Assert.False(badRange.IsSatisfiable);

            // Revocation -> immediately returns false (404)
            Assert.True(registry.Revoke(token));
            Assert.False(registry.TryResolveFromUri(docUrl, out _));
        }
        finally
        {
            if (Directory.Exists(tempDir)) Directory.Delete(tempDir, recursive: true);
        }
    }

    [Theory]
    [InlineData("https://pmt-viewer.local/web/viewer.html", ViewerNavigationDecision.Allow)]
    [InlineData("https://pmt-viewer.local/web/viewer.html?mode=compare", ViewerNavigationDecision.Allow)]
    [InlineData("https://pmt-doc.local/0123456789abcdef0123456789abcdef", ViewerNavigationDecision.Allow)]
    [InlineData("about:blank", ViewerNavigationDecision.Allow)]
    [InlineData("blob:https://pmt-viewer.local/abc-123", ViewerNavigationDecision.Block)]
    [InlineData("blob:https://evil.example/abc-123", ViewerNavigationDecision.Block)]
    [InlineData("file:///C:/Windows/System32/cmd.exe", ViewerNavigationDecision.Block)]
    [InlineData("javascript:alert(1)", ViewerNavigationDecision.Block)]
    [InlineData("data:text/html,<script>alert(1)</script>", ViewerNavigationDecision.Block)]
    [InlineData("http://pmt-viewer.local/web/viewer.html", ViewerNavigationDecision.PromptExternalBrowser)]
    [InlineData("https://arxiv.org/abs/2301.00001", ViewerNavigationDecision.PromptExternalBrowser)]
    [InlineData("http://example.com/paper", ViewerNavigationDecision.PromptExternalBrowser)]
    public void UT_VIEW_02_WebViewSecurityPolicy_EnforcesAllowlistAndBlocksDangerousSchemes(
        string uri,
        ViewerNavigationDecision expected)
    {
        Assert.Equal(expected, WebViewSecurityPolicy.EvaluateNavigation(uri));
        Assert.Equal(expected, WebViewSecurityPolicy.EvaluateFrameNavigation(uri));
        Assert.True(WebViewSecurityPolicy.ShouldCancelNewWindow(uri));
        Assert.True(WebViewSecurityPolicy.ShouldCancelDownload(uri));
    }

    [Theory]
    [InlineData("https://pmt-viewer.local/web/viewer.html", true)]
    [InlineData("https://pmt-viewer.local/web/viewer.html?mode=compare", true)]
    [InlineData("https://pmt-doc.local/0123456789abcdef0123456789abcdef", false)]
    [InlineData("http://pmt-viewer.local/web/viewer.html", false)]
    [InlineData("https://pmt-viewer.local.evil.example/web/viewer.html", false)]
    [InlineData("https://evil.example/", false)]
    [InlineData("about:blank", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void UT_VIEW_02_WebMessageSource_OnlyAcceptsViewerOrigin(string? source, bool expectedAllowed)
    {
        Assert.Equal(expectedAllowed, WebViewSecurityPolicy.IsAllowedWebMessageSource(source));
    }
}
