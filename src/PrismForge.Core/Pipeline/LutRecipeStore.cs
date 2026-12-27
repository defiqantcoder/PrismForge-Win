using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using PrismForge.Core.Models;
using SkiaSharp;

namespace PrismForge.Core.Pipeline;

/// <summary>
/// Parsed Adobe/Iridas .cube 3D Look-Up Table with trilinear interpolation.
/// </summary>
public sealed class CubeLut
{
    public const int MinLutSize = 2;
    public const int MaxLutSize = 65;

    public string Title { get; }
    public int Size { get; }
    public float[] DomainMin { get; }
    public float[] DomainMax { get; }
    public float[] Data { get; }

    public CubeLut(string title, int size, float[] domainMin, float[] domainMax, float[] data)
    {
        Title = title;
        Size = size;
        DomainMin = domainMin;
        DomainMax = domainMax;
        Data = data;
    }

    public void SampleTrilinear(float r, float g, float b, out float outR, out float outG, out float outB)
    {
        float maxIdx = Size - 1;
        float rn = Math.Clamp((r - DomainMin[0]) / Math.Max(DomainMax[0] - DomainMin[0], 1e-5f), 0f, 1f) * maxIdx;
        float gn = Math.Clamp((g - DomainMin[1]) / Math.Max(DomainMax[1] - DomainMin[1], 1e-5f), 0f, 1f) * maxIdx;
        float bn = Math.Clamp((b - DomainMin[2]) / Math.Max(DomainMax[2] - DomainMin[2], 1e-5f), 0f, 1f) * maxIdx;

        int r0 = Math.Clamp((int)MathF.Floor(rn), 0, Size - 1);
        int g0 = Math.Clamp((int)MathF.Floor(gn), 0, Size - 1);
        int b0 = Math.Clamp((int)MathF.Floor(bn), 0, Size - 1);
        int r1 = Math.Min(r0 + 1, Size - 1);
        int g1 = Math.Min(g0 + 1, Size - 1);
        int b1 = Math.Min(b0 + 1, Size - 1);

        float fr = rn - r0;
        float fg = gn - g0;
        float fb = bn - b0;

        int s2 = Size * Size;
        int i000 = (b0 * s2 + g0 * Size + r0) * 3;
        int i100 = (b0 * s2 + g0 * Size + r1) * 3;
        int i010 = (b0 * s2 + g1 * Size + r0) * 3;
        int i110 = (b0 * s2 + g1 * Size + r1) * 3;
        int i001 = (b1 * s2 + g0 * Size + r0) * 3;
        int i101 = (b1 * s2 + g0 * Size + r1) * 3;
        int i011 = (b1 * s2 + g1 * Size + r0) * 3;
        int i111 = (b1 * s2 + g1 * Size + r1) * 3;

        float Interp(int c)
        {
            float c00 = Data[i000 + c] + (Data[i100 + c] - Data[i000 + c]) * fr;
            float c10 = Data[i010 + c] + (Data[i110 + c] - Data[i010 + c]) * fr;
            float c01 = Data[i001 + c] + (Data[i101 + c] - Data[i001 + c]) * fr;
            float c11 = Data[i011 + c] + (Data[i111 + c] - Data[i011 + c]) * fr;
            float c0 = c00 + (c10 - c00) * fg;
            float c1 = c01 + (c11 - c01) * fg;
            return Math.Clamp(c0 + (c1 - c0) * fb, 0f, 1f);
        }

        outR = Interp(0);
        outG = Interp(1);
        outB = Interp(2);
    }

