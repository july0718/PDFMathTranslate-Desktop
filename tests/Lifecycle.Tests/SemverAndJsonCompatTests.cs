using Xunit;

namespace PDFMathTranslate.Lifecycle.Tests;

public sealed class SemverAndJsonCompatTests
{
    // UT-VER-01: SemVer comparison parity with v1.3.0 UpdateCoordinator.CompareSemver
    [Theory]
    [InlineData("v2.0.0", "2.0.0.0", 0)]
    [InlineData("v2.0.0", "2.0.0", 0)]
    [InlineData("v1.2.0", "1.2.0", 0)]
    [InlineData("v2.0.0", "v1.10.0", 1)]
    [InlineData("v1.10.0", "v1.3.0", 1)]
    [InlineData("v1.2.1", "v1.2.0", 1)]
    [InlineData("v1.3.0", "v2.0.0", -1)]
    [InlineData("1.9.9", "2.0.0.0", -1)]
    public void UT_VER_01_CompareSemver_MatchesExpectedOrdering(string left, string right, int expectedSign)
    {
        int actual = Math.Sign(UpdateCoordinator.CompareSemver(left, right));
        Assert.Equal(expectedSign, actual);
    }

    [Fact]
    public void JsonCompat_RoundTripDictionaryAndArray_WorksOnNet10()
    {
        var payload = new Dictionary<string, object>
        {
            ["product"] = "PDFMathTranslate-Desktop",
            ["format"] = 2,
            ["ok"] = true,
            ["tags"] = new object[] { "v1.3.0", "v2.0.0" }
        };

        string json = JsonCompat.Serialize(payload);
        var parsed = JsonCompat.DeserializeDictionary(json);

        Assert.NotNull(parsed);
        Assert.Equal("PDFMathTranslate-Desktop", parsed!["product"]);
        Assert.Equal(2, Convert.ToInt32(parsed["format"]));
        Assert.Equal(true, parsed["ok"]);
        var tags = Assert.IsType<object[]>(parsed["tags"]);
        Assert.Equal(new object[] { "v1.3.0", "v2.0.0" }, tags);
    }

    [Fact]
    public void JsonCompat_InvalidJson_ThrowsArgumentException()
    {
        Assert.Throws<ArgumentException>(() => JsonCompat.DeserializeObject("{bad json"));
    }
}
