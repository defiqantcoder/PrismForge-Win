using System.Text.RegularExpressions;
using PrismForge.Core.Models;

namespace PrismForge.Core.Pipeline;

/// <summary>
/// Instant, zero-model offline prompt interpreter supporting multi-clause prompts,
/// negation ("no warmth", "not moody", "without glare"), and intensity scaling
/// ("slightly", "subtle", "a bit", "strongly", "dramatic").
/// </summary>
public static class LocalPromptHeuristics
{
    private static readonly Regex ClauseSplitRegex = new(
        @"(?:\s*[,;.!?]\s*|\s+\b(?:but|while|yet|except)\b\s+|\s+(?=\bwithout\b))",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex NegationRegex = new(
        @"\b(?:no|not|don'?t|never|without|avoid|remove|zero|less)\b",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly string[] SoftModifiers =
        ["slightly", "subtle", "subtly", "a bit", "a little", "tiny bit", "gently", "gentle", "lightly", "mildly", "mild", "touch of", "hint of"];

    private static readonly string[] StrongModifiers =
        ["strongly", "strong", "very", "super", "heavily", "heavy", "much", "dramatic", "dramatically", "intense", "extremely", "max", "boost"];

    public static EditParams Interpret(string prompt, EditParams current)
    {
        string text = prompt.Trim().ToLowerInvariant();
        if (text.Length == 0) return current;

        if (ContainsAny(text, "reset", "original", "unmodified", "clear edits") &&
            !Regex.IsMatch(text, @"\b(?:not|don'?t|no)\s+(?:reset|original|clear)\b"))
        {
            return EditParams.Default;
        }

        float exposure = current.Exposure;
        float highlights = current.Highlights;
        float shadows = current.Shadows;
        float contrast = current.Contrast;
        float clarity = current.Clarity;
        float warmth = current.Warmth;
        float dehaze = current.Dehaze;
        float denoise = current.Denoise;
        int strength = current.EnhancementStrength;
        float vibrance = current.Vibrance;
        float saturation = current.Saturation;
        float grain = current.Grain;

        bool matched = false;
        bool forceNeutralWarmth = false;
        bool forceNeutralDenoise = false;
        bool forceNeutralGrain = false;

        // Split into clauses so negation/intensity modifiers scope naturally to each phrase.
        // Preserve "black and white" while splitting independent "and" clauses that carry modifiers or negations.
        var rawClauses = ClauseSplitRegex.Split(text)
            .SelectMany(SplitSafeAnd)
            .Select(c => c.Trim())
            .Where(c => c.Length > 0);

        foreach (var clause in rawClauses)
        {
            bool negated = NegationRegex.IsMatch(clause);
            float scale = ResolveIntensityScale(clause);

            // Warmth / golden
            if (ContainsAny(clause, "golden", "sunset", "warm", "warmth", "warmer", "cozy", "amber"))
            {
                if (negated)
                {
                    warmth = 0f;
                    forceNeutralWarmth = true;
                }
                else
                {
                    warmth += 20f * scale;
                    highlights -= 14f * scale;
                    vibrance += 10f * scale;
                }
                matched = true;
            }

            // Cool
            if (ContainsAny(clause, "cool", "cooler", "cold", "blue", "crisp winter", "icy"))
            {
                if (!negated)
                {
                    warmth -= 20f * scale;
                    dehaze += 8f * scale;
                }
                matched = true;
            }

            // Brighten / Exposure
            if (ContainsAny(clause, "bright", "brighter", "lighter", "lift", "expose") &&
                !ContainsAny(clause, "shadow", "foreground", "rock", "dark area"))
            {
                if (!negated)
                {
                    exposure += 0.30f * scale;
                    shadows += 16f * scale;
                }
                matched = true;
            }
            else if (ContainsAny(clause, "bright", "brighter", "lighter", "expose") && !negated)
            {
                exposure += 0.30f * scale;
                matched = true;
            }

            // Dark / Moody
            if (ContainsAny(clause, "dark", "moody", "dim", "deep shadow") ||
                (clause.Contains("dramatic") && !ContainsAny(clause, "contrast", "sharp", "clarity", "warm", "vibrant", "bright", "denoise", "dehaze", "shadow", "highlight", "black and white", "b&w", "monochrome")))
            {
                if (!negated)
                {
                    exposure -= 0.18f * scale;
                    contrast += 20f * scale;
                    shadows -= 10f * scale;
                    highlights -= 15f * scale;
                }
                matched = true;
            }

            // Shadows
            if (ContainsAny(clause, "shadow", "foreground", "rock", "underexposed", "dark area"))
            {
                if (!negated)
                {
                    shadows += 24f * scale;
                    clarity += 12f * scale;
                }
                matched = true;
            }

            // Highlights / Sky
            if (ContainsAny(clause, "highlight", "sky", "blow", "glare", "clouds"))
            {
                if (!negated)
                {
                    highlights -= 28f * scale;
                    dehaze += 12f * scale;
                }
                matched = true;
            }

            // Dehaze / Contrast / Pop
            if (ContainsAny(clause, "dehaze", "haze", "fog", "mist", "punch", "pop", "contrast"))
            {
                if (!negated)
                {
                    if (ContainsAny(clause, "dehaze", "haze", "fog", "mist"))
                        dehaze += 22f * scale;
                    contrast += 14f * scale;
                    if (ContainsAny(clause, "dehaze", "haze", "fog", "mist", "punch", "pop"))
                        clarity += 10f * scale;
                }
                else if (ContainsAny(clause, "dehaze", "haze"))
                {
                    dehaze = 0f;
                }
                matched = true;
            }

            // Sharpen / Detail / Clarity
            if (ContainsAny(clause, "sharp", "crisp", "detail", "texture", "clarity"))
            {
                if (!negated)
                {
                    clarity += 20f * scale;
                    contrast += 8f * scale;
                }
                else
                {
                    clarity = Math.Min(clarity, 0f);
                }
                matched = true;
            }

            // Denoise / Noise / Grain
            if (ContainsAny(clause, "denoise", "noise", "smooth", "clean", "night", "low light"))
            {
                if (negated)
                {
                    denoise = 0f;
                    forceNeutralDenoise = true;
                }
                else
                {
                    denoise += 28f * scale;
                    if (ContainsAny(clause, "night", "low light"))
                        shadows += 14f * scale;
                }
                matched = true;
            }

            if (clause.Contains("grain"))
            {
                if (negated)
                {
                    grain = 0f;
                    forceNeutralGrain = true;
                    if (ContainsAny(clause, "no grain", "without grain", "remove grain"))
                        denoise += 20f * scale;
                }
                else
                {
                    grain += 22f * scale;
                }
                matched = true;
            }

            // Vibrance / Saturation
            if (ContainsAny(clause, "vibrant", "color", "colorful", "vivid", "rich", "saturation"))
            {
                if (negated)
                {
                    vibrance = Math.Min(vibrance, 0f);
                    saturation = Math.Min(saturation, 0f);
                }
                else
                {
                    vibrance += 22f * scale;
                    saturation += 6f * scale;
                }
                matched = true;
            }

            // Muted / Soft / Pastel
            if (ContainsAny(clause, "muted", "desaturate", "soft", "pastel", "matte"))
            {
                if (!negated)
                {
                    saturation -= 18f * scale;
                    contrast -= 10f * scale;
                }
                matched = true;
            }

            // Black and White
            if (ContainsAny(clause, "black and white", "b&w", "monochrome", "grayscale"))
            {
                if (!negated)
                {
                    saturation = -100f;
                    contrast += 18f * scale;
                    clarity += 12f * scale;
                }
                matched = true;
            }

            // Portrait / Skin
            if (ContainsAny(clause, "portrait", "skin", "face"))
            {
                if (!negated)
                {
                    highlights -= 10f * scale;
                    shadows += 10f * scale;
                    if (!forceNeutralWarmth) warmth += 6f * scale;
                    clarity -= 6f * scale;
                    if (!forceNeutralDenoise) denoise += 12f * scale;
                }
                matched = true;
            }
        }

        if (forceNeutralWarmth) warmth = 0f;
        if (forceNeutralDenoise) denoise = 0f;
        if (forceNeutralGrain) grain = 0f;

        if (!matched)
        {
            strength = Math.Max(strength, 55);
            contrast += 8f; clarity += 8f; dehaze += 12f; highlights -= 10f; shadows += 10f;
        }
        else if (strength == 0)
        {
            strength = 35;
        }

        return (current with
        {
            Exposure = exposure,
            Highlights = (int)MathF.Round(highlights),
            Shadows = (int)MathF.Round(shadows),
            Contrast = (int)MathF.Round(contrast),
            Clarity = (int)MathF.Round(clarity),
            Warmth = (int)MathF.Round(warmth),
            Dehaze = (int)MathF.Round(dehaze),
            Denoise = (int)MathF.Round(denoise),
            EnhancementStrength = strength,
            Vibrance = (int)MathF.Round(vibrance),
            Saturation = (int)MathF.Round(saturation),
            Grain = (int)MathF.Round(grain)
        }).Clamped();
    }

    private static float ResolveIntensityScale(string clause)
    {
        if (ContainsAny(clause, SoftModifiers)) return 0.5f;
        if (ContainsAny(clause, StrongModifiers)) return 1.55f;
        return 1.0f;
    }

    private static IEnumerable<string> SplitSafeAnd(string clause)
    {
        // Protect "black and white" from splitting
        const string sentinel = "black__and__white";
        string protectedText = clause.Replace("black and white", sentinel, StringComparison.OrdinalIgnoreCase);

        // Only split on " and " when there's a likely multi-intent clause
        var parts = Regex.Split(protectedText, @"\s+\band\b\s+", RegexOptions.IgnoreCase);
        if (parts.Length == 1)
        {
            yield return clause;
            yield break;
        }

        foreach (var part in parts)
        {
            yield return part.Replace(sentinel, "black and white", StringComparison.OrdinalIgnoreCase);
        }
    }

    private static bool ContainsAny(string text, params string[] terms) =>
        terms.Any(text.Contains);
}