    public PixelBuffer Apply(PixelBuffer source, int intensityPercent)
    {
        float alpha = Math.Clamp(intensityPercent / 100f, 0f, 1f);
        if (alpha <= 0.001f) return source.Clone();

        float inv = 1f - alpha;
        var src = source.Pixels;
        var dst = new int[src.Length];

        Parallel.For(0, src.Length, i =>
        {
            int p = src[i];
            float r = ((p >> 16) & 0xFF) / 255f;
            float g = ((p >> 8) & 0xFF) / 255f;
            float b = (p & 0xFF) / 255f;
            SampleTrilinear(r, g, b, out float lr, out float lg, out float lb);

            int nr = Math.Clamp((int)MathF.Round((r * inv + lr * alpha) * 255f), 0, 255);
            int ng = Math.Clamp((int)MathF.Round((g * inv + lg * alpha) * 255f), 0, 255);
            int nb = Math.Clamp((int)MathF.Round((b * inv + lb * alpha) * 255f), 0, 255);
            dst[i] = unchecked((int)0xFF000000) | (nr << 16) | (ng << 8) | nb;
        });

        return new PixelBuffer(source.Width, source.Height, dst);
    }

    public static CubeLut ParseCube(string rawText, string fallbackTitle = "Imported LUT")
    {
        string title = fallbackTitle;
        int size = 0;
        var domainMin = new[] { 0f, 0f, 0f };
        var domainMax = new[] { 1f, 1f, 1f };
        var values = new List<float>();

        using var reader = new StringReader(rawText);
        string? rawLine;
        while ((rawLine = reader.ReadLine()) is not null)
        {
            int hashIdx = rawLine.IndexOf('#');
            string line = (hashIdx >= 0 ? rawLine[..hashIdx] : rawLine).Trim();
            if (line.Length == 0) continue;

            string upper = line.ToUpperInvariant();
            if (upper.StartsWith("TITLE", StringComparison.Ordinal))
            {
                string extracted = line[5..].Trim().Trim('"');
                if (extracted.Length > 0) title = extracted;
            }
            else if (upper.StartsWith("LUT_3D_SIZE", StringComparison.Ordinal))
            {
                var parts = line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length < 2 || !int.TryParse(parts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out size))
                    throw new FormatException($"Invalid LUT_3D_SIZE line: {line}");
                if (size is < MinLutSize or > MaxLutSize)
                    throw new FormatException($"Unsupported LUT_3D_SIZE {size} (must be {MinLutSize}..{MaxLutSize}).");
            }
            else if (upper.StartsWith("LUT_1D_SIZE", StringComparison.Ordinal))
            {
                throw new NotSupportedException("1D .cube LUTs are not supported yet. Please import a 3D .cube LUT.");
            }
            else if (upper.StartsWith("DOMAIN_MIN", StringComparison.Ordinal))
            {
                var parts = line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length >= 4 &&
                    float.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out float d0) &&
                    float.TryParse(parts[2], NumberStyles.Float, CultureInfo.InvariantCulture, out float d1) &&
                    float.TryParse(parts[3], NumberStyles.Float, CultureInfo.InvariantCulture, out float d2))
                {
                    domainMin[0] = d0; domainMin[1] = d1; domainMin[2] = d2;
                }
            }
            else if (upper.StartsWith("DOMAIN_MAX", StringComparison.Ordinal))
            {
                var parts = line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length >= 4 &&
                    float.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out float d0) &&
                    float.TryParse(parts[2], NumberStyles.Float, CultureInfo.InvariantCulture, out float d1) &&
                    float.TryParse(parts[3], NumberStyles.Float, CultureInfo.InvariantCulture, out float d2))
                {
                    domainMax[0] = d0; domainMax[1] = d1; domainMax[2] = d2;
                }
            }
            else
            {
                var parts = line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length >= 3 &&
                    float.TryParse(parts[0], NumberStyles.Float, CultureInfo.InvariantCulture, out float r) &&
                    float.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out float g) &&
                    float.TryParse(parts[2], NumberStyles.Float, CultureInfo.InvariantCulture, out float b))
                {
                    values.Add(r); values.Add(g); values.Add(b);
                }
            }
        }

        if (size is < MinLutSize or > MaxLutSize)
            throw new FormatException("Missing LUT_3D_SIZE header in .cube file.");

        int expected = size * size * size * 3;
        if (values.Count != expected)
            throw new FormatException($"Expected {expected / 3} RGB triplets for {size}×{size}×{size} LUT, got {values.Count / 3}.");

        return new CubeLut(title, size, domainMin, domainMax, values.ToArray());
    }
}

