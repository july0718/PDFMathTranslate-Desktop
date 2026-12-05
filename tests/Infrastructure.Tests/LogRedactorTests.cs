using PDFMathTranslate.Infrastructure.Logging;
using Xunit;

namespace PDFMathTranslate.Infrastructure.Tests;

public sealed class LogRedactorTests
{
    // UT-SEC-01: Registered keys, Bearer/sk- tokens, query secrets, and user profile paths must never appear in logs
    [Fact]
    public void UT_SEC_01_Redact_RemovesAllSecretsAndUserProfilePaths()
    {
        var redactor = new LogRedactor(@"C:\Users\alice");
        redactor.RegisterSecrets(new[]
        {
            "custom-deepl-secret-987654",
            "short-secret-xyz"
        });

        string raw =
            "Calling https://api.example.com/v1?api_key=query-secret-111&token=tok-222 " +
            "Authorization: Bearer eyJhbGciOiJIUzI1NiJ9.payload.sig " +
            "key1=sk-proj-abc1234567890xyz " +
            "key2=custom-deepl-secret-987654 " +
            "key3=short-secret-xyz " +
            @"file=C:\Users\alice\Documents\paper.pdf";

        string redacted = redactor.Redact(raw);

        Assert.DoesNotContain("query-secret-111", redacted, StringComparison.Ordinal);
        Assert.DoesNotContain("tok-222", redacted, StringComparison.Ordinal);
        Assert.DoesNotContain("eyJhbGciOiJIUzI1NiJ9", redacted, StringComparison.Ordinal);
        Assert.DoesNotContain("sk-proj-abc1234567890xyz", redacted, StringComparison.Ordinal);
        Assert.DoesNotContain("custom-deepl-secret-987654", redacted, StringComparison.Ordinal);
        Assert.DoesNotContain("short-secret-xyz", redacted, StringComparison.Ordinal);
        Assert.DoesNotContain(@"C:\Users\alice", redacted, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("<USER>", redacted, StringComparison.Ordinal);
        Assert.Contains("[REDACTED]", redacted, StringComparison.Ordinal);
    }
}
