using PrismForge.Core.Pipeline;
using Xunit;

namespace PrismForge.Core.Tests;

public sealed class PipelineMathTests
{
    [Theory]
    [InlineData(0, 0, 0)]
    [InlineData(255, 255, 255)]
    [InlineData(128, 64, 192)]
    [InlineData(210, 145, 110)]
    public void LabColorMath_RoundTripPreservesRgb(int r, int g, int b)
    {
        LabColorMath.RgbToLab(r, g, b, out float l, out float a, out float bb);
        LabColorMath.LabToRgb(l, a, bb, out int rr, out int gg, out int bbb);

        Assert.InRange(Math.Abs(r - rr), 0, 2);
        Assert.InRange(Math.Abs(g - gg), 0, 2);
        Assert.InRange(Math.Abs(b - bbb), 0, 2);
    }

    [Fact]
    public void SkinSafeVibrance_AttenuatesSkinHueRelativeToNeutral()
    {
        // Neutral/cool low-chroma blue vs skin hue ~45 deg
        float skinScale = LabColorMath.SkinSafeVibranceScale(aStar: 12f, bStar: 12f, vibranceAmount: 1f);
        float coolScale = LabColorMath.SkinSafeVibranceScale(aStar: -12f, bStar: -12f, vibranceAmount: 1f);
        Assert.True(skinScale < coolScale);
    }

    [Fact]
    public void ZeroDceCurve_IsMonotonicAndBounded()
    {
        float prev = 0f;
        for (int i = 0; i <= 10; i++)
        {
            float v = i / 10f;
            float outV = LowLightDenoiseStage.ZeroDceCurve(v, 0.5f, 4);
            Assert.InRange(outV, 0f, 1f);
            Assert.True(outV >= prev);
            prev = outV;
        }
        Assert.True(LowLightDenoiseStage.ZeroDceCurve(0.2f, 0.5f, 4) > 0.2f);
        Assert.Equal(0f, LowLightDenoiseStage.AutoZeroDceAlpha(65f));
    }

    [Fact]
    public void TileProcessor_CoversImageWithoutGaps()
    {
        var tiles = TileProcessor.ComputeTiles(1200, 900, tileSize: 512, overlap: 32);
        Assert.Equal(6, tiles.Count); // 3 cols x 2 rows
        Assert.Equal(1200, tiles.Max(t => t.Right));
        Assert.Equal(900, tiles.Max(t => t.Bottom));
        Assert.Equal(0, tiles.Min(t => t.Left));
        Assert.Equal(0, tiles.Min(t => t.Top));
    }

    [Fact]
    public void OnnxTensorMath_FloatAndHalfRoundTrip()
    {
        int[] pixels =
        [
            unchecked((int)0xFFFF0000),
            unchecked((int)0xFF00FF00),
            unchecked((int)0xFF0000FF),
            unchecked((int)0xFF808080)
        ];

        var floats = OnnxTensorMath.ArgbToNchwFloat(pixels, 2, 2);
        var backFloat = OnnxTensorMath.NchwFloatToArgb(floats, 2, 2);
        Assert.Equal(pixels, backFloat);

        var halfs = OnnxTensorMath.ArgbToNchwHalf(pixels, 2, 2);
        var backHalf = OnnxTensorMath.NchwHalfToArgb(halfs, 2, 2);
        Assert.Equal(pixels, backHalf);
    }

    [Fact]
    public void PadReplicateEdgePixels_ExpandsCorrectly()
    {
        int[] src = [1, 2, 3, 4];
        var padded = OnnxTensorMath.PadReplicateEdgePixels(src, 2, 2, 4, 3);
        Assert.Equal(12, padded.Length);
        Assert.Equal(2, padded[2]);
        Assert.Equal(2, padded[3]);
        Assert.Equal(4, padded[11]);
    }
}
