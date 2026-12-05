using System.Text;
using Xunit;

namespace PDFMathTranslate.Lifecycle.Tests;

/// <summary>
/// Cross-target compatibility tests for JsonCompat between net48 (JavaScriptSerializer)
/// and net10.0-windows (System.Text.Json): Korean Unicode escapes, numbers, booleans,
/// arrays, nested objects, and actual update-state.json / desktop-install.json schemas.
/// </summary>
public sealed class JsonCompatCrossTargetTests
{
    // Exact JSON written by net48 JavaScriptSerializer (note \uXXXX escaping and compact formatting)
    private const string Net48UpdateStateJson =
        "{\"format\":2,\"status\":\"Committed\",\"fromVersion\":\"1.3.0\",\"targetVersion\":\"2.0.0\"," +
        "\"backupDir\":\"C:\\\\Users\\\\\\uD14C\\uC2A4\\uD2B8\\\\backups\\\\app\\\\v1.3.0\"," +
        "\"attempt\":3,\"sizeBytes\":39170881,\"ratio\":0.75,\"ok\":true,\"notes\":[\"\\uD55C\\uAE00\",\"v2.0.0\"]," +
        "\"meta\":{\"activeTag\":\"v2.10.2\",\"count\":42}}";

    // Exact JSON written by net10 System.Text.Json (note \uXXXX for non-ASCII by default and literal UTF-8 variant)
    private const string Net10DesktopInstallJson =
        "{\"product\":\"PDFMathTranslate-Desktop\",\"format\":3,\"desktopAppVersion\":\"2.0.0\"," +
        "\"activeTag\":\"v2.10.2\",\"activeAppDir\":\"app/2.0.0\",\"displayName\":\"번역 테스트 앱\"," +
        "\"sizeBytes\":171400000,\"retryCount\":2,\"ratio\":1.25,\"migrated\":true," +
        "\"files\":[\"PDFMathTranslate-Desktop.exe\",\"엔진\\\\설정.json\"]}";

    [Fact]
    public void JsonCompat_ReadsNet48SerializedUpdateState_WithKoreanEscapesAndNumbers()
    {
        var dict = JsonCompat.DeserializeDictionary(Net48UpdateStateJson);
        Assert.NotNull(dict);
        Assert.Equal(2, Convert.ToInt32(dict!["format"]));
        Assert.Equal("Committed", dict["status"]);
        Assert.Equal("1.3.0", dict["fromVersion"]);
        Assert.Equal("2.0.0", dict["targetVersion"]);
        Assert.Equal(@"C:\Users\테스트\backups\app\v1.3.0", dict["backupDir"]);
        Assert.Equal(3, Convert.ToInt32(dict["attempt"]));
        Assert.Equal(39170881L, Convert.ToInt64(dict["sizeBytes"]));
        Assert.Equal(0.75, Convert.ToDouble(dict["ratio"]), precision: 6);
        Assert.Equal(true, dict["ok"]);

        var notes = Assert.IsType<object[]>(dict["notes"]);
        Assert.Equal(new object[] { "한글", "v2.0.0" }, notes);

        var meta = Assert.IsType<Dictionary<string, object>>(dict["meta"]);
        Assert.Equal("v2.10.2", meta["activeTag"]);
        Assert.Equal(42, Convert.ToInt32(meta["count"]));
    }

    [Fact]
    public void JsonCompat_ReadsNet10SerializedDesktopInstall_WithLiteralKoreanAndNumbers()
    {
        var dict = JsonCompat.DeserializeDictionary(Net10DesktopInstallJson);
        Assert.NotNull(dict);
        Assert.Equal("PDFMathTranslate-Desktop", dict!["product"]);
        Assert.Equal(3, Convert.ToInt32(dict["format"]));
        Assert.Equal("2.0.0", dict["desktopAppVersion"]);
        Assert.Equal("v2.10.2", dict["activeTag"]);
        Assert.Equal("app/2.0.0", dict["activeAppDir"]);
        Assert.Equal("번역 테스트 앱", dict["displayName"]);
        Assert.Equal(171400000L, Convert.ToInt64(dict["sizeBytes"]));
        Assert.Equal(2, Convert.ToInt32(dict["retryCount"]));
        Assert.Equal(1.25, Convert.ToDouble(dict["ratio"]), precision: 6);
        Assert.Equal(true, dict["migrated"]);

        var files = Assert.IsType<object[]>(dict["files"]);
        Assert.Equal(new object[] { "PDFMathTranslate-Desktop.exe", @"엔진\설정.json" }, files);
    }

