using PrismForge.Core.Models;

namespace PrismForge.Core.Pipeline;

public sealed record TileSpec(
    int Index,
    int Row,
    int Col,
    int Left,
    int Top,
    int Width,
    int Height)
{
    public int Right => Left + Width;
    public int Bottom => Top + Height;
}

/// <summary>
/// Memory-safe overlapping tile planner and stitcher for large photos (4000×3000+).
/// </summary>
public static class TileProcessor
{
    public const int DefaultTileSize = 512;
    public const int DefaultOverlap = 32;

    public static IReadOnlyList<TileSpec> ComputeTiles(
        int imageWidth,
        int imageHeight,
        int tileSize = DefaultTileSize,
        int overlap = DefaultOverlap)
    {
        if (imageWidth <= 0 || imageHeight <= 0)
            throw new ArgumentOutOfRangeException(nameof(imageWidth), "Image dimensions must be positive.");
        if (tileSize <= 0)
            throw new ArgumentOutOfRangeException(nameof(tileSize), "tileSize must be positive.");
        if (overlap < 0 || overlap >= tileSize)
            throw new ArgumentOutOfRangeException(nameof(overlap), "overlap must be in 0 until tileSize.");

        int stride = tileSize - overlap;
        var tiles = new List<TileSpec>();
        int row = 0, top = 0, index = 0;

        while (true)
        {
            int tileHeight = Math.Min(tileSize, imageHeight - top);
            int col = 0, left = 0;

            while (true)
            {
                int tileWidth = Math.Min(tileSize, imageWidth - left);
                tiles.Add(new TileSpec(index++, row, col, left, top, tileWidth, tileHeight));
                if (left + tileWidth >= imageWidth) break;
                left += stride;
                col++;
            }

            if (top + tileHeight >= imageHeight) break;
            top += stride;
            row++;
        }

        return tiles;
    }

    public static async Task<PixelBuffer> ProcessTiledAsync(
        PixelBuffer source,
        int scaleFactor,
        Func<PixelBuffer, TileSpec, Task<PixelBuffer>> transform,
        int tileSize = DefaultTileSize,
        int overlap = DefaultOverlap,
        Action<int, int>? onTileProgress = null,
        CancellationToken cancellationToken = default)
    {
        if (scaleFactor < 1)
            throw new ArgumentOutOfRangeException(nameof(scaleFactor), "scaleFactor must be >= 1.");

        var specs = ComputeTiles(source.Width, source.Height, tileSize, overlap);
        var output = new PixelBuffer(source.Width * scaleFactor, source.Height * scaleFactor);
        int trimHalf = (overlap * scaleFactor) / 2;

        for (int i = 0; i < specs.Count; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var spec = specs[i];
            var crop = source.Crop(spec.Left, spec.Top, spec.Width, spec.Height);
            var processed = await transform(crop, spec).ConfigureAwait(false);

            int expectedW = spec.Width * scaleFactor;
            int expectedH = spec.Height * scaleFactor;
            var normalized = (processed.Width != expectedW || processed.Height != expectedH)
                ? processed.ResizeBilinear(expectedW, expectedH)
                : processed;

            int cropLeft = spec.Left > 0 ? trimHalf : 0;
            int cropTop = spec.Top > 0 ? trimHalf : 0;
            int cropRightTrim = spec.Right < source.Width ? trimHalf : 0;
            int cropBottomTrim = spec.Bottom < source.Height ? trimHalf : 0;

            int drawW = Math.Max(1, normalized.Width - cropLeft - cropRightTrim);
            int drawH = Math.Max(1, normalized.Height - cropTop - cropBottomTrim);

            output.BlitFrom(
                normalized,
                srcX: cropLeft,
                srcY: cropTop,
                dstX: spec.Left * scaleFactor + cropLeft,
                dstY: spec.Top * scaleFactor + cropTop,
                copyW: drawW,
                copyH: drawH);

            onTileProgress?.Invoke(i + 1, specs.Count);
        }

        return output;
    }
}

public interface IColorEnhancer
{
    string Id { get; }
    PixelBuffer Enhance(PixelBuffer source, EditParams parameters);
}

public interface ITiledUpscaler
{
    UpscaleEngine Engine { get; }
    Task<PixelBuffer> UpscaleTileAsync(PixelBuffer tile, CancellationToken cancellationToken = default);
}
