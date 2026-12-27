namespace PrismForge.Core.Pipeline;

/// <summary>
/// Pure .NET CIELAB color space math (sRGB &lt;-&gt; XYZ D65 &lt;-&gt; LAB) with CLAHE on L*
/// and skin-safe A/B vibrance grading. Ported directly from LabColorMath in PrismForge Android.
/// </summary>
public static class LabColorMath
{
    private const float Xn = 0.95047f;
    private const float Yn = 1.00000f;
    private const float Zn = 1.08883f;
    private const float Delta = 6f / 29f;
    private const float DeltaSq = Delta * Delta;
    private const float DeltaCu = DeltaSq * Delta;

    public static float SrgbToLinear(float c)
    {
        float v = Math.Clamp(c, 0f, 1f);
        return v <= 0.04045f ? v / 12.92f : MathF.Pow((v + 0.055f) / 1.055f, 2.4f);
    }

    public static float LinearToSrgb(float c)
    {
        float v = Math.Clamp(c, 0f, 1f);
        return v <= 0.0031308f ? v * 12.92f : 1.055f * MathF.Pow(v, 1f / 2.4f) - 0.055f;
    }

    private static float FLab(float t) =>
        t > DeltaCu ? MathF.Cbrt(t) : (t / (3f * DeltaSq)) + (4f / 29f);

    private static float FLabInv(float t) =>
        t > Delta ? t * t * t : 3f * DeltaSq * (t - 4f / 29f);

    public static void RgbToLab(int r, int g, int b, out float lStar, out float aStar, out float bStar)
    {
        float rl = SrgbToLinear(r / 255f);
        float gl = SrgbToLinear(g / 255f);
        float bl = SrgbToLinear(b / 255f);

        float x = (0.4124564f * rl + 0.3575761f * gl + 0.1804375f * bl) / Xn;
        float y = (0.2126729f * rl + 0.7151522f * gl + 0.0721750f * bl) / Yn;
        float z = (0.0193339f * rl + 0.1191920f * gl + 0.9503041f * bl) / Zn;

        float fx = FLab(x);
        float fy = FLab(y);
        float fz = FLab(z);

        lStar = Math.Clamp(116f * fy - 16f, 0f, 100f);
        aStar = 500f * (fx - fy);
        bStar = 200f * (fy - fz);
    }

    public static int LabToArgb(float lStar, float aStar, float bStar)
    {
        LabToRgb(lStar, aStar, bStar, out int r, out int g, out int b);
        return unchecked((int)0xFF000000) | (r << 16) | (g << 8) | b;
    }

    public static void LabToRgb(float lStar, float aStar, float bStar, out int r, out int g, out int b)
    {
        float fy = (lStar + 16f) / 116f;
        float fx = fy + aStar / 500f;
        float fz = fy - bStar / 200f;

        float x = Xn * FLabInv(fx);
        float y = Yn * FLabInv(fy);
        float z = Zn * FLabInv(fz);

        float rl = 3.2404542f * x - 1.5371385f * y - 0.4985314f * z;
        float gl = -0.9692660f * x + 1.8760108f * y + 0.0415560f * z;
        float bl = 0.0556434f * x - 0.2040259f * y + 1.0572252f * z;

        r = Math.Clamp((int)MathF.Round(LinearToSrgb(rl) * 255f), 0, 255);
        g = Math.Clamp((int)MathF.Round(LinearToSrgb(gl) * 255f), 0, 255);
        b = Math.Clamp((int)MathF.Round(LinearToSrgb(bl) * 255f), 0, 255);
    }

