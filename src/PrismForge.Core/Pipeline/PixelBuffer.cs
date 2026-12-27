using SkiaSharp;

namespace PrismForge.Core.Pipeline;

/// <summary>
/// Cross-platform packed ARGB (0xAARRGGBB) pixel buffer so core image algorithms stay pure .NET
/// and unit-testable without WPF UI dependencies.
/// </summary>
public sealed class PixelBuffer
{
    public static IImageDecoder DefaultDecoder { get; set; } = SkiaImageDecoder.Instance;

    public int Width { get; }
    public int Height { get; }
    public int[] Pixels { get; }

    public PixelBuffer(int width, int height)
    {
        if (width <= 0 || height <= 0)
            throw new ArgumentOutOfRangeException(nameof(width), "Buffer dimensions must be positive.");
        Width = width;
        Height = height;
        Pixels = new int[checked(width * height)];
    }

    public PixelBuffer(int width, int height, int[] pixels)
    {
        if (width <= 0 || height <= 0)
            throw new ArgumentOutOfRangeException(nameof(width), "Buffer dimensions must be positive.");
        if (pixels.Length != width * height)
            throw new ArgumentException($"Expected {width * height} pixels, got {pixels.Length}.", nameof(pixels));
        Width = width;
        Height = height;
        Pixels = pixels;
    }

    public PixelBuffer Clone() => new(Width, Height, (int[])Pixels.Clone());

    public PixelBuffer Crop(int left, int top, int width, int height)
    {
        left = Math.Clamp(left, 0, Width - 1);
        top = Math.Clamp(top, 0, Height - 1);
        width = Math.Clamp(width, 1, Width - left);
        height = Math.Clamp(height, 1, Height - top);

        var dst = new int[width * height];
        for (int y = 0; y < height; y++)
        {
            Array.Copy(Pixels, (top + y) * Width + left, dst, y * width, width);
        }
        return new PixelBuffer(width, height, dst);
    }

    public void BlitFrom(PixelBuffer src, int srcX, int srcY, int dstX, int dstY, int copyW, int copyH)
    {
        if (dstX < 0) { srcX -= dstX; copyW += dstX; dstX = 0; }
        if (dstY < 0) { srcY -= dstY; copyH += dstY; dstY = 0; }
        if (srcX < 0) { dstX -= srcX; copyW += srcX; srcX = 0; }
        if (srcY < 0) { dstY -= srcY; copyH += srcY; srcY = 0; }
        copyW = Math.Min(copyW, Math.Min(src.Width - srcX, Width - dstX));
        copyH = Math.Min(copyH, Math.Min(src.Height - srcY, Height - dstY));
        if (copyW <= 0 || copyH <= 0) return;

        for (int y = 0; y < copyH; y++)
        {
            Array.Copy(src.Pixels, (srcY + y) * src.Width + srcX, Pixels, (dstY + y) * Width + dstX, copyW);
        }
    }

