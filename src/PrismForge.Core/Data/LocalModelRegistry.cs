using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using PrismForge.Core.Models;

namespace PrismForge.Core.Data;

public sealed record ModelSpec(
    string Id,
    string Name,
    string FileName,
    string Runtime,
    string ApproxSizeLabel,
    string DefaultHfQuery,
    string RecommendedRepoId,
    string RecommendedFileName);

public sealed record RecommendedModel(
    string DisplayName,
    string TargetSlotId,
    string SlotBadge,
    string RepoId,
    string FileName,
    string DownloadUrl,
    string SizeHint,
    string RuntimeLabel,
    string TileHint,
    string Description);

public sealed record ModelManifestEntry(
    string SlotId,
    string RepoId,
    string FileName,
    long BytesDownloaded,
    string Sha256Prefix,
    long DownloadedAtEpochMs);

public sealed record ModelVerifyResult(
    bool IsValid,
    string Message,
    string? Sha256Prefix = null);

public static class LocalModelRegistry
{
    public const string ManifestFileName = "models_manifest.json";
    public const long MinModelBytes = 100L * 1024L;
    public const long MinTfliteBytes = 16L * 1024L;

    private static readonly JsonSerializerOptions JsonOpts = new() { WriteIndented = true };

    public static IReadOnlyList<ModelSpec> SupportedModels { get; } =
    [
        new("zero_dce", "Zero-DCE (Low-Light)", "zero_dce.onnx", "ONNX", "0.3 MB", "zero-dce onnx",
            "mlboydaisuke/zero-dce-litert", "zero_dce.onnx"),
        new("nafnet", "NAFNet (Denoise)", "nafnet_denoise.onnx", "ONNX", "28.1 MB", "nafnet onnx",
            "kurzemnieks/nafnet-gopro-onnx", "nafnet_gopro_width64.onnx"),
        new("realesrgan_fast", "Real-ESRGAN Fast (2x)", "realesrgan_fast_x2.onnx", "ONNX", "16.8 MB", "realesrgan onnx",
            "Heliosoph/realesrgan-onnx", "realesr-general-x4v3.onnx"),
        new("realesrgan_v4", "Real-ESRGAN v4 (4x)", "realesrgan_x4.onnx", "ONNX", "64.0 MB", "realesrgan x4plus",
            "othytenk/realesrgan-x4plus", "realesrgan_x4plus_fp16.onnx")
    ];

    public static IReadOnlyList<RecommendedModel> RecommendedModels { get; } =
    [
        new("NAFNet GoPro (Fast Denoise & Deblur)", "nafnet", "Denoise",
            "kurzemnieks/nafnet-gopro-onnx", "nafnet_gopro_width64.onnx",
            "https://huggingface.co/kurzemnieks/nafnet-gopro-onnx/resolve/main/nafnet_gopro_width64.onnx?download=true",
            "~68 MB", "ONNX", "[1, 3, H, W] dynamic",
            "Cleans up grain, mild motion blur, and low-light speckles while keeping textures crisp."),
        new("Real-ESRGAN General v3 (Balanced Fast Upscale)", "realesrgan_fast", "Upscale",
            "Heliosoph/realesrgan-onnx", "realesr-general-x4v3.onnx",
            "https://huggingface.co/Heliosoph/realesrgan-onnx/resolve/main/realesr-general-x4v3.onnx?download=true",
            "~4.9 MB", "ONNX", "dynamic tile",
            "Best everyday upscaler for real photos—sharpens edges and recovers fine detail cleanly."),
        new("Real-ESRGAN x4plus FP16 (Max-Detail 4x Upscale)", "realesrgan_v4", "Upscale",
            "othytenk/realesrgan-x4plus", "realesrgan_x4plus_fp16.onnx",
            "https://huggingface.co/othytenk/realesrgan-x4plus/resolve/main/realesrgan_x4plus_fp16.onnx?download=true",
            "~34 MB", "ONNX FP16", "dynamic tile",
            "Aggressive 4x enhancement for heavy crops or large prints with maximum crispness."),
        new("SwinIR Color Denoise 25 (Alternative Denoiser)", "nafnet", "Denoise",
            "Heliosoph/swinir-onnx", "swinir_denoising_color_25.onnx",
            "https://huggingface.co/Heliosoph/swinir-onnx/resolve/main/swinir_denoising_color_25.onnx?download=true",
            "~45 MB", "ONNX", "128×128 sub-tile",
            "Swin Transformer reference denoiser trained for uniform Gaussian noise."),
        new("Swin2SR Real-World x4 (Compressed-Photo SR)", "realesrgan_v4", "Upscale",
            "onnx-community/swin2SR-realworld-sr-x4-64-bsrgan-psnr-ONNX", "onnx/model.onnx",
            "https://huggingface.co/onnx-community/swin2SR-realworld-sr-x4-64-bsrgan-psnr-ONNX/resolve/main/onnx/model.onnx?download=true",
            "~48 MB", "ONNX SwinV2", "64×64 sub-tile",
            "Trained on real-world compressed images for natural textures without oversharpening.")
    ];

