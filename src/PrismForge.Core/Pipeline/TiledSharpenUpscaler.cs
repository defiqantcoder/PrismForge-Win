using PrismForge.Core.Models;

namespace PrismForge.Core.Pipeline;

/// <summary>
/// Pure .NET tiled upscaler &amp; edge-aware unsharp-mask sharpener implementing ITiledUpscaler.
/// Used for Fast Sharpen (1x) and as the automatic offline fallback when ONNX weights are not installed.
/// </summary>
public sealed class TiledSharpenUpscaler : ITiledUpscaler
{
    private readonly float _sharpenAmount;

    public UpscaleEngine Engine { get; }

    public TiledSharpenUpscaler(UpscaleEngine engine)
    {
        Engine = engine;
        _sharpenAmount = engine switch
        {
            UpscaleEngine.FastSharpen => 0.55f,
            UpscaleEngine.RealEsrgan2x => 0.45f,
            UpscaleEngine.RealEsrgan4x => 0.60f,
            _ => 0.45f
        };
    }

    public Task<PixelBuffer> UpscaleTileAsync(PixelBuffer tile, CancellationToken cancellationToken = default)
    {
        return Task.Run(() =>
        {
            cancellationToken.ThrowIfCancellationRequested();
            int scale = Engine.ScaleFactor();
            var scaled = scale > 1
                ? tile.ResizeBilinear(tile.Width * scale, tile.Height * scale)
                : tile.Clone();
            return ApplyUnsharpMask(scaled, _sharpenAmount);
        }, cancellationToken);
    }

    public static PixelBuffer ApplyUnsharpMask(PixelBuffer source, float amount)
    {
        int w = source.Width;
        int h = source.Height;
        if (w < 3 || h < 3 || amount <= 0f)
            return source.Clone();

        var src = source.Pixels;
        var dst = new int[src.Length];

        Parallel.For(0, h, y =>
        {
            int yPrev = Math.Max(0, y - 1);
            int yNext = Math.Min(h - 1, y + 1);
            int rowOff = y * w;

            for (int x = 0; x < w; x++)
            {
                int xPrev = Math.Max(0, x - 1);
                int xNext = Math.Min(w - 1, x + 1);

                int sumR = 0, sumG = 0, sumB = 0;
                for (int ky = 0; ky < 3; ky++)
                {
                    int yy = ky == 0 ? yPrev : ky == 1 ? y : yNext;
                    int kRow = yy * w;
                    int p0 = src[kRow + xPrev];
                    int p1 = src[kRow + x];
                    int p2 = src[kRow + xNext];
                    sumR += ((p0 >> 16) & 0xFF) + ((p1 >> 16) & 0xFF) + ((p2 >> 16) & 0xFF);
                    sumG += ((p0 >> 8) & 0xFF) + ((p1 >> 8) & 0xFF) + ((p2 >> 8) & 0xFF);
                    sumB += (p0 & 0xFF) + (p1 & 0xFF) + (p2 & 0xFF);
                }

                int center = src[rowOff + x];
                int a = (center >> 24) & 0xFF;
                int r = (center >> 16) & 0xFF;
                int g = (center >> 8) & 0xFF;
                int b = center & 0xFF;

                float blurR = sumR / 9f;
                float blurG = sumG / 9f;
                float blurB = sumB / 9f;

                int outR = Math.Clamp((int)MathF.Round(r + (r - blurR) * amount), 0, 255);
                int outG = Math.Clamp((int)MathF.Round(g + (g - blurG) * amount), 0, 255);
                int outB = Math.Clamp((int)MathF.Round(b + (b - blurB) * amount), 0, 255);

                dst[rowOff + x] = (a << 24) | (outR << 16) | (outG << 8) | outB;
            }
        });

        return new PixelBuffer(w, h, dst);
    }
}
