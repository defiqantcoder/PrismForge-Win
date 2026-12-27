using System.Globalization;

namespace PrismForge.Core.Models;

public enum EditorTab
{
    AutoEnhance,
    Adjust,
    AiPrompt,
    Upscale,
    History
}

public enum AdjustSubTab
{
    Light,
    Color,
    Detail,
    Effects,
    Optics
}

public enum GalleryFilter
{
    All,
    RawDng,
    Jpeg,
    WebP
}

public enum GallerySort
{
    Recent,
    Name,
    Resolution
}

public enum UpscaleEngine
{
    RealEsrgan2x,
    RealEsrgan4x,
    FastSharpen
}

public enum ExportFormat
{
    Jpeg,
    Png,
    WebP
}

public enum LocalLlmStatus
{
    HeuristicsOnly,
    Ready,
    Connecting,
    Error
}

public enum BatchEditMode
{
    AutoEnhance,
    CurrentEdits,
    Recipe
}

public enum BatchItemStatus
{
    Pending,
    Processing,
    Done,
    Failed
}

public static class ModelEnumExtensions
{
    public static string Label(this EditorTab tab) => tab switch
    {
        EditorTab.AutoEnhance => "Auto Enhance",
        EditorTab.Adjust => "Adjust",
        EditorTab.AiPrompt => "AI Prompt",
        EditorTab.Upscale => "Upscale",
        EditorTab.History => "History",
        _ => tab.ToString()
    };

    public static string CompactLabel(this EditorTab tab) => tab switch
    {
        EditorTab.AutoEnhance => "Auto",
        EditorTab.Adjust => "Adjust",
        EditorTab.AiPrompt => "Prompt",
        EditorTab.Upscale => "Upscale",
        EditorTab.History => "History",
        _ => tab.ToString()
    };

    public static string Label(this GalleryFilter f) => f switch
    {
        GalleryFilter.All => "All",
        GalleryFilter.RawDng => "RAW / DNG",
        GalleryFilter.Jpeg => "JPEG",
        GalleryFilter.WebP => "WebP",
        _ => f.ToString()
    };

    public static string Label(this GallerySort s) => s switch
    {
        GallerySort.Recent => "Most recent",
        GallerySort.Name => "Filename",
        GallerySort.Resolution => "Resolution",
        _ => s.ToString()
    };

    public static string Label(this BatchEditMode m) => m switch
    {
        BatchEditMode.AutoEnhance => "Auto Enhance",
        BatchEditMode.CurrentEdits => "Current Edits",
        BatchEditMode.Recipe => "Saved Recipe",
        _ => m.ToString()
    };

    public static string Title(this UpscaleEngine e) => e switch
    {
        UpscaleEngine.RealEsrgan2x => "Standard 2x (Balanced)",
        UpscaleEngine.RealEsrgan4x => "Ultra 4x (Max Detail)",
        UpscaleEngine.FastSharpen => "Fast Sharpen (1x)",
        _ => e.ToString()
    };

    public static string Subtitle(this UpscaleEngine e) => e switch
    {
        UpscaleEngine.RealEsrgan2x => "Denoise + sharp detail. Recommended.",
        UpscaleEngine.RealEsrgan4x => "For large prints or heavy crops.",
        UpscaleEngine.FastSharpen => "Instant contrast and edge sharpening.",
        _ => string.Empty
    };

    public static string MetaLine(this UpscaleEngine e) => e switch
    {
        UpscaleEngine.RealEsrgan2x => "~1.2s • Real-ESRGAN Fast (ONNX / fallback)",
        UpscaleEngine.RealEsrgan4x => "~3.5s • Real-ESRGAN v4 (ONNX / fallback)",
        UpscaleEngine.FastSharpen => "~0.1s • Unsharp Mask • Instant",
        _ => string.Empty
    };

    public static string ButtonLabel(this UpscaleEngine e) => e switch
    {
        UpscaleEngine.RealEsrgan2x => "Process with Real-ESRGAN 2x",
        UpscaleEngine.RealEsrgan4x => "Process with Real-ESRGAN 4x",
        UpscaleEngine.FastSharpen => "Process with Fast Sharpen",
        _ => "Process"
    };

    public static int ScaleFactor(this UpscaleEngine e) => e switch
    {
        UpscaleEngine.RealEsrgan2x => 2,
        UpscaleEngine.RealEsrgan4x => 4,
        _ => 1
    };