    public static List<LocalModelInfo> InspectModels(string modelsDir)
    {
        var manifest = LoadManifest(modelsDir);
        return SupportedModels.Select(spec =>
        {
            string path = Path.Combine(modelsDir, spec.FileName);
            bool exists = File.Exists(path) && new FileInfo(path).Length > 0;
            string sizeLabel = exists ? FormatFileSize(new FileInfo(path).Length) : spec.ApproxSizeLabel;
            manifest.TryGetValue(spec.Id, out var entry);

            string status = exists
                ? $"Installed • {sizeLabel}{(entry?.Sha256Prefix is { Length: > 0 } s ? $" • SHA: {s}" : "")}"
                : "Fallback active • Not downloaded";

            return new LocalModelInfo(
                Id: spec.Id,
                Name: spec.Name,
                MetaLine: $"{sizeLabel} • {spec.Runtime} • {spec.FileName}",
                StatusLabel: status,
                IsReady: exists);
        }).ToList();
    }

    public static string? ValidateModelHeader(string filePath, string expectedFileName)
    {
        if (!File.Exists(filePath)) return "File missing";
        long size = new FileInfo(filePath).Length;
        bool isTflite = expectedFileName.EndsWith(".tflite", StringComparison.OrdinalIgnoreCase);
        bool isCompactZeroDce = expectedFileName.Equals("zero_dce.onnx", StringComparison.OrdinalIgnoreCase);
        long minBytes = (isTflite || isCompactZeroDce) ? MinTfliteBytes : MinModelBytes;
        if (size < minBytes)
            return $"File too small ({FormatFileSize(size)}) — likely an incomplete redirect or error page";

        var head = new byte[64];
        int read;
        using (var fs = File.OpenRead(filePath))
            read = fs.Read(head, 0, head.Length);
        if (read < 8) return "Unreadable header";

        string text = Encoding.UTF8.GetString(head, 0, read).TrimStart().ToLowerInvariant();
        if (text.StartsWith("<!doctype") || text.StartsWith("<html") || text.StartsWith("{\"error\""))
            return "File contains HTML/JSON text instead of binary weights";

        if (isTflite)
        {
            string magic = Encoding.ASCII.GetString(head, 4, 4);
            if (magic != "TFL3")
                return $"Invalid TFLite header (expected TFL3, got {magic})";
        }
        return null;
    }

    public static string? ComputeSha256Prefix(string filePath)
    {
        try
        {
            using var fs = File.OpenRead(filePath);
            byte[] hash = SHA256.HashData(fs);
            return Convert.ToHexString(hash[..4]).ToLowerInvariant();
        }
        catch
        {
            return null;
        }
    }

