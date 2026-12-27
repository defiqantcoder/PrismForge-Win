using System.Globalization;
using PrismForge.Core.Models;
using SkiaSharp;

namespace PrismForge.Core.Pipeline;

public sealed record ExportResult(
    bool Success,
    string? OutputPath = null,
    long BytesWritten = 0,
    string? Error = null);

/// <summary>
/// Exports edited photos to JPEG, PNG, or WebP via SkiaSharp.
/// Re-encoding via raw pixel buffer strips all EXIF/GPS metadata automatically.
/// </summary>
public static class ExportManager
{
    public static string DefaultOutputFolder =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyPictures), "PrismForge");

    public static float EstimateFileSizeMb(PhotoMetadata metadata, ExportSettings settings)
    {
        float pixels = Math.Max(1L, (long)metadata.Width * metadata.Height);
        float qNorm = settings.Quality / 100f;
        float bytesPerPixel = settings.Format switch
        {
            ExportFormat.Png => 1.65f,
            ExportFormat.Jpeg => 0.08f + (qNorm * qNorm) * 0.36f,
            ExportFormat.WebP => 0.05f + (qNorm * qNorm) * 0.24f,
            _ => 0.25f
        };
        return Math.Max(0.2f, (pixels * bytesPerPixel) / (1024f * 1024f));
    }

    public static string FormatEstimatedSize(float mb) =>
        $"~{mb.ToString("0.0", CultureInfo.InvariantCulture)} MB";

    public static async Task<ExportResult> SaveToDiskAsync(
        PixelBuffer buffer,
        PhotoMetadata metadata,
        ExportSettings settings,
        string? explicitOutputPath = null)
    {
        return await Task.Run(() =>
        {
            try
            {
                string folder = string.IsNullOrWhiteSpace(settings.OutputFolder)
                    ? DefaultOutputFolder
                    : settings.OutputFolder;
                string baseName = Path.GetFileNameWithoutExtension(metadata.FileName);
                if (string.IsNullOrWhiteSpace(baseName)) baseName = "prismforge_export";

                string outputPath = explicitOutputPath
                    ?? Path.Combine(folder, $"{baseName}_prismforge.{settings.Format.Extension()}");

                string? outDir = Path.GetDirectoryName(outputPath);
                if (!string.IsNullOrEmpty(outDir)) Directory.CreateDirectory(outDir);

                var skFormat = settings.Format switch
                {
                    ExportFormat.Png => SKEncodedImageFormat.Png,
                    ExportFormat.WebP => SKEncodedImageFormat.Webp,
                    _ => SKEncodedImageFormat.Jpeg
                };

                byte[] bytes = buffer.Encode(skFormat, settings.Quality);
                string tmp = outputPath + ".tmp";
                File.WriteAllBytes(tmp, bytes);
                File.Move(tmp, outputPath, overwrite: true);

                return new ExportResult(true, outputPath, bytes.LongLength);
            }
            catch (Exception ex)
            {
                return new ExportResult(false, Error: ex.Message);
            }
        }).ConfigureAwait(false);
    }
}
