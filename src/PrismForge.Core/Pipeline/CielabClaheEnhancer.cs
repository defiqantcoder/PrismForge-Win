using PrismForge.Core.Models;

namespace PrismForge.Core.Pipeline;

public sealed record EnhanceTelemetry(
    string ColorEngineLabel,
    string DenoiseEngineLabel,
    string? FallbackError = null);

/// <summary>
/// Full PrismForge CIELAB CLAHE Auto-Enhance engine with black-point anchor, Zero-DCE curve,
/// S-curve, skin-safe A/B vibrance grading, optional NAFNet ONNX denoise, vignette,
/// unsharp mask sharpen, and deterministic luminance film grain.
/// </summary>
public sealed class CielabClaheEnhancer : IColorEnhancer
{
    public const int LargeImageThresholdPx = 1_500_000;

    private readonly OnnxNafnetDenoiser? _nafnetDenoiser;
    private readonly OnnxZeroDceStage? _zeroDceStage;
    private readonly Action<EnhanceTelemetry>? _onTelemetry;

    public string Id => "cielab-clahe-v1";

    public CielabClaheEnhancer(
        OnnxNafnetDenoiser? nafnetDenoiser = null,
        Action<EnhanceTelemetry>? onTelemetry = null,
        OnnxZeroDceStage? zeroDceStage = null)
    {
        _nafnetDenoiser = nafnetDenoiser;
        _onTelemetry = onTelemetry;
        _zeroDceStage = zeroDceStage;
    }