    public static ModelVerifyResult VerifyInstalledModel(string modelsDir, string modelId)
    {
        var spec = SupportedModels.FirstOrDefault(s => s.Id == modelId);
        if (spec is null) return new ModelVerifyResult(false, "Unknown model slot");

        string path = Path.Combine(modelsDir, spec.FileName);
        string? err = ValidateModelHeader(path, spec.FileName);
        if (err is not null) return new ModelVerifyResult(false, $"Corrupted — Re-download ({err})");

        string? sha = ComputeSha256Prefix(path);
        long size = new FileInfo(path).Length;
        return new ModelVerifyResult(true, $"Valid • {FormatFileSize(size)}{(sha is not null ? $" • SHA: {sha}" : "")}", sha);
    }

    public static void ImportLocalFile(string modelsDir, string sourcePath, string modelId)
    {
        var spec = SupportedModels.FirstOrDefault(s => s.Id == modelId)
            ?? throw new InvalidOperationException($"Unknown model slot: {modelId}");

        if (!File.Exists(sourcePath))
            throw new FileNotFoundException("Selected model file was not found.", sourcePath);

        Directory.CreateDirectory(modelsDir);
        string dest = Path.Combine(modelsDir, spec.FileName);
        string tmp = dest + ".tmp";
        File.Copy(sourcePath, tmp, overwrite: true);
        if (new FileInfo(tmp).Length <= 0)
        {
            File.Delete(tmp);
            throw new InvalidDataException("Selected model file is empty.");
        }
        File.Move(tmp, dest, overwrite: true);

        string sha = ComputeSha256Prefix(dest) ?? "";
        SaveManifestEntry(modelsDir, new ModelManifestEntry(
            spec.Id, "local-import", spec.FileName,
            new FileInfo(dest).Length, sha,
            DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()));
    }

    public static bool RemoveInstalledModel(string modelsDir, string modelId)
    {
        var spec = SupportedModels.FirstOrDefault(s => s.Id == modelId);
        if (spec is null) return false;
        RemoveManifestEntry(modelsDir, modelId);
        string path = Path.Combine(modelsDir, spec.FileName);
        if (!File.Exists(path)) return false;
        File.Delete(path);
        return true;
    }

    public static Dictionary<string, ModelManifestEntry> LoadManifest(string modelsDir)
    {
        string path = Path.Combine(modelsDir, ManifestFileName);
        if (!File.Exists(path)) return [];
        try
        {
            var list = JsonSerializer.Deserialize<List<ModelManifestEntry>>(File.ReadAllText(path, Encoding.UTF8), JsonOpts) ?? [];
            return list.Where(e => !string.IsNullOrWhiteSpace(e.SlotId))
                .ToDictionary(e => e.SlotId, e => e, StringComparer.OrdinalIgnoreCase);
        }
        catch
        {
            return [];
        }
    }

    public static void SaveManifestEntry(string modelsDir, ModelManifestEntry entry)
    {
        Directory.CreateDirectory(modelsDir);
        var map = LoadManifest(modelsDir);
        map[entry.SlotId] = entry;
        WriteManifest(modelsDir, map.Values);
    }

    public static void RemoveManifestEntry(string modelsDir, string slotId)
    {
        var map = LoadManifest(modelsDir);
        if (map.Remove(slotId))
            WriteManifest(modelsDir, map.Values);
    }

    private static void WriteManifest(string modelsDir, IEnumerable<ModelManifestEntry> entries)
    {
        string target = Path.Combine(modelsDir, ManifestFileName);
        string tmp = target + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(entries.ToList(), JsonOpts), Encoding.UTF8);
        File.Move(tmp, target, overwrite: true);
    }

    public static string FormatFileSize(long bytes)
    {
        double mb = bytes / (1024.0 * 1024.0);
        return $"{mb.ToString("0.0", CultureInfo.InvariantCulture)} MB";
    }
}
