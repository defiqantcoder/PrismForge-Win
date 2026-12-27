using PrismForge.Core.Models;

namespace PrismForge.Core.Pipeline;

/// <summary>
/// Fast raw-slider preview pipeline (ColorMatrix equivalent + vignette + RGB/luma histogram).
/// Used when Stage Isolation bypasses CIELAB/Zero-DCE/NAFNet or for instant drag previews.
/// </summary>
public sealed class ColorMatrixEnhancer : IColorEnhancer
{
    public const int MaxPreviewEdgePx = 1280;

    public string Id => "colormatrix-preview";

    public PixelBuffer Enhance(PixelBuffer source, EditParams parameters) =>
        ApplyParams(source, parameters);

    public static PixelBuffer ApplyParams(PixelBuffer source, EditParams parameters)
    {
        if (parameters.IsDefault) return source.Clone();

        float evGain = Math.Clamp(MathF.Pow(2f, parameters.Exposure * 0.72f), 0.35f, 2.8f);
        float contrastFactor = Math.Clamp(
            1f + (parameters.Contrast / 100f) * 0.45f
               + (parameters.Clarity / 100f) * 0.14f
               + (parameters.Dehaze / 100f) * 0.22f,
            0.45f, 1.85f);

        float scale = evGain * contrastFactor;
        float contrastOffset = (-0.5f * contrastFactor + 0.5f) * 255f;
        float shadowLift = (parameters.Shadows / 100f) * 26f;
        float highlightShift = (parameters.Highlights / 100f) * 18f;
        float dehazeBlackPoint = -(parameters.Dehaze / 100f) * 12f;
        float lumaOffset = contrastOffset + shadowLift + highlightShift + dehazeBlackPoint;

        float warmthNorm = parameters.Warmth / 100f;
        float tintNorm = parameters.Tint / 100f;
        float rScale = scale * Math.Clamp(1f + warmthNorm * 0.14f, 0.75f, 1.3f);
        float gScale = scale * Math.Clamp(1f - tintNorm * 0.10f + warmthNorm * 0.02f, 0.8f, 1.25f);
        float bScale = scale * Math.Clamp(1f - warmthNorm * 0.16f, 0.72f, 1.3f);
        float rOff = lumaOffset + warmthNorm * 8f;
        float gOff = lumaOffset;
        float bOff = lumaOffset - warmthNorm * 8f;

        float sat = Math.Clamp(
            1f + (parameters.Saturation / 100f) * 0.7f
               + (parameters.Vibrance / 100f) * 0.35f
               + (parameters.Dehaze / 100f) * 0.12f,
            0f, 2.2f);

        var src = source.Pixels;
        var dst = new int[src.Length];
        int w = source.Width;
        int h = source.Height;

        Parallel.For(0, h, y =>
        {
            int rowOff = y * w;
            for (int x = 0; x < w; x++)
            {
                int p = src[rowOff + x];
                float r = ((p >> 16) & 0xFF) * rScale + rOff;
                float g = ((p >> 8) & 0xFF) * gScale + gOff;
                float b = (p & 0xFF) * bScale + bOff;

                float lum = 0.2126f * r + 0.7152f * g + 0.0722f * b;
                r = lum + (r - lum) * sat;
                g = lum + (g - lum) * sat;
                b = lum + (b - lum) * sat;

                int ir = Math.Clamp((int)MathF.Round(r), 0, 255);
                int ig = Math.Clamp((int)MathF.Round(g), 0, 255);
                int ib = Math.Clamp((int)MathF.Round(b), 0, 255);
                dst[rowOff + x] = unchecked((int)0xFF000000) | (ir << 16) | (ig << 8) | ib;
            }
        });

        var result = new PixelBuffer(w, h, dst);
        if (parameters.Vignette != 0)
            ApplyVignetteInPlace(result, parameters.Vignette);
        return result;
    }

    public static void ApplyVignetteInPlace(PixelBuffer buffer, int vignette)
    {
        if (vignette == 0) return;
        float strength = Math.Clamp((Math.Abs(vignette) / 100f) * 0.55f, 0f, 0.63f);
        float targetVal = vignette < 0 ? 0f : 255f;
        float cx = buffer.Width / 2f;
        float cy = buffer.Height / 2f;
        float radius = Math.Max(buffer.Width, buffer.Height) * 0.65f;
        float invRadius = 1f / Math.Max(radius, 1f);
        int w = buffer.Width;
        int h = buffer.Height;
        var px = buffer.Pixels;

        Parallel.For(0, h, y =>
        {
            float dy = y - cy;
            int rowOff = y * w;
            for (int x = 0; x < w; x++)
            {
                float dx = x - cx;
                float dist = MathF.Sqrt(dx * dx + dy * dy) * invRadius;
                if (dist <= 0.48f) continue;

                float t = Math.Clamp((dist - 0.48f) / 0.52f, 0f, 1f);
                float alpha = t * strength;
                float inv = 1f - alpha;

                int c = px[rowOff + x];
                int r = Math.Clamp((int)MathF.Round(((c >> 16) & 0xFF) * inv + targetVal * alpha), 0, 255);
                int g = Math.Clamp((int)MathF.Round(((c >> 8) & 0xFF) * inv + targetVal * alpha), 0, 255);
                int b = Math.Clamp((int)MathF.Round((c & 0xFF) * inv + targetVal * alpha), 0, 255);
                px[rowOff + x] = unchecked((int)0xFF000000) | (r << 16) | (g << 8) | b;
            }
        });
    }

    public static HistogramData ComputeHistogram(PixelBuffer bitmap)
    {
        const int bins = 32;
        var red = new float[bins];
        var green = new float[bins];
        var blue = new float[bins];
        var luma = new float[bins];

        int stepX = Math.Max(1, bitmap.Width / 96);
        int stepY = Math.Max(1, bitmap.Height / 96);
        var px = bitmap.Pixels;

        for (int y = 0; y < bitmap.Height; y += stepY)
        {
            int rowOff = y * bitmap.Width;
            for (int x = 0; x < bitmap.Width; x += stepX)
            {
                int c = px[rowOff + x];
                int r = (c >> 16) & 0xFF;
                int g = (c >> 8) & 0xFF;
                int b = c & 0xFF;
                int l = Math.Clamp((int)(0.299f * r + 0.587f * g + 0.114f * b), 0, 255);
                red[(r * bins) / 256] += 1f;
                green[(g * bins) / 256] += 1f;
                blue[(b * bins) / 256] += 1f;
                luma[(l * bins) / 256] += 1f;
            }
        }

        float maxCount = 1f;
        for (int i = 0; i < bins; i++)
        {
            maxCount = Math.Max(maxCount, red[i]);
            maxCount = Math.Max(maxCount, green[i]);
            maxCount = Math.Max(maxCount, blue[i]);
            maxCount = Math.Max(maxCount, luma[i]);
        }

        for (int i = 0; i < bins; i++)
        {
            red[i] /= maxCount;
            green[i] /= maxCount;
            blue[i] /= maxCount;
            luma[i] /= maxCount;
        }

        return new HistogramData(red, green, blue, luma);
    }
}