    [Fact]
    public void JsonCompat_RoundTripsComplexStateFile_OnDiskAcrossEncodings()
    {
        string tempFile = Path.Combine(Path.GetTempPath(), $"pmt-jsoncompat-{Guid.NewGuid():N}.json");
        try
        {
            var state = new Dictionary<string, object>
            {
                ["product"] = "PDFMathTranslate-Desktop",
                ["format"] = 3,
                ["koreanMessage"] = "업데이트 상태 검증 (한글/특수문자: <>&\"')",
                ["intValue"] = 123456,
                ["longValue"] = 3_000_000_000L,
                ["doubleValue"] = 99.5,
                ["boolValue"] = false,
                ["items"] = new object[] { "항목1", 2, true },
                ["nested"] = new Dictionary<string, object> { ["key"] = "값" }
            };

            string json = JsonCompat.Serialize(state);
            File.WriteAllText(tempFile, json, new UTF8Encoding(false));

            var loaded = JsonCompat.DeserializeDictionary(File.ReadAllText(tempFile, Encoding.UTF8));
            Assert.NotNull(loaded);
            Assert.Equal("PDFMathTranslate-Desktop", loaded!["product"]);
            Assert.Equal(3, Convert.ToInt32(loaded["format"]));
            Assert.Equal("업데이트 상태 검증 (한글/특수문자: <>&\"')", loaded["koreanMessage"]);
            Assert.Equal(123456, Convert.ToInt32(loaded["intValue"]));
            Assert.Equal(3_000_000_000L, Convert.ToInt64(loaded["longValue"]));
            Assert.Equal(99.5, Convert.ToDouble(loaded["doubleValue"]), precision: 6);
            Assert.Equal(false, loaded["boolValue"]);

            var items = Assert.IsType<object[]>(loaded["items"]);
            Assert.Equal(3, items.Length);
            Assert.Equal("항목1", items[0]);
            Assert.Equal(2, Convert.ToInt32(items[1]));
            Assert.Equal(true, items[2]);

            var nested = Assert.IsType<Dictionary<string, object>>(loaded["nested"]);
            Assert.Equal("값", nested["key"]);
        }
        finally
        {
            if (File.Exists(tempFile)) File.Delete(tempFile);
        }
    }

    [Fact]
    public void JsonCompat_SharedCrossTargetDirectory_WritesAndReadsOtherTargetOutput()
    {
        // When dotnet test runs both net48 and net10.0-windows in the same invocation,
        // each target writes its own state file into a shared temp folder and reads the other's if present.
        string sharedDir = Path.Combine(Path.GetTempPath(), "pmt-jsoncompat-cross-tfm");
        Directory.CreateDirectory(sharedDir);
#if NET
        string selfTag = "net10";
        string peerTag = "net48";
#else
        string selfTag = "net48";
        string peerTag = "net10";
#endif
        var payload = new Dictionary<string, object>
        {
            ["writer"] = selfTag,
            ["korean"] = "교차 타깃 한글 상태 파일",
            ["count"] = 42,
            ["bigNumber"] = 9_876_543_210L,
            ["fraction"] = 3.125,
            ["flag"] = true,
            ["list"] = new object[] { "가나다", 100 }
        };

        string selfPath = Path.Combine(sharedDir, $"state-{selfTag}.json");
        File.WriteAllText(selfPath, JsonCompat.Serialize(payload), new UTF8Encoding(false));

        string peerPath = Path.Combine(sharedDir, $"state-{peerTag}.json");
        if (File.Exists(peerPath))
        {
            var peer = JsonCompat.DeserializeDictionary(File.ReadAllText(peerPath, Encoding.UTF8));
            Assert.NotNull(peer);
            Assert.Equal(peerTag, peer!["writer"]);
            Assert.Equal("교차 타깃 한글 상태 파일", peer["korean"]);
            Assert.Equal(42, Convert.ToInt32(peer["count"]));
            Assert.Equal(9_876_543_210L, Convert.ToInt64(peer["bigNumber"]));
            Assert.Equal(3.125, Convert.ToDouble(peer["fraction"]), precision: 6);
            Assert.Equal(true, peer["flag"]);
            var list = Assert.IsType<object[]>(peer["list"]);
            Assert.Equal("가나다", list[0]);
            Assert.Equal(100, Convert.ToInt32(list[1]));
        }
    }
}