    public PixelBuffer ResizeBilinear(int targetWidth, int targetHeight)
    {
        targetWidth = Math.Max(1, targetWidth);
        targetHeight = Math.Max(1, targetHeight);
        if (targetWidth == Width && targetHeight == Height) return Clone();

        var dst = new int[targetWidth * targetHeight];
        float xRatio = Width / (float)targetWidth;
        float yRatio = Height / (float)targetHeight;

        Parallel.For(0, targetHeight, y =>
        {
            float srcY = (y + 0.5f) * yRatio - 0.5f;
            int y0 = Math.Clamp((int)MathF.Floor(srcY), 0, Height - 1);
            int y1 = Math.Clamp(y0 + 1, 0, Height - 1);
            float wy = Math.Clamp(srcY - y0, 0f, 1f);
            float iwy = 1f - wy;
            int row0 = y0 * Width;
            int row1 = y1 * Width;
            int dstRow = y * targetWidth;

            for (int x = 0; x < targetWidth; x++)
            {
                float srcX = (x + 0.5f) * xRatio - 0.5f;
                int x0 = Math.Clamp((int)MathF.Floor(srcX), 0, Width - 1);
                int x1 = Math.Clamp(x0 + 1, 0, Width - 1);
                float wx = Math.Clamp(srcX - x0, 0f, 1f);
                float iwx = 1f - wx;

                int p00 = Pixels[row0 + x0];
                int p10 = Pixels[row0 + x1];
                int p01 = Pixels[row1 + x0];
                int p11 = Pixels[row1 + x1];

                float w00 = iwx * iwy;
                float w10 = wx * iwy;
                float w01 = iwx * wy;
                float w11 = wx * wy;

                int r = Math.Clamp((int)MathF.Round(((p00 >> 16) & 0xFF) * w00 + ((p10 >> 16) & 0xFF) * w10 + ((p01 >> 16) & 0xFF) * w01 + ((p11 >> 16) & 0xFF) * w11), 0, 255);
                int g = Math.Clamp((int)MathF.Round(((p00 >> 8) & 0xFF) * w00 + ((p10 >> 8) & 0xFF) * w10 + ((p01 >> 8) & 0xFF) * w01 + ((p11 >> 8) & 0xFF) * w11), 0, 255);
                int b = Math.Clamp((int)MathF.Round((p00 & 0xFF) * w00 + (p10 & 0xFF) * w10 + (p01 & 0xFF) * w01 + (p11 & 0xFF) * w11), 0, 255);
                dst[dstRow + x] = unchecked((int)0xFF000000) | (r << 16) | (g << 8) | b;
            }
        });

        return new PixelBuffer(targetWidth, targetHeight, dst);
    }

    public unsafe SKBitmap ToSKBitmap()
    {
        var bmp = new SKBitmap(Width, Height, SKColorType.Bgra8888, SKAlphaType.Premul);
        byte* dst = (byte*)bmp.GetPixels().ToPointer();
        int rowBytes = bmp.RowBytes;
        for (int y = 0; y < Height; y++)
        {
            int* dstRow = (int*)(dst + y * rowBytes);
            int srcOff = y * Width;
            for (int x = 0; x < Width; x++)
            {
                // On little-endian x64 Windows, BGRA byte order in memory is identical to 0xAARRGGBB uint32
                dstRow[x] = Pixels[srcOff + x];
            }
        }
        return bmp;
    }

    public static unsafe PixelBuffer FromSKBitmap(SKBitmap source)
    {
        SKBitmap converted = source;
        bool disposeConverted = false;
        if (source.ColorType != SKColorType.Bgra8888)
        {
            converted = new SKBitmap(source.Width, source.Height, SKColorType.Bgra8888, SKAlphaType.Unpremul);
            source.CopyTo(converted, SKColorType.Bgra8888);
            disposeConverted = true;
        }

        try
        {
            int w = converted.Width;
            int h = converted.Height;
            var pixels = new int[w * h];
            byte* src = (byte*)converted.GetPixels().ToPointer();
            int rowBytes = converted.RowBytes;

            for (int y = 0; y < h; y++)
            {
                int* srcRow = (int*)(src + y * rowBytes);
                int dstOff = y * w;
                for (int x = 0; x < w; x++)
                {
                    // Ensure alpha=255 for photo editing buffers
                    pixels[dstOff + x] = srcRow[x] | unchecked((int)0xFF000000);
                }
            }
            return new PixelBuffer(w, h, pixels);
        }
        finally
        {
            if (disposeConverted) converted.Dispose();
        }
    }