    public PixelBuffer Enhance(PixelBuffer source, EditParams parameters)
    {
        bool hasNafnet = _nafnetDenoiser?.HasInstalledWeights() == true;
        if (parameters.IsDefault)
        {
            _onTelemetry?.Invoke(new EnhanceTelemetry(
                "CIELAB CLAHE",
                hasNafnet ? "NAFNet ONNX" : "Bilateral Fallback"));
            return source.Clone();
        }

        int width = source.Width;
        int height = source.Height;
        int count = width * height;
        var pixels = (int[])source.Pixels.Clone();

        float evDeltaL = parameters.Exposure * 14f;
        float shadowLift = (parameters.Shadows / 100f) * 20f;
        float highlightRecover = (parameters.Highlights / 100f) * 16f;
        float contrastFactor = 1f + (parameters.Contrast / 100f) * 0.38f + (parameters.Clarity / 100f) * 0.12f;
        float dehazeDeepen = (parameters.Dehaze / 100f) * 8f;
        float warmthShift = (parameters.Warmth / 100f) * 14f;
        float tintShift = (parameters.Tint / 100f) * 12f;
        float vibranceAmt = parameters.Vibrance / 100f;
        float satScale = Math.Clamp(1f + (parameters.Saturation / 100f) * 0.65f, 0f, 2f);

        string usedColorLabel = "CIELAB CLAHE";
        string usedDenoiseLabel = "Bilateral Fallback";
        string? fallbackErr = null;

        bool useClahePass = parameters.EnhancementStrength > 0 || parameters.Dehaze > 0;

        if (!useClahePass)
        {
            Parallel.For(0, height, y =>
            {
                int rowOff = y * width;
                for (int x = 0; x < width; x++)
                {
                    int idx = rowOff + x;
                    int p = pixels[idx];
                    LabColorMath.RgbToLab((p >> 16) & 0xFF, (p >> 8) & 0xFF, p & 0xFF, out float l, out float a, out float bb);

                    l += evDeltaL;
                    float shadowMask = Math.Clamp((55f - l) / 55f, 0f, 1f);
                    float highlightMask = Math.Clamp((l - 45f) / 55f, 0f, 1f);
                    l += shadowLift * shadowMask * shadowMask;
                    l += highlightRecover * highlightMask * highlightMask;
                    l = Math.Clamp(50f + (l - 50f) * contrastFactor, 0f, 100f);

                    a += tintShift + warmthShift * 0.18f;
                    bb += warmthShift;
                    float vibScale = LabColorMath.SkinSafeVibranceScale(a, bb, vibranceAmt);
                    a *= vibScale * satScale;
                    bb *= vibScale * satScale;

                    pixels[idx] = LabColorMath.LabToArgb(l, a, bb);
                }
            });
        }
        else
        {
            bool useDownsampledGrid = count > LargeImageThresholdPx;
            int gridScale = useDownsampledGrid
                ? Math.Max(2, (int)Math.Sqrt(count / 400_000.0))
                : 1;
            int gridW = Math.Max(1, (width + gridScale - 1) / gridScale);
            int gridH = Math.Max(1, (height + gridScale - 1) / gridScale);
            var lGrid = new float[gridW * gridH];

            double sumA = 0, sumB = 0, sumL = 0;
            int neutralCount = 0;

            for (int gy = 0; gy < gridH; gy++)
            {
                int srcY = Math.Min(height - 1, gy * gridScale);
                int srcRow = srcY * width;
                int dstRow = gy * gridW;
                for (int gx = 0; gx < gridW; gx++)
                {
                    int srcX = Math.Min(width - 1, gx * gridScale);
                    int p = pixels[srcRow + srcX];
                    LabColorMath.RgbToLab((p >> 16) & 0xFF, (p >> 8) & 0xFF, p & 0xFF, out float l, out float a, out float bb);
                    lGrid[dstRow + gx] = l;
                    sumL += l;
                    if (l is >= 20f and <= 85f && Math.Abs(a) < 18f && Math.Abs(bb) < 18f)
                    {
                        sumA += a;
                        sumB += bb;
                        neutralCount++;
                    }
                }
            }

            float claheBlend = Math.Clamp((parameters.EnhancementStrength / 100f) * 0.22f + (parameters.Dehaze / 100f) * 0.12f, 0f, 0.28f);
            float[] lClaheGrid = claheBlend > 0.01f
                ? LabColorMath.ApplyClaheLChannel(
                    lGrid, gridW, gridH,
                    tilesX: 6, tilesY: 6,
                    clipLimitFactor: Math.Clamp(1.25f + (parameters.Dehaze / 100f) * 0.55f, 1.25f, 1.8f))
                : lGrid;

            int gridCount = lGrid.Length;
            float wbStrength = (parameters.EnhancementStrength / 100f) * 0.35f;
            float shiftA = neutralCount > gridCount / 20
                ? Math.Clamp(-(float)(sumA / neutralCount) * wbStrength, -6f, 6f)
                : 0f;
            float shiftB = neutralCount > gridCount / 20
                ? Math.Clamp(-(float)(sumB / neutralCount) * wbStrength, -6f, 6f)
                : 0f;

            float meanL = gridCount > 0 ? (float)(sumL / gridCount) : 50f;
            bool usedOnnxZeroDce = false;
            float zeroDceAlpha = 0f;

            if (parameters.EnhancementStrength > 0 && meanL < 50f)
            {
                float strengthScale = parameters.EnhancementStrength / 100f;
                if (_zeroDceStage?.HasInstalledWeights() == true)
                {
                    try
                    {
                        var dceEnhanced = _zeroDceStage.EnhanceBlockingOrNull(source, strengthScale);
                        if (dceEnhanced is not null)
                        {
                            Array.Copy(dceEnhanced.Pixels, pixels, pixels.Length);
                            usedColorLabel = "Zero-DCE ONNX";
                            usedOnnxZeroDce = true;
                        }
                        else if (_zeroDceStage.LastError is not null)
                        {
                            fallbackErr = _zeroDceStage.LastError;
                        }
                    }
                    catch (Exception ex)
                    {
                        fallbackErr = $"Zero-DCE ONNX fallback: {ex.GetType().Name}: {ex.Message}";
                    }
                }

                if (!usedOnnxZeroDce)
                    zeroDceAlpha = LowLightDenoiseStage.AutoZeroDceAlpha(meanL) * strengthScale;
            }

            float sCurveStrength = Math.Clamp((parameters.EnhancementStrength / 100f) * 0.14f + (parameters.Dehaze / 100f) * 0.08f, 0f, 0.20f);

            Parallel.For(0, height, y =>
            {
                int gy = Math.Min(gridH - 1, y / gridScale);
                int gridRow = gy * gridW;
                int rowOff = y * width;

                for (int x = 0; x < width; x++)
                {
                    int idx = rowOff + x;
                    int p = pixels[idx];
                    LabColorMath.RgbToLab((p >> 16) & 0xFF, (p >> 8) & 0xFF, p & 0xFF, out float l0, out float a0, out float b0);

                    int gIdx = gridRow + Math.Min(gridW - 1, x / gridScale);
                    float blackAnchor = Math.Clamp((l0 - 4f) / 22f, 0f, 1f);
                    float claheDelta = (lClaheGrid[gIdx] - lGrid[gIdx]) * claheBlend * blackAnchor;
                    float l = Math.Clamp(l0 + claheDelta, 0f, 100f);

                    if (zeroDceAlpha > 0.01f)
                    {
                        float dceL = LowLightDenoiseStage.ZeroDceCurve(l / 100f, zeroDceAlpha, iterations: 3) * 100f;
                        l += (dceL - l) * blackAnchor;
                    }

                    l += evDeltaL;
                    float shadowMask = Math.Clamp((52f - l) / 52f, 0f, 1f) * blackAnchor;
                    float highlightMask = Math.Clamp((l - 48f) / 52f, 0f, 1f);
                    l += shadowLift * shadowMask * shadowMask;
                    l += highlightRecover * highlightMask * highlightMask;
                    l -= dehazeDeepen * Math.Clamp((60f - l) / 60f, 0f, 1f);

                    float normL = Math.Clamp(l / 100f, 0f, 1f);
                    float sCurveDelta = (normL * normL * (3f - 2f * normL) - normL) * 100f * sCurveStrength;
                    l = Math.Clamp(l + sCurveDelta, 0f, 100f);
                    l = Math.Clamp(50f + (l - 50f) * contrastFactor, 0f, 100f);

                    float a = a0 + shiftA + tintShift + warmthShift * 0.18f;
                    float bb = b0 + shiftB + warmthShift;
                    float vibScale = LabColorMath.SkinSafeVibranceScale(a, bb, vibranceAmt);
                    a *= vibScale * satScale;
                    bb *= vibScale * satScale;

                    pixels[idx] = LabColorMath.LabToArgb(l, a, bb);
                }
            });
        }

        var current = new PixelBuffer(width, height, pixels);

        if (parameters.Denoise > 0)
        {
            PixelBuffer? nativeResult = null;
            if (_nafnetDenoiser is not null)
            {
                try
                {
                    nativeResult = _nafnetDenoiser.DenoiseBlockingOrNull(current, parameters.Denoise);
                }
                catch (Exception ex)
                {
                    fallbackErr = $"NAFNet ONNX fallback: {ex.GetType().Name}: {ex.Message}";
                }
            }

            if (nativeResult is not null)
            {
                usedDenoiseLabel = "NAFNet ONNX";
                current = nativeResult;
            }
            else
            {
                if (_nafnetDenoiser?.LastError is not null)
                    fallbackErr = _nafnetDenoiser.LastError;
                current = LowLightDenoiseStage.ApplyDenoise(current, parameters.Denoise);
            }
        }
        else
        {
            usedDenoiseLabel = hasNafnet ? "NAFNet ONNX" : "Bilateral Fallback";
        }

        _onTelemetry?.Invoke(new EnhanceTelemetry(usedColorLabel, usedDenoiseLabel, fallbackErr));

        if (parameters.Vignette != 0)
            ColorMatrixEnhancer.ApplyVignetteInPlace(current, parameters.Vignette);

        if (parameters.Sharpen > 0)
            current = TiledSharpenUpscaler.ApplyUnsharpMask(current, (parameters.Sharpen / 100f) * 0.85f);

        if (parameters.Grain > 0)
            ApplyLuminanceGrainInPlace(current, parameters.Grain);

        return current;
    }

    private static void ApplyLuminanceGrainInPlace(PixelBuffer buffer, int grainAmount)
    {
        var px = buffer.Pixels;
        float strength = (grainAmount / 100f) * 26f;

        Parallel.For(0, px.Length, i =>
        {
            unchecked
            {
                uint hash = (uint)(i + 1) * 374761393u;
                hash = (hash ^ (hash >> 13)) * 1274126177u;
                hash ^= hash >> 16;
                float noise = (((hash & 0xFFFFu) / 32767.5f) - 1f) * strength;

                int c = px[i];
                int r = Math.Clamp((int)MathF.Round(((c >> 16) & 0xFF) + noise), 0, 255);
                int g = Math.Clamp((int)MathF.Round(((c >> 8) & 0xFF) + noise), 0, 255);
                int b = Math.Clamp((int)MathF.Round((c & 0xFF) + noise), 0, 255);
                px[i] = (int)(0xFF000000u | ((uint)r << 16) | ((uint)g << 8) | (uint)b);
            }
        });
    }
}
