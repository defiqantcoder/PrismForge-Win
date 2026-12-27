namespace PrismForge.Core.Pipeline;

public static class RawFormats
{
    public static readonly IReadOnlySet<string> Extensions = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        ".dng", ".cr2", ".cr3", ".nef", ".arw", ".raf", ".orf", ".rw2"
    };

    public static bool IsRawExtension(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return false;
        return Extensions.Contains(Path.GetExtension(path));
    }

    public static string FileDialogPattern => "*.dng;*.cr2;*.cr3;*.nef;*.arw;*.raf;*.orf;*.rw2";
}

/// <summary>
/// Abstraction for decoding raster and camera RAW files into packed ARGB PixelBuffers.
/// Core defaults to SkiaImageDecoder; Windows app supplies WicRawImageDecoder for RAW/DNG fallback.
/// </summary>
public interface IImageDecoder
{
    string? LastError { get; }

    PixelBuffer? DecodeFile(string path, int maxEdgePx = 0);

    (int Width, int Height)? PeekDimensions(string path);
}

public sealed class SkiaImageDecoder : IImageDecoder
{
    public static SkiaImageDecoder Instance { get; } = new();

    public string? LastError { get; private set; }

    public PixelBuffer? DecodeFile(string path, int maxEdgePx = 0)
    {
        LastError = null;
        if (!File.Exists(path))
        {
            LastError = $"File not found: {Path.GetFileName(path)}";
            return null;
        }

        try
        {
            var buf = PixelBuffer.DecodeFromFile(path, maxEdgePx);
            if (buf is null)
            {
                LastError = RawFormats.IsRawExtension(path)
                    ? $"RAW format '{Path.GetExtension(path).ToUpperInvariant()}' is not supported by SkiaSharp."
                    : $"Could not decode '{Path.GetFileName(path)}'.";
            }
            return buf;
        }
        catch (Exception ex)
        {
            LastError = $"Decode error ({Path.GetFileName(path)}): {ex.Message}";
            return null;
        }
    }

    public (int Width, int Height)? PeekDimensions(string path)
    {
        try
        {
            return PixelBuffer.PeekDimensions(path);
        }
        catch
        {
            return null;
        }
    }
}