    public static PixelBuffer? DecodeFromBytes(byte[] bytes, int maxEdgePx = 0)
    {
        using var data = SKData.CreateCopy(bytes);
        using var codec = SKCodec.Create(data);
        if (codec is null) return null;

        var info = codec.Info;
        var decodedInfo = new SKImageInfo(info.Width, info.Height, SKColorType.Bgra8888, SKAlphaType.Unpremul);
        using var raw = new SKBitmap(decodedInfo);
        var result = codec.GetPixels(decodedInfo, raw.GetPixels());
        if (result != SKCodecResult.Success && result != SKCodecResult.IncompleteInput)
            return null;

        using var oriented = ApplyOrientation(raw, codec.EncodedOrigin);
        int longest = Math.Max(oriented.Width, oriented.Height);
        if (maxEdgePx > 0 && longest > maxEdgePx)
        {
            float scale = maxEdgePx / (float)longest;
            int targetW = Math.Max(1, (int)MathF.Round(oriented.Width * scale));
            int targetH = Math.Max(1, (int)MathF.Round(oriented.Height * scale));
            using var resized = oriented.Resize(new SKImageInfo(targetW, targetH, SKColorType.Bgra8888, SKAlphaType.Unpremul), SKSamplingOptions.Default);
            return resized is not null ? FromSKBitmap(resized) : FromSKBitmap(oriented);
        }

        return FromSKBitmap(oriented);
    }

    public static PixelBuffer? DecodeFromFile(string path, int maxEdgePx = 0)
    {
        if (!File.Exists(path)) return null;
        var bytes = File.ReadAllBytes(path);
        return DecodeFromBytes(bytes, maxEdgePx);
    }

    public static (int Width, int Height)? PeekDimensions(string path)
    {
        if (!File.Exists(path)) return null;
        using var stream = File.OpenRead(path);
        using var codec = SKCodec.Create(stream);
        if (codec is null) return null;
        bool swap = codec.EncodedOrigin is SKEncodedOrigin.LeftTop or SKEncodedOrigin.RightTop
            or SKEncodedOrigin.RightBottom or SKEncodedOrigin.LeftBottom;
        return swap ? (codec.Info.Height, codec.Info.Width) : (codec.Info.Width, codec.Info.Height);
    }

    public byte[] Encode(SKEncodedImageFormat format, int quality)
    {
        using var bmp = ToSKBitmap();
        using var image = SKImage.FromBitmap(bmp);
        using var data = image.Encode(format, Math.Clamp(quality, 1, 100));
        return data.ToArray();
    }

    private static SKBitmap ApplyOrientation(SKBitmap bitmap, SKEncodedOrigin origin)
    {
        if (origin == SKEncodedOrigin.TopLeft || origin == SKEncodedOrigin.Default)
            return bitmap.Copy();

        bool swap = origin is SKEncodedOrigin.LeftTop or SKEncodedOrigin.RightTop
            or SKEncodedOrigin.RightBottom or SKEncodedOrigin.LeftBottom;
        int w = swap ? bitmap.Height : bitmap.Width;
        int h = swap ? bitmap.Width : bitmap.Height;

        var rotated = new SKBitmap(w, h, SKColorType.Bgra8888, SKAlphaType.Unpremul);
        using var canvas = new SKCanvas(rotated);
        switch (origin)
        {
            case SKEncodedOrigin.TopRight:
                canvas.Scale(-1, 1, w / 2f, h / 2f);
                break;
            case SKEncodedOrigin.BottomRight:
                canvas.RotateDegrees(180, w / 2f, h / 2f);
                break;
            case SKEncodedOrigin.BottomLeft:
                canvas.Scale(1, -1, w / 2f, h / 2f);
                break;
            case SKEncodedOrigin.LeftTop:
                canvas.Translate(w, 0);
                canvas.RotateDegrees(90);
                canvas.Scale(-1, 1, 0, bitmap.Height / 2f);
                break;
            case SKEncodedOrigin.RightTop:
                canvas.Translate(w, 0);
                canvas.RotateDegrees(90);
                break;
            case SKEncodedOrigin.RightBottom:
                canvas.Translate(0, h);
                canvas.RotateDegrees(270);
                canvas.Scale(-1, 1, 0, bitmap.Height / 2f);
                break;
            case SKEncodedOrigin.LeftBottom:
                canvas.Translate(0, h);
                canvas.RotateDegrees(270);
                break;
        }
        using var img = SKImage.FromBitmap(bitmap);
        canvas.DrawImage(img, new SKPoint(0, 0), new SKSamplingOptions(SKFilterMode.Linear));
        return rotated;
    }
}
