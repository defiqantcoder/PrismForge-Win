using PrismForge.Core.Models;
using Xunit;

namespace PrismForge.Core.Tests;

public sealed class EditParamsTests
{
    [Fact]
    public void Clamped_EnforcesParameterRanges()
    {
        var p = new EditParams
        {
            Exposure = 5.0f,
            Highlights = 250,
            Shadows = -250,
            Dehaze = -10,
            Denoise = 150,
            EnhancementStrength = 200,
            Vignette = -180,
            Grain = -5
        }.Clamped();

        Assert.Equal(2.0f, p.Exposure);
        Assert.Equal(100, p.Highlights);
        Assert.Equal(-100, p.Shadows);
        Assert.Equal(0, p.Dehaze);
        Assert.Equal(100, p.Denoise);
        Assert.Equal(100, p.EnhancementStrength);
        Assert.Equal(-100, p.Vignette);
        Assert.Equal(0, p.Grain);
    }

    [Fact]
    public void AutoEnhanceStrengthZero_ClearsAutoFields()
    {
        var p = EditParams.StartupAutoEnhance.ApplyAutoEnhanceStrength(0);
        Assert.Equal(0, p.EnhancementStrength);
        Assert.Equal(0f, p.Exposure);
        Assert.Equal(0, p.Shadows);
        Assert.Equal(0, p.Dehaze);
    }

    [Fact]
    public void FormatEv_IncludesSignAndTwoDecimals()
    {
        Assert.Equal("+0.35", EditParams.FormatEv(0.35f));
        Assert.Equal("-1.20", EditParams.FormatEv(-1.2f));
        Assert.Equal("0.00", EditParams.FormatEv(0f));
    }

    [Fact]
    public void SummaryLine_DefaultReturnsUnmodified()
    {
        Assert.Equal("unmodified source", EditParams.Default.SummaryLine());
        Assert.Contains("exposure +0.25", (EditParams.Default with { Exposure = 0.25f }).SummaryLine());
    }
}