    public static string Label(this ExportFormat f) => f switch
    {
        ExportFormat.Jpeg => "JPEG",
        ExportFormat.Png => "PNG",
        ExportFormat.WebP => "WebP",
        _ => f.ToString()
    };

    public static string Extension(this ExportFormat f) => f switch
    {
        ExportFormat.Jpeg => "jpg",
        ExportFormat.Png => "png",
        ExportFormat.WebP => "webp",
        _ => "jpg"
    };

    public static bool SupportsQuality(this ExportFormat f) => f is ExportFormat.Jpeg or ExportFormat.WebP;
}

public sealed record GalleryPhoto(
    string Id,
    string FileName,
    string FormatBadge,
    string ResolutionLabel,
    string RelativeDate,
    float Megapixels,
    int SortOrder,
    int Width = 4032,
    int Height = 5040,
    string ExifSummary = "24mm • f/1.8 • ISO 80",
    string? SampleResourceName = null,
    string? FilePath = null,
    string ContentDescription = "");

public sealed record PhotoMetadata(
    string FileName = "IMG_20261108_1422.RAW",
    int Width = 4032,
    int Height = 5040,
    string ExifSummary = "24mm • f/1.8 • ISO 80",
    string FormatLabel = "RAW")
{
    public string DimensionsLabel => $"{Width}×{Height}";
    public string MegapixelsLabel
    {
        get
        {
            double mp = ((long)Width * Height) / 1_000_000.0;
            return $"{mp.ToString("0.0", CultureInfo.InvariantCulture)} MP";
        }
    }
}

public sealed record AutoEnhanceToggles(
    bool ShadowRecovery = true,
    bool Dehaze = true,
    bool ColorPop = true,
    bool Denoise = true);

public sealed record EditSnapshot(
    string Id,
    string Title,
    string Subtitle,
    string Timestamp,
    EditParams Params);

public sealed record HistogramData(
    float[] Red,
    float[] Green,
    float[] Blue,
    float[] Luma)
{
    public static HistogramData Empty { get; } = new(
        new float[32],
        new float[32],
        new float[32],
        new float[32]);
}

public sealed record ExportSettings(
    ExportFormat Format = ExportFormat.Jpeg,
    int Quality = 95,
    bool StripExif = true,
    bool KeepSrgb = true,
    string OutputFolder = "");

public sealed record LocalModelInfo(
    string Id,
    string Name,
    string MetaLine,
    string StatusLabel,
    bool IsReady,
    string? VerifyStatus = null,
    bool IsActive = false);

public sealed record ActiveEngineStatus(
    string ColorEngineLabel = "ColorMatrix",
    string DenoiseEngineLabel = "Raw Sliders",
    string UpscaleEngineLabel = "Unsharp Mask Fallback",
    string HardwareLabel = "CPU",
    bool IsInferenceRunning = false,
    string? ActiveTaskLabel = null,
    long LastInferenceMs = 0,
    string? LastCompletedLabel = null,
    string? LastModelError = null)
{
    public string SummaryPillText() => (IsInferenceRunning, !string.IsNullOrWhiteSpace(ActiveTaskLabel)) switch
    {
        (true, true) => ActiveTaskLabel!,
        _ when LastCompletedLabel is not null && LastInferenceMs > 0 =>
            $"Done in {LastInferenceMs}ms • {LastCompletedLabel}",
        _ when ColorEngineLabel == "ColorMatrix" =>
            "Active: ColorMatrix • Raw Sliders",
        _ =>
            $"Active: {ColorEngineLabel.Replace(" Fallback", "")} + {DenoiseEngineLabel.Replace(" Fallback", "")} • {HardwareLabel}"
    };
}

public sealed record ProcessingState(
    bool IsRunning = false,
    string Title = "Tiled Inference Active",
    string EngineName = "Real-ESRGAN 2x",
    int CurrentTile = 0,
    int TotalTiles = 9,
    string ElapsedLabel = "0.0s",
    string Description = "")
{
    public float Progress => TotalTiles <= 0 ? 0f : Math.Clamp(CurrentTile / (float)TotalTiles, 0f, 1f);
    public int Percent => (int)(Progress * 100f);
}

public sealed record BatchPhotoItem(
    string Id,
    string FileName,
    string? FilePath = null,
    string? SampleResourceName = null,
    int Width = 4032,
    int Height = 3024,
    string FormatBadge = "JPG",
    BatchItemStatus Status = BatchItemStatus.Pending,
    string? OutputPath = null,
    string? Error = null);
