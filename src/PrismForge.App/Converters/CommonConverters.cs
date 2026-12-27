using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Data;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using PrismForge.Core.Pipeline;

namespace PrismForge.App.Converters;

public sealed class InverseBoolConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) =>
        !(value is bool b && b);

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
        !(value is bool b && b);
}

public sealed class BoolToVisibilityConverter : IValueConverter
{
    public bool Invert { get; set; }

    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        bool flag = value is bool b && b;
        if (Invert) flag = !flag;
        return flag ? Visibility.Visible : Visibility.Collapsed;
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
        value is Visibility v && (Invert ? v != Visibility.Visible : v == Visibility.Visible);
}

public sealed class NullOrEmptyToVisibilityConverter : IValueConverter
{
    public bool Invert { get; set; }

    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        bool hasContent = value is string s ? !string.IsNullOrWhiteSpace(s) : value is not null;
        if (Invert) hasContent = !hasContent;
        return hasContent ? Visibility.Visible : Visibility.Collapsed;
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
        Binding.DoNothing;
}

public sealed class EqualityToVisibilityConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        if (value is null || parameter is null) return Visibility.Collapsed;
        return string.Equals(value.ToString(), parameter.ToString(), StringComparison.OrdinalIgnoreCase)
            ? Visibility.Visible
            : Visibility.Collapsed;
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
        Binding.DoNothing;
}

public static class BitmapHelper
{
    public static IImageDecoder Decoder { get; set; } = new WicRawImageDecoder();

    public static BitmapSource ToBitmapSource(PixelBuffer buffer)
    {
        var bmp = new WriteableBitmap(buffer.Width, buffer.Height, 96, 96, PixelFormats.Bgra32, null);
        bmp.WritePixels(
            new Int32Rect(0, 0, buffer.Width, buffer.Height),
            buffer.Pixels,
            buffer.Width * 4,
            0);
        bmp.Freeze();
        return bmp;
    }

    public static PixelBuffer? LoadSampleResource(string resourceName, int maxEdgePx = 0)
    {
        var uri = new Uri($"pack://application:,,,/Assets/Samples/{resourceName}", UriKind.Absolute);
        var streamInfo = Application.GetResourceStream(uri);
        if (streamInfo?.Stream is null) return null;

        using var ms = new MemoryStream();
        streamInfo.Stream.CopyTo(ms);
        return PixelBuffer.DecodeFromBytes(ms.ToArray(), maxEdgePx);
    }

    public static BitmapSource? LoadThumbnailSource(string? sampleResourceName, string? filePath, int maxEdge = 320)
    {
        try
        {
            if (!string.IsNullOrWhiteSpace(sampleResourceName))
            {
                var buf = LoadSampleResource(sampleResourceName, maxEdge);
                return buf is null ? null : ToBitmapSource(buf);
            }

            if (!string.IsNullOrWhiteSpace(filePath) && File.Exists(filePath))
            {
                var buf = Decoder.DecodeFile(filePath, maxEdge);
                return buf is null ? null : ToBitmapSource(buf);
            }
        }
        catch { }
        return null;
    }
}
