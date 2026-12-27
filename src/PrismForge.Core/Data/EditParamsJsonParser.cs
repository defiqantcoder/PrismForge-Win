using System.Text.Json;
using PrismForge.Core.Models;

namespace PrismForge.Core.Data;

/// <summary>
/// Strict-JSON schema prompt and parser translating local LLM outputs into clamped EditParams.
/// </summary>
public static class EditParamsJsonParser
{
    public const string SystemPrompt = """
        You are PrismForge's offline photo adjustment engine.
        Translate the user's plain-language edit request into STRICT RAW JSON only.
        Do not include markdown, explanations, or extra keys.
        Keep edits restrained and natural—preserve deep blacks and avoid washed-out shadows.
        Return a single JSON object with these numeric keys and ranges:
        {
          "exposure": float (-2.0 to 2.0),
          "highlights": int (-100 to 100),
          "shadows": int (-100 to 100),
          "contrast": int (-100 to 100),
          "clarity": int (-100 to 100),
          "warmth": int (-100 to 100),
          "dehaze": int (0 to 100),
          "denoise": int (0 to 100),
          "enhancementStrength": int (0 to 100)
        }

        Examples (text-only few-shot guidance):
        Request: "Brighten this dim indoor low-light photo without washing it out"
        {"exposure": 0.25, "highlights": -16, "shadows": 18, "contrast": 14, "clarity": 8, "warmth": 4, "dehaze": 10, "denoise": 22, "enhancementStrength": 45}

        Request: "Cut through the morning haze and give the mountains crisp punch"
        {"exposure": 0.05, "highlights": -22, "shadows": 10, "contrast": 18, "clarity": 16, "warmth": 2, "dehaze": 28, "denoise": 8, "enhancementStrength": 50}

        Request: "Soft natural portrait with warm skin tones and gentle contrast"
        {"exposure": 0.1, "highlights": -14, "shadows": 12, "contrast": 6, "clarity": -6, "warmth": 8, "dehaze": 6, "denoise": 14, "enhancementStrength": 35}
        """;

    public static EditParams? ParseEditParamsJson(string rawContent, EditParams fallback)
    {
        if (string.IsNullOrWhiteSpace(rawContent)) return null;
        int start = rawContent.IndexOf('{');
        int end = rawContent.LastIndexOf('}');
        if (start < 0 || end <= start) return null;

        string slice = rawContent[start..(end + 1)];
        try
        {
            using var doc = JsonDocument.Parse(slice);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return null;

            float GetFloat(string name, float def) =>
                root.TryGetProperty(name, out var p) && p.ValueKind == JsonValueKind.Number
                    ? p.GetSingle()
                    : def;

            int GetInt(string name, int def) =>
                root.TryGetProperty(name, out var p) && p.ValueKind == JsonValueKind.Number
                    ? (int)MathF.Round(p.GetSingle())
                    : def;

            return (fallback with
            {
                Exposure = GetFloat("exposure", fallback.Exposure),
                Highlights = GetInt("highlights", fallback.Highlights),
                Shadows = GetInt("shadows", fallback.Shadows),
                Contrast = GetInt("contrast", fallback.Contrast),
                Clarity = GetInt("clarity", fallback.Clarity),
                Warmth = GetInt("warmth", fallback.Warmth),
                Dehaze = GetInt("dehaze", fallback.Dehaze),
                Denoise = GetInt("denoise", fallback.Denoise),
                EnhancementStrength = GetInt("enhancementStrength", fallback.EnhancementStrength)
            }).Clamped();
        }
        catch
        {
            return null;
        }
    }

    public static string ParamsToJson(EditParams parameters) =>
        JsonSerializer.Serialize(new
        {
            exposure = Math.Round(parameters.Exposure, 2),
            highlights = parameters.Highlights,
            shadows = parameters.Shadows,
            contrast = parameters.Contrast,
            clarity = parameters.Clarity,
            warmth = parameters.Warmth,
            dehaze = parameters.Dehaze,
            denoise = parameters.Denoise,
            enhancementStrength = parameters.EnhancementStrength
        });
}
