using PDFMathTranslate.Core.Domain;
using PDFMathTranslate.Core.Validation;
using Xunit;

namespace PDFMathTranslate.Core.Tests;

public sealed class PageRangeAndOptionsValidatorTests
{
    // UT-OPT-01: Page range parser valid/invalid & normalization
    [Theory]
    [InlineData(null, null, true, null)]
    [InlineData("", null, true, null)]
    [InlineData("   ", null, true, null)]
    [InlineData("1-3, 5", 10, true, "1-3,5")]
    [InlineData(" 7- ", 20, true, "7-")]
    [InlineData("4-4, 2", 10, true, "4,2")]
    [InlineData("0", 10, false, null)]
    [InlineData("3-1", 10, false, null)]
    [InlineData("a", 10, false, null)]
    [InlineData("1-15", 10, false, null)]
    [InlineData("11-", 10, false, null)]
    [InlineData("1--3", 10, false, null)]
    public void UT_OPT_01_PageRangeParser_ValidatesAndNormalizes(
        string? input,
        int? docPages,
        bool expectedValid,
        string? expectedNormalized)
    {
        PageRangeParseResult res = PageRangeParser.Parse(input, docPages);
        Assert.Equal(expectedValid, res.IsValid);
        Assert.Equal(expectedNormalized, res.Normalized);
        if (!expectedValid)
        {
            Assert.False(string.IsNullOrWhiteSpace(res.ErrorMessageKey));
        }
    }

    // UT-OPT-02: TranslationOptionsValidator checks mono/dual, qps, regex, pages
    [Fact]
    public void UT_OPT_02_Validator_DetectsInvalidFields()
    {
        var bad = new TranslationOptions
        {
            LangIn = "en",
            LangOut = "ko",
            OutputMono = false,
            OutputDual = false,
            Qps = 0,
            Pages = "5-2",
            FormularFontPattern = "[unclosed-regex",
            RpcDoclayout = "ftp://not-http"
        };

        IReadOnlyList<ValidationIssue> issues = TranslationOptionsValidator.Validate(bad, documentPageCount: 10);
        Assert.Contains(issues, i => i.Field == nameof(TranslationOptions.OutputMono) && !i.IsWarning);
        Assert.Contains(issues, i => i.Field == nameof(TranslationOptions.Qps) && !i.IsWarning);
        Assert.Contains(issues, i => i.Field == nameof(TranslationOptions.Pages) && !i.IsWarning);
        Assert.Contains(issues, i => i.Field == nameof(TranslationOptions.FormularFontPattern) && !i.IsWarning);
        Assert.Contains(issues, i => i.Field == nameof(TranslationOptions.RpcDoclayout) && !i.IsWarning);
    }

    [Fact]
    public void UT_OPT_02_Validator_SameLanguageIsWarningOnly()
    {
        var opts = new TranslationOptions { LangIn = "en", LangOut = "en", OutputMono = true, OutputDual = false, Qps = 4 };
        IReadOnlyList<ValidationIssue> issues = TranslationOptionsValidator.Validate(opts);
        ValidationIssue issue = Assert.Single(issues);
        Assert.True(issue.IsWarning);
        Assert.Equal(nameof(TranslationOptions.LangOut), issue.Field);
    }
}
