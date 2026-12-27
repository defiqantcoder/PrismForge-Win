namespace PrismForge.Core.Pipeline;

/// <summary>
/// Pure .NET Zero-DCE quadratic low-light curve and edge-preserving 3×3 bilateral denoiser fallback.
/// </summary>
public static class LowLightDenoiseStage
{
    private static readonly float[] SpatialWeights =
    [
        0.6f, 0.85f, 0.6f,
        0.85f, 1.0f, 0.85f,
        0.6f, 0.85f, 0.6f
    ];

    public static float ZeroDceCurve(float value, float alpha, int iterations = 4)
    {
        float x = Math.Clamp(value, 0f, 1f);
        float a = Math.Clamp(alpha, -1f, 1f);
        int steps = Math.Clamp(iterations, 1, 8);
        for (int i = 0; i < steps; i++)
            x = Math.Clamp(x + a * x * (1f - x), 0f, 1f);
        return x;
    }

    public static float AutoZeroDceAlpha(float meanLuminance)
    {
        const float target = 50f;
        if (meanLuminance >= target) return 0f;
        float deficit = Math.Clamp((target - meanLuminance) / target, 0f, 1f);
        return Math.Clamp(deficit * 0.65f, 0f, 0.55f);
    }

    public static int[] BilateralDenoisePixels(int[] src, int width, int height, float strength)
    {
        float clamped = Math.Clamp(strength, 0f, 1f);
        if (clamped <= 0.01f || width < 3 || height < 3)
            return (int[])src.Clone();

        var dst = new int[src.Length];
        float rangeSigma = 14f + clamped * 38f;
        float invTwoSigmaSq = 1f / (2f * rangeSigma * rangeSigma);

        Parallel.For(0, height, y =>
        {
            for (int x = 0; x < width; x++)
            {
                int center = src[y * width + x];
                int a = (center >> 24) & 0xFF;
                int cR = (center >> 16) & 0xFF;
                int cG = (center >> 8) & 0xFF;
                int cB = center & 0xFF;

                float sumW = 0f, accR = 0f, accG = 0f, accB = 0f;
                int kIdx = 0;

                for (int dy = -1; dy <= 1; dy++)
                {
                    int ny = Math.Clamp(y + dy, 0, height - 1);
                    int rowOff = ny * width;
                    for (int dx = -1; dx <= 1; dx++)
                    {
                        int nx = Math.Clamp(x + dx, 0, width - 1);
                        int px = src[rowOff + nx];
                        int r = (px >> 16) & 0xFF;
                        int g = (px >> 8) & 0xFF;
                        int b = px & 0xFF;

                        float dr = r - cR;
                        float dg = g - cG;
                        float db = b - cB;
                        float distSq = dr * dr + dg * dg + db * db;

                        float w = SpatialWeights[kIdx++] * MathF.Exp(-distSq * invTwoSigmaSq);
                        accR += r * w;
                        accG += g * w;
                        accB += b * w;
                        sumW += w;
                    }
                }

                float invSum = 1f / Math.Max(sumW, 1e-4f);
                int outR = Math.Clamp((int)MathF.Round(cR + (accR * invSum - cR) * clamped), 0, 255);
                int outG = Math.Clamp((int)MathF.Round(cG + (accG * invSum - cG) * clamped), 0, 255);
                int outB = Math.Clamp((int)MathF.Round(cB + (accB * invSum - cB) * clamped), 0, 255);
                dst[y * width + x] = (a << 24) | (outR << 16) | (outG << 8) | outB;
            }
        });

        return dst;
    }

    public static PixelBuffer ApplyDenoise(PixelBuffer source, int denoisePercent)
    {
        float strength = Math.Clamp(denoisePercent / 100f, 0f, 1f);
        if (strength <= 0.01f) return source.Clone();
        return new PixelBuffer(source.Width, source.Height, BilateralDenoisePixels(source.Pixels, source.Width, source.Height, strength));
    }
}