public sealed record EditRecipe(
    string Id,
    string Name,
    long CreatedAtEpochMs,
    EditParams Params,
    string? LutFileName = null,
    string? LutTitle = null,
    int LutIntensity = 100,
    string? BeforeThumbPath = null,
    string? AfterThumbPath = null);

public sealed record SavedLutInfo(string FileName, string Title, int Size);

public sealed class LutRecipeStore
{
    private const int MaxRecipes = 40;
    private static readonly JsonSerializerOptions JsonOpts = new() { WriteIndented = true };

    private readonly object _lock = new();
    private readonly string _baseDir;

    private string IndexPath => Path.Combine(_baseDir, "recipes_index.json");
    private string LutsDir => Path.Combine(_baseDir, "luts");
    private string ThumbsDir => Path.Combine(_baseDir, "thumbs");

    public LutRecipeStore(string baseDir)
    {
        _baseDir = baseDir;
    }

    public List<EditRecipe> LoadRecipes()
    {
        lock (_lock)
        {
            if (!File.Exists(IndexPath)) return [];
            try
            {
                var json = File.ReadAllText(IndexPath, Encoding.UTF8);
                return JsonSerializer.Deserialize<List<EditRecipe>>(json, JsonOpts) ?? [];
            }
            catch
            {
                return [];
            }
        }
    }

    public EditRecipe SaveRecipe(
        string name,
        EditParams parameters,
        byte[]? beforeThumbBytes = null,
        byte[]? afterThumbBytes = null,
        string? lutFileName = null,
        string? lutTitle = null,
        int lutIntensity = 100)
    {
        lock (_lock)
        {
            Directory.CreateDirectory(_baseDir);
            Directory.CreateDirectory(ThumbsDir);

            var existing = LoadRecipes();
            string id = $"recipe_{Guid.NewGuid():N}"[..15];
            string cleanName = string.IsNullOrWhiteSpace(name) ? $"Recipe {existing.Count + 1}" : name.Trim();

            string? beforePath = null;
            if (beforeThumbBytes is { Length: > 0 })
            {
                beforePath = Path.Combine(ThumbsDir, $"{id}_before.jpg");
                WriteAtomically(beforePath, beforeThumbBytes);
            }

            string? afterPath = null;
            if (afterThumbBytes is { Length: > 0 })
            {
                afterPath = Path.Combine(ThumbsDir, $"{id}_after.jpg");
                WriteAtomically(afterPath, afterThumbBytes);
            }

            var recipe = new EditRecipe(
                Id: id,
                Name: cleanName,
                CreatedAtEpochMs: DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
                Params: parameters.Clamped(),
                LutFileName: string.IsNullOrWhiteSpace(lutFileName) ? null : lutFileName,
                LutTitle: string.IsNullOrWhiteSpace(lutTitle) ? null : lutTitle,
                LutIntensity: Math.Clamp(lutIntensity, 0, 100),
                BeforeThumbPath: beforePath,
                AfterThumbPath: afterPath);

            var updated = new List<EditRecipe> { recipe };
            updated.AddRange(existing.Take(MaxRecipes - 1));
            WriteAtomically(IndexPath, Encoding.UTF8.GetBytes(JsonSerializer.Serialize(updated, JsonOpts)));
            return recipe;
        }
    }

