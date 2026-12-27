using System.Globalization;

namespace PrismForge.Core.Models;

/// <summary>
/// Immutable, non-destructive edit state matching PrismForge Android's EditParams.
/// </summary>
public sealed record EditParams
{
    public const int StartupAutoEnhanceStrength = 75;

    public float Exposure { get; init; } = 0f;
    public int Highlights { get; init; } = 0;
    public int Shadows { get; init; } = 0;
    public int Contrast { get; init; } = 0;
    public int Clarity { get; init; } = 0;
    public int Warmth { get; init; } = 0;
    public int Dehaze { get; init; } = 0;
    public int Denoise { get; init; } = 0;
    public int EnhancementStrength { get; init; } = 0;

    // Secondary controls for Adjust sub-tabs (Color, Detail, Effects, Optics)
    public int Tint { get; init; } = 0;
    public int Vibrance { get; init; } = 0;
    public int Saturation { get; init; } = 0;
    public int Sharpen { get; init; } = 0;
    public int Vignette { get; init; } = 0;
    public int Grain { get; init; } = 0;
    public int ChromaticAberration { get; init; } = 0;
    public int Distortion { get; init; } = 0;

    public static EditParams Default { get; } = new();

    /// <summary>Balanced offline preset approximating punchy Auto-Enhance without washing out shadows.</summary>
    public static EditParams AutoEnhancePreset { get; } = new()
    {
        Exposure = 0.12f,
        Highlights = -18,
        Shadows = 14,
        Contrast = 16,
        Clarity = 14,
        Warmth = 6,
        Dehaze = 18,
        Denoise = 10,
        EnhancementStrength = 55,
        Vibrance = 14
    };

    public static EditParams StartupAutoEnhance { get; } = AutoEnhanceAtStrength(StartupAutoEnhanceStrength);

    public static EditParams AutoEnhanceAtStrength(int strength = StartupAutoEnhanceStrength) =>
        Default.ApplyAutoEnhanceStrength(strength);

    public bool IsDefault => Equals(Default);

    public EditParams Clamped() => this with
    {
        Exposure = Math.Clamp(Exposure, -2.0f, 2.0f),
        Highlights = Math.Clamp(Highlights, -100, 100),
        Shadows = Math.Clamp(Shadows, -100, 100),
        Contrast = Math.Clamp(Contrast, -100, 100),
        Clarity = Math.Clamp(Clarity, -100, 100),
        Warmth = Math.Clamp(Warmth, -100, 100),
        Dehaze = Math.Clamp(Dehaze, 0, 100),
        Denoise = Math.Clamp(Denoise, 0, 100),
        EnhancementStrength = Math.Clamp(EnhancementStrength, 0, 100),
        Tint = Math.Clamp(Tint, -100, 100),
        Vibrance = Math.Clamp(Vibrance, -100, 100),
        Saturation = Math.Clamp(Saturation, -100, 100),
        Sharpen = Math.Clamp(Sharpen, 0, 100),
        Vignette = Math.Clamp(Vignette, -100, 100),
        Grain = Math.Clamp(Grain, 0, 100),
        ChromaticAberration = Math.Clamp(ChromaticAberration, 0, 100),
        Distortion = Math.Clamp(Distortion, -100, 100)
    };

    public string SummaryLine()
    {
        var parts = new List<string>(8);
        if (Math.Abs(Exposure) > 0.001f) parts.Add($"exposure {FormatEv(Exposure)}");
        if (Shadows != 0) parts.Add($"shadows {FormatSigned(Shadows)}");
        if (Highlights != 0) parts.Add($"highlights {FormatSigned(Highlights)}");
        if (Contrast != 0) parts.Add($"contrast {FormatSigned(Contrast)}");
        if (Clarity != 0) parts.Add($"clarity {FormatSigned(Clarity)}");
        if (Warmth != 0) parts.Add($"warmth {FormatSigned(Warmth)}");
        if (Dehaze > 0) parts.Add($"dehaze +{Dehaze}");
        if (Denoise > 0) parts.Add($"denoise +{Denoise}");
        return parts.Count == 0 ? "unmodified source" : string.Join(" • ", parts.Take(3));
    }

    public string CompactReadout() => $"{FormatEv(Exposure)} EV • SH {FormatSigned(Shadows)}";

    /// <summary>
    /// Applies an Auto Enhance strength (0..100) by scaling AutoEnhancePreset.
    /// </summary>
    public EditParams ApplyAutoEnhanceStrength(int strength)
    {
        int clamped = Math.Clamp(strength, 0, 100);
        if (clamped == 0)
        {
            return this with
            {
                EnhancementStrength = 0,
                Exposure = 0f,
                Highlights = 0,
                Shadows = 0,
                Contrast = 0,
                Clarity = 0,
                Warmth = 0,
                Dehaze = 0,
                Denoise = 0,
                Vibrance = 0
            };
        }

        float ratio = clamped / (float)AutoEnhancePreset.EnhancementStrength;
        return this with
        {
            EnhancementStrength = clamped,
            Exposure = Math.Clamp(AutoEnhancePreset.Exposure * ratio, 0f, 1.0f),
            Highlights = Math.Clamp((int)MathF.Round(AutoEnhancePreset.Highlights * ratio), -60, 0),
            Shadows = Math.Clamp((int)MathF.Round(AutoEnhancePreset.Shadows * ratio), 0, 60),
            Contrast = Math.Clamp((int)MathF.Round(AutoEnhancePreset.Contrast * ratio), 0, 45),
            Clarity = Math.Clamp((int)MathF.Round(AutoEnhancePreset.Clarity * ratio), 0, 45),
            Warmth = Math.Clamp((int)MathF.Round(AutoEnhancePreset.Warmth * ratio), 0, 30),
            Dehaze = Math.Clamp((int)MathF.Round(AutoEnhancePreset.Dehaze * ratio), 0, 50),
            Denoise = Math.Clamp((int)MathF.Round(AutoEnhancePreset.Denoise * ratio), 0, 40),
            Vibrance = Math.Clamp((int)MathF.Round(AutoEnhancePreset.Vibrance * ratio), 0, 40)
        };
    }

    public static string FormatEv(float value)
    {
        float rounded = MathF.Round(value * 100f) / 100f;
        if (Math.Abs(rounded) < 0.005f) rounded = 0f;
        return rounded > 0f
            ? $"+{rounded.ToString("0.00", CultureInfo.InvariantCulture)}"
            : rounded.ToString("0.00", CultureInfo.InvariantCulture);
    }

    public static string FormatSigned(int value) => value > 0 ? $"+{value}" : value.ToString(CultureInfo.InvariantCulture);
}
