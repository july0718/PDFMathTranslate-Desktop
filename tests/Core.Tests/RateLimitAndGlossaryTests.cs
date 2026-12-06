using PDFMathTranslate.Core.Services;
using Xunit;

namespace PDFMathTranslate.Core.Tests;

/// <summary>
/// UT-OPT-03 (RateLimitCalculator matching upstream pdf2zh_next/gui.py formulas)
/// and UT-GL-01 (GlossaryCsvValidator: BOM, missing header, delimiter error, duplicates, round-trip).
/// </summary>
public sealed class RateLimitAndGlossaryTests
{
    [Theory]
    [InlineData(RateLimitMode.Rpm, 240, 4, 4, 40, 4, 40)]
    [InlineData(RateLimitMode.Rpm, 30, 4, 4, 40, 1, 10)]       // max(1, 30//60) = 1, min(1000, 10) = 10
    [InlineData(RateLimitMode.Rpm, 60000, 4, 4, 40, 1000, 1000)] // capped at pool 1000
    [InlineData(RateLimitMode.ConcurrentThreads, 240, 8, 4, 40, 8, 8)]
    [InlineData(RateLimitMode.ConcurrentThreads, 240, 0, 4, 40, 1, 1)]
    [InlineData(RateLimitMode.Custom, 240, 4, 6, 75, 6, 75)]
    [InlineData(RateLimitMode.Custom, 240, 4, 0, 2000, 1, 1000)]
    public void UT_OPT_03_RateLimitCalculator_MatchesUpstreamFormulas(
        RateLimitMode mode,
        int rpm,
        int threads,
        int customQps,
        int customPool,
        int expectedQps,
        int expectedPool)
    {
        RateLimitCalculation calc = RateLimitCalculator.Calculate(mode, rpm, threads, customQps, customPool);
        Assert.Equal(expectedQps, calc.Qps);
        Assert.Equal(expectedPool, calc.PoolMaxWorkers);
    }

    [Fact]
    public void UT_GL_01_GlossaryCsvValidator_HandlesBom_ValidatesHeadersDelimitersDuplicates_AndRoundTrips()
    {
        // 1. Valid CSV with UTF-8 BOM + quoted comma + duplicate warning
        string csvWithBom = "\uFEFFsource,target,tgt_lng\r\nTransformer,트랜스포머,ko\r\n\"Attention, Self\",셀프 어텐션,ko\r\nTransformer,변환기,ko\r\n";
        GlossaryValidationResult ok = GlossaryCsvValidator.ValidateContent(csvWithBom);
        Assert.True(ok.IsValid);
        Assert.Equal(3, ok.Entries.Count);
        Assert.Equal("Attention, Self", ok.Entries[1].Source);
        Assert.Contains(ok.Issues, i => !i.IsError && i.Code == "DUPLICATE_ENTRY" && i.LineNumber == 4);

        // 2. Missing header -> invalid
        GlossaryValidationResult noHeader = GlossaryCsvValidator.ValidateContent("foo,bar\nhello,world\n");
        Assert.False(noHeader.IsValid);
        Assert.Contains(noHeader.Issues, i => i.IsError && i.Code == "MISSING_HEADER");

        // 3. Wrong delimiter (semicolon / tab) -> invalid
        GlossaryValidationResult semi = GlossaryCsvValidator.ValidateContent("source;target;tgt_lng\nAI;인공지능;ko\n");
        Assert.False(semi.IsValid);
        Assert.Contains(semi.Issues, i => i.IsError && i.Code == "INVALID_DELIMITER");

        GlossaryValidationResult tab = GlossaryCsvValidator.ValidateContent("source\ttarget\nAI\t인공지능\n");
        Assert.False(tab.IsValid);
        Assert.Contains(tab.Issues, i => i.IsError && i.Code == "INVALID_DELIMITER");

        // 4. Round-trip serialize -> validate
        string serialized = GlossaryCsvValidator.SerializeToCsv(ok.Entries.Take(2));
        GlossaryValidationResult roundTripped = GlossaryCsvValidator.ValidateContent(serialized);
        Assert.True(roundTripped.IsValid);
        Assert.Equal(2, roundTripped.Entries.Count);
        Assert.Equal("Attention, Self", roundTripped.Entries[1].Source);
    }
}