    public static float[] ApplyClaheLChannel(
        float[] lChannel,
        int width,
        int height,
        int tilesX = 8,
        int tilesY = 8,
        float clipLimitFactor = 2.0f)
    {
        if (width <= 0 || height <= 0 || lChannel.Length != width * height)
            return lChannel;

        const int bins = 256;
        int gx = Math.Clamp(tilesX, 1, width);
        int gy = Math.Clamp(tilesY, 1, height);
        float tileW = width / (float)gx;
        float tileH = height / (float)gy;

        var cdfs = new float[gy, gx][];

        for (int ty = 0; ty < gy; ty++)
        {
            int y0 = Math.Clamp((int)(ty * tileH), 0, height - 1);
            int y1 = Math.Clamp((int)((ty + 1) * tileH), y0 + 1, height);
            for (int tx = 0; tx < gx; tx++)
            {
                int x0 = Math.Clamp((int)(tx * tileW), 0, width - 1);
                int x1 = Math.Clamp((int)((tx + 1) * tileW), x0 + 1, width);

                var hist = new int[bins];
                int count = 0;
                for (int y = y0; y < y1; y++)
                {
                    int rowOff = y * width;
                    for (int x = x0; x < x1; x++)
                    {
                        int bin = Math.Clamp((int)MathF.Round((lChannel[rowOff + x] / 100f) * 255f), 0, 255);
                        hist[bin]++;
                        count++;
                    }
                }

                int clipLimit = Math.Max(1, (int)MathF.Round(clipLimitFactor * (count / (float)bins)));
                int excess = 0;
                for (int i = 0; i < bins; i++)
                {
                    if (hist[i] > clipLimit)
                    {
                        excess += hist[i] - clipLimit;
                        hist[i] = clipLimit;
                    }
                }

                int redist = excess / bins;
                int rem = excess % bins;
                for (int i = 0; i < bins; i++)
                    hist[i] += redist + (i < rem ? 1 : 0);

                float cumulative = 0f;
                float denom = Math.Max(1, count);
                var cdf = new float[bins];
                for (int i = 0; i < bins; i++)
                {
                    cumulative += hist[i];
                    cdf[i] = (cumulative / denom) * 100f;
                }
                cdfs[ty, tx] = cdf;
            }
        }

        var output = new float[lChannel.Length];
        Parallel.For(0, height, y =>
        {
            float fy = ((y + 0.5f) / tileH) - 0.5f;
            int ty0 = Math.Clamp((int)MathF.Floor(fy), 0, gy - 1);
            int ty1 = Math.Clamp(ty0 + 1, 0, gy - 1);
            float wy = Math.Clamp(fy - ty0, 0f, 1f);
            int rowOff = y * width;

            for (int x = 0; x < width; x++)
            {
                float fx = ((x + 0.5f) / tileW) - 0.5f;
                int tx0 = Math.Clamp((int)MathF.Floor(fx), 0, gx - 1);
                int tx1 = Math.Clamp(tx0 + 1, 0, gx - 1);
                float wx = Math.Clamp(fx - tx0, 0f, 1f);

                int bin = Math.Clamp((int)MathF.Round((lChannel[rowOff + x] / 100f) * 255f), 0, 255);
                float v00 = cdfs[ty0, tx0][bin];
                float v10 = cdfs[ty0, tx1][bin];
                float v01 = cdfs[ty1, tx0][bin];
                float v11 = cdfs[ty1, tx1][bin];

                float top = v00 + (v10 - v00) * wx;
                float bot = v01 + (v11 - v01) * wx;
                output[rowOff + x] = Math.Clamp(top + (bot - top) * wy, 0f, 100f);
            }
        });

        return output;
    }

    public static float SkinSafeVibranceScale(float aStar, float bStar, float vibranceAmount)
    {
        if (Math.Abs(vibranceAmount) < 1e-5f) return 1f;
        float chroma = MathF.Sqrt(aStar * aStar + bStar * bStar);
        float normSat = Math.Clamp(chroma / 80f, 0f, 1f);
        float weight = 1f - normSat * 0.72f;

        if (aStar > 2f && bStar > 4f && vibranceAmount > 0f)
        {
            float hueDeg = MathF.Atan2(bStar, aStar) * (180f / MathF.PI);
            if (hueDeg is >= 18f and <= 72f)
            {
                float distFromCenter = Math.Abs(hueDeg - 45f) / 27f;
                weight *= 0.35f + 0.65f * Math.Clamp(distFromCenter, 0f, 1f);
            }
        }

        return Math.Clamp(1f + vibranceAmount * 0.48f * weight, 0.2f, 1.85f);
    }
}
