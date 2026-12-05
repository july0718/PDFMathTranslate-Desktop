using PDFMathTranslate.Core.Domain;
using PDFMathTranslate.Core.Validation;
using Xunit;

namespace PDFMathTranslate.Core.Tests;

public sealed class EngineErrorClassifierTests
{
    // UT-ERR-01: 30 engine error string samples mapped 100% to expected ErrorCode
    [Theory]
    [InlineData("AuthenticationError", "Invalid API key provided", ErrorCode.AuthFailed)]
    [InlineData(null, "HTTP 401 Unauthorized from OpenAI", ErrorCode.AuthFailed)]
    [InlineData(null, "Error code: 403 - Permission denied for model", ErrorCode.AuthFailed)]
    [InlineData(null, "Incorrect API key provided: sk-xxx", ErrorCode.AuthFailed)]
    [InlineData(null, "Authentication failed: bad credentials", ErrorCode.AuthFailed)]
    [InlineData(null, "Invalid token in Authorization header", ErrorCode.AuthFailed)]
    [InlineData(null, "Access denied to DeepL endpoint", ErrorCode.AuthFailed)]
    [InlineData("RateLimitError", "Too many requests", ErrorCode.RateLimited)]
    [InlineData(null, "HTTP 429 rate limit exceeded", ErrorCode.RateLimited)]
    [InlineData(null, "You exceeded your current quota, insufficient_quota", ErrorCode.RateLimited)]
    [InlineData(null, "RPM limit reached, slow down", ErrorCode.RateLimited)]
    [InlineData(null, "TPM limit exceeded for organization", ErrorCode.RateLimited)]
    [InlineData(null, "Quota exceeded for Gemini API", ErrorCode.RateLimited)]
    [InlineData("EncryptedPdfError", "File is encrypted", ErrorCode.InputEncrypted)]
    [InlineData(null, "PDF is encrypted and requires a password", ErrorCode.InputEncrypted)]
    [InlineData(null, "Password protected document cannot be opened", ErrorCode.InputEncrypted)]
    [InlineData(null, "Cannot decrypt PDF without owner password", ErrorCode.InputEncrypted)]
    [InlineData("PdfReadError", "EOF marker not found", ErrorCode.InputCorrupt)]
    [InlineData("FileDataError", "cannot open broken document", ErrorCode.InputCorrupt)]
    [InlineData(null, "Input file is not a valid PDF", ErrorCode.InputCorrupt)]
    [InlineData(null, "Corrupted PDF xref table", ErrorCode.InputCorrupt)]
    [InlineData(null, "PDF syntax error near byte 4096", ErrorCode.InputCorrupt)]
    [InlineData(null, "OSError: [Errno 28] No space left on device", ErrorCode.DiskFull)]
    [InlineData(null, "OSError: [WinError 112] There is not enough space on the disk", ErrorCode.DiskFull)]
    [InlineData("APIConnectionError", "Connection error.", ErrorCode.NetworkError)]
    [InlineData("APITimeoutError", "Request timed out after 30s", ErrorCode.NetworkError)]
    [InlineData(null, "Connection reset by peer", ErrorCode.NetworkError)]
    [InlineData(null, "socket.gaierror: getaddrinfo failed", ErrorCode.NetworkError)]
    [InlineData(null, "SSL certificate verify failed", ErrorCode.NetworkError)]
    [InlineData("ModuleNotFoundError", "No module named 'pdf2zh_next'", ErrorCode.EngineIncompatible)]
    public void UT_ERR_01_Classify_MapsAll30SamplesAccurately(string? engineErrorType, string message, ErrorCode expected)
    {
        TranslationError result = EngineErrorClassifier.Default.Classify(engineErrorType, message);
        Assert.Equal(expected, result.Code);
        Assert.Equal($"Error.{expected}", result.MessageKey);
    }

    [Fact]
    public void Classify_UnknownError_ReturnsUnexpectedRetryable()
    {
        TranslationError result = EngineErrorClassifier.Default.Classify("SomeWeirdError", "something completely unknown");
        Assert.Equal(ErrorCode.Unexpected, result.Code);
        Assert.True(result.Retryable);
    }
}