    public bool DeleteRecipe(string recipeId)
    {
        lock (_lock)
        {
            var current = LoadRecipes();
            var target = current.FirstOrDefault(r => r.Id == recipeId);
            if (target is null) return false;

            try { if (target.BeforeThumbPath is not null && File.Exists(target.BeforeThumbPath)) File.Delete(target.BeforeThumbPath); } catch { }
            try { if (target.AfterThumbPath is not null && File.Exists(target.AfterThumbPath)) File.Delete(target.AfterThumbPath); } catch { }

            var remaining = current.Where(r => r.Id != recipeId).ToList();
            WriteAtomically(IndexPath, Encoding.UTF8.GetBytes(JsonSerializer.Serialize(remaining, JsonOpts)));
            return true;
        }
    }

    public (SavedLutInfo Info, CubeLut Lut) SaveCubeLut(string displayName, string rawText)
    {
        lock (_lock)
        {
            string fallback = Path.GetFileNameWithoutExtension(displayName);
            if (string.IsNullOrWhiteSpace(fallback)) fallback = "Imported LUT";

            var parsed = CubeLut.ParseCube(rawText, fallback);
            Directory.CreateDirectory(LutsDir);

            string slug = Regex.Replace(parsed.Title.ToLowerInvariant(), @"[^a-z0-9]+", "_").Trim('_');
            if (slug.Length > 28) slug = slug[..28];
            if (slug.Length == 0) slug = "lut";

            var hashBytes = SHA256.HashData(Encoding.UTF8.GetBytes(rawText));
            string hash = Convert.ToHexString(hashBytes[..4]).ToLowerInvariant();
            string fileName = $"{slug}_{hash}.cube";
            WriteAtomically(Path.Combine(LutsDir, fileName), Encoding.UTF8.GetBytes(rawText));

            return (new SavedLutInfo(fileName, parsed.Title, parsed.Size), parsed);
        }
    }

    public CubeLut? LoadCubeLut(string fileName)
    {
        lock (_lock)
        {
            string safe = Path.GetFileName(fileName);
            string full = Path.Combine(LutsDir, safe);
            if (!File.Exists(full)) return null;
            try
            {
                return CubeLut.ParseCube(File.ReadAllText(full, Encoding.UTF8), Path.GetFileNameWithoutExtension(safe));
            }
            catch
            {
                return null;
            }
        }
    }

    public List<SavedLutInfo> ListCubeLuts()
    {
        lock (_lock)
        {
            if (!Directory.Exists(LutsDir)) return [];
            return Directory.GetFiles(LutsDir, "*.cube")
                .OrderByDescending(File.GetLastWriteTimeUtc)
                .Select(path =>
                {
                    string name = Path.GetFileName(path);
                    var lut = LoadCubeLut(name);
                    return lut is null ? null : new SavedLutInfo(name, lut.Title, lut.Size);
                })
                .Where(x => x is not null)
                .Cast<SavedLutInfo>()
                .ToList();
        }
    }

    public bool DeleteCubeLut(string fileName)
    {
        lock (_lock)
        {
            string full = Path.Combine(LutsDir, Path.GetFileName(fileName));
            if (!File.Exists(full)) return false;
            File.Delete(full);
            return true;
        }
    }

    public static byte[] EncodeThumbnailJpeg(PixelBuffer source, int maxEdgePx = 160)
    {
        int longest = Math.Max(1, Math.Max(source.Width, source.Height));
        var scaled = longest > maxEdgePx
            ? source.ResizeBilinear(
                Math.Max(1, (int)MathF.Round(source.Width * (maxEdgePx / (float)longest))),
                Math.Max(1, (int)MathF.Round(source.Height * (maxEdgePx / (float)longest))))
            : source;
        return scaled.Encode(SKEncodedImageFormat.Jpeg, 80);
    }

    private static void WriteAtomically(string path, byte[] bytes)
    {
        string? dir = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        string tmp = path + ".tmp";
        File.WriteAllBytes(tmp, bytes);
        File.Move(tmp, path, overwrite: true);
    }
}
