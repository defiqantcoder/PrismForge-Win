using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using PrismForge.Core.Pipeline;

namespace PrismForge.App.Converters;

/// <summary>
/// Windows image decoder that uses SkiaSharp first and falls back to WIC (BitmapDecoder)
/// for camera RAW/DNG formats (.dng, .cr2, .cr3, .nef, .arw, .raf, .orf, .rw2) and any
/// installed Windows Imaging Component codecs.
/// </summary>
public sealed class WicRawImageDecoder : IImageDecoder
{
    private readonly ThreadLocal<string?> _lastError = new();

    public string? LastError => _lastError.Value;

    public PixelBuffer? DecodeFile(string path, int maxEdgePx = 0)
    {
        _lastError.Value = null;
        if (!File.Exists(path))
        {
            _lastError.Value = $"File not found: {Path.GetFileName(path)}";
            return null;
        }

        var skiaBuf = SkiaImageDecoder.Instance.DecodeFile(path, maxEdgePx);
        if (skiaBuf is not null)
            return skiaBuf;

        // Fallback to Windows Imaging Component (WIC) for RAW / DNG / codec-backed formats.
        try
        {
            using var stream = File.OpenRead(path);
            var decoder = BitmapDecoder.Create(
                stream,
                BitmapCreateOptions.PreservePixelFormat | BitmapCreateOptions.IgnoreColorProfile,
                BitmapCacheOption.OnLoad);

            if (decoder.Frames.Count == 0)
            {
                _lastError.Value = BuildUnsupportedMessage(path, "No image frame found.");
                return null;
            }

            BitmapSource frame = decoder.Frames[0];
            frame = ApplyExifOrientation(frame, decoder.Frames[0].Metadata as BitmapMetadata);

            if (maxEdgePx > 0)
            {
                int longest = Math.Max(frame.PixelWidth, frame.PixelHeight);
                if (longest > maxEdgePx)
                {
                    double scale = maxEdgePx / (double)longest;
                    var scaled = new TransformedBitmap(frame, new ScaleTransform(scale, scale));
                    scaled.Freeze();
                    frame = scaled;
                }
            }

            var bgra = new FormatConvertedBitmap(frame, PixelFormats.Bgra32, null, 0);
            bgra.Freeze();

            int w = bgra.PixelWidth;
            int h = bgra.PixelHeight;
            var pixels = new int[w * h];
            bgra.CopyPixels(pixels, w * 4, 0);

            // Normalize opaque alpha for photo editing buffers
            const int opaque = unchecked((int)0xFF000000);
            for (int i = 0; i < pixels.Length; i++)
                pixels[i] |= opaque;

            return new PixelBuffer(w, h, pixels);
        }
        catch (NotSupportedException ex)
        {
            _lastError.Value = BuildUnsupportedMessage(path, ex.Message);
            return null;
        }
        catch (FileFormatException ex)
        {
            _lastError.Value = BuildUnsupportedMessage(path, ex.Message);
            return null;
        }
        catch (Exception ex)
        {
            _lastError.Value = BuildUnsupportedMessage(path, ex.Message);
            return null;
        }
    }

    public (int Width, int Height)? PeekDimensions(string path)
    {
        var skiaDims = SkiaImageDecoder.Instance.PeekDimensions(path);
        if (skiaDims is not null)
            return skiaDims;

        if (!File.Exists(path)) return null;

        try
        {
            using var stream = File.OpenRead(path);
            var decoder = BitmapDecoder.Create(
                stream,
                BitmapCreateOptions.DelayCreation | BitmapCreateOptions.IgnoreColorProfile,
                BitmapCacheOption.None);

            if (decoder.Frames.Count == 0) return null;
            var frame = decoder.Frames[0];
            int w = frame.PixelWidth;
            int h = frame.PixelHeight;

            if (frame.Metadata is BitmapMetadata meta && TryReadOrientation(meta, out int orient) && orient is >= 5 and <= 8)
                return (h, w);

            return (w, h);
        }
        catch
        {
            return null;
        }
    }

    private static BitmapSource ApplyExifOrientation(BitmapSource source, BitmapMetadata? metadata)
    {
        if (metadata is null || !TryReadOrientation(metadata, out int orientation))
            return source;

        Transform? transform = orientation switch
        {
            2 => new ScaleTransform(-1, 1),
            3 => new RotateTransform(180),
            4 => new ScaleTransform(1, -1),
            5 => new TransformGroup { Children = [new RotateTransform(90), new ScaleTransform(-1, 1)] },
            6 => new RotateTransform(90),
            7 => new TransformGroup { Children = [new RotateTransform(270), new ScaleTransform(-1, 1)] },
            8 => new RotateTransform(270),
            _ => null
        };

        if (transform is null) return source;
        var transformed = new TransformedBitmap(source, transform);
        transformed.Freeze();
        return transformed;
    }

    private static bool TryReadOrientation(BitmapMetadata metadata, out int orientation)
    {
        orientation = 1;
        string[] queries = ["/app1/ifd/{ushort=274}", "System.Photo.Orientation"];
        foreach (var q in queries)
        {
            try
            {
                if (metadata.ContainsQuery(q))
                {
                    object? raw = metadata.GetQuery(q);
                    if (raw is ushort u) { orientation = u; return true; }
                    if (raw is int i) { orientation = i; return true; }
                }
            }
            catch { }
        }
        return false;
    }

    private static string BuildUnsupportedMessage(string path, string detail)
    {
        string ext = Path.GetExtension(path).ToUpperInvariant();
        if (RawFormats.IsRawExtension(path))
        {
            return $"Cannot decode RAW file '{Path.GetFileName(path)}' ({ext}). Install Microsoft's 'Raw Image Extension' from the Microsoft Store or convert to DNG/TIFF. ({detail})";
        }
        return $"Cannot decode '{Path.GetFileName(path)}': {detail}";
    }
}
