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

    [Fact]
    public void UT_SEC_01_Redact_MasksPartialOpenAiKeys_AndWindowsUserPathsEvenWithOverride()
    {
        // Even when bridge HomeDirectoryOverride points to a nested .devenv\home folder,
        // arbitrary C:\Users\<name> paths (forward/backslash/JSON-escaped) and partial sk- keys must be masked.
        var redactor = new LogRedactor(@"C:\Users\devuser\Desktop\repo\.devenv\home");
        string raw =
            "Incorrect API key provided: sk-inva*****test. " +
            "Also sk-proj-ab12***99 and sk-1234567890abcdef. " +
            @"Traceback File ""C:\Users\devuser\Desktop\repo\file.py"" and C:/Users/otheruser/docs/a.pdf " +
            @"and json ""C:\\Users\\devuser\\AppData\\Local\\test""";

        string redacted = redactor.Redact(raw);

        Assert.DoesNotContain("sk-inva", redacted, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("sk-proj-ab12", redacted, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("sk-1234567890abcdef", redacted, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("sk-***", redacted, StringComparison.Ordinal);
        Assert.DoesNotContain(@"C:\Users\devuser", redacted, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("C:/Users/otheruser", redacted, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(@"C:\\Users\\devuser", redacted, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("<USER>", redacted, StringComparison.Ordinal);
    }

    [Fact]
    public void UT_SEC_01_Redact_MasksGoogleKeysAndKeyValueSecrets()
    {
        var redactor = new LogRedactor();
        string raw =
            "Invalid Google key AIzaSyDummyTestKey1234567890abcdef " +
            "{\"deepl_auth_key\": \"abc12345-dead-beef:fx\", \"secret_key\": \"my-raw-secret-777\"} " +
            "access_token=tok_live_9876543210";

        string redacted = redactor.Redact(raw);

        Assert.DoesNotContain("AIzaSyDummyTestKey1234567890abcdef", redacted, StringComparison.Ordinal);
        Assert.DoesNotContain("abc12345-dead-beef:fx", redacted, StringComparison.Ordinal);
        Assert.DoesNotContain("my-raw-secret-777", redacted, StringComparison.Ordinal);
        Assert.DoesNotContain("tok_live_9876543210", redacted, StringComparison.Ordinal);
        Assert.Contains("AIza***", redacted, StringComparison.Ordinal);
        Assert.Contains("[REDACTED]", redacted, StringComparison.Ordinal);
    }
}
