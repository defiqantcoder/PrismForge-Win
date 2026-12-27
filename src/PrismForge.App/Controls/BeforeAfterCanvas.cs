using System.Globalization;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using PrismForge.Core.Models;

namespace PrismForge.App.Controls;

/// <summary>
/// Interactive native WPF Before/After split canvas with draggable divider,
/// mouse-wheel zoom, double-click reset, BEFORE/AFTER pills, and live RGB + Luminance histogram overlay.
/// </summary>
public sealed class BeforeAfterCanvas : FrameworkElement
{
    public static readonly DependencyProperty BeforeImageProperty =
        DependencyProperty.Register(nameof(BeforeImage), typeof(ImageSource), typeof(BeforeAfterCanvas),
            new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty AfterImageProperty =
        DependencyProperty.Register(nameof(AfterImage), typeof(ImageSource), typeof(BeforeAfterCanvas),
            new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty HistogramProperty =
        DependencyProperty.Register(nameof(Histogram), typeof(HistogramData), typeof(BeforeAfterCanvas),
            new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty ShowSplitProperty =
        DependencyProperty.Register(nameof(ShowSplit), typeof(bool), typeof(BeforeAfterCanvas),
            new FrameworkPropertyMetadata(true, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty ShowHistogramProperty =
        DependencyProperty.Register(nameof(ShowHistogram), typeof(bool), typeof(BeforeAfterCanvas),
            new FrameworkPropertyMetadata(true, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty SplitPositionProperty =
        DependencyProperty.Register(nameof(SplitPosition), typeof(double), typeof(BeforeAfterCanvas),
            new FrameworkPropertyMetadata(0.5, FrameworkPropertyMetadataOptions.AffectsRender | FrameworkPropertyMetadataOptions.BindsTwoWayByDefault));

    public static readonly DependencyProperty ZoomToDetailProperty =
        DependencyProperty.Register(nameof(ZoomToDetail), typeof(bool), typeof(BeforeAfterCanvas),
            new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.AffectsRender));

    public ImageSource? BeforeImage { get => (ImageSource?)GetValue(BeforeImageProperty); set => SetValue(BeforeImageProperty, value); }
    public ImageSource? AfterImage { get => (ImageSource?)GetValue(AfterImageProperty); set => SetValue(AfterImageProperty, value); }
    public HistogramData? Histogram { get => (HistogramData?)GetValue(HistogramProperty); set => SetValue(HistogramProperty, value); }
    public bool ShowSplit { get => (bool)GetValue(ShowSplitProperty); set => SetValue(ShowSplitProperty, value); }
    public bool ShowHistogram { get => (bool)GetValue(ShowHistogramProperty); set => SetValue(ShowHistogramProperty, value); }
    public double SplitPosition { get => (double)GetValue(SplitPositionProperty); set => SetValue(SplitPositionProperty, value); }
    public bool ZoomToDetail { get => (bool)GetValue(ZoomToDetailProperty); set => SetValue(ZoomToDetailProperty, value); }

    private bool _isDraggingSplit;
    private bool _isPanning;
    private Point _lastPanPoint;
    private double _zoom = 1.0;
    private Vector _panOffset = new(0, 0);
    private Rect _lastImageRect = Rect.Empty;

    private static readonly SolidColorBrush BgBrush = Freeze(new SolidColorBrush(Color.FromRgb(12, 14, 22)));
    private static readonly SolidColorBrush PillBg = Freeze(new SolidColorBrush(Color.FromArgb(196, 13, 14, 18)));
    private static readonly Pen PillBorder = Freeze(new Pen(new SolidColorBrush(Color.FromArgb(140, 45, 49, 62)), 1));
    private static readonly SolidColorBrush PillText = Freeze(new SolidColorBrush(Color.FromRgb(225, 225, 237)));
    private static readonly Pen DividerPen = Freeze(new Pen(Brushes.White, 1.5));
    private static readonly Pen HandleBorder = Freeze(new Pen(new SolidColorBrush(Color.FromRgb(124, 58, 237)), 1.5));
    private static readonly SolidColorBrush HandleFill = Freeze(new SolidColorBrush(Color.FromArgb(235, 20, 22, 31)));
    private static readonly Typeface PillTypeface = new(new FontFamily("Segoe UI Variable Text, Segoe UI"), FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal);

    public BeforeAfterCanvas()
    {
        ClipToBounds = true;
        Focusable = true;
    }

    protected override void OnRender(DrawingContext dc)
    {
        double w = ActualWidth;
        double h = ActualHeight;
        if (w <= 0 || h <= 0) return;

        var bounds = new Rect(0, 0, w, h);
        dc.DrawRoundedRectangle(BgBrush, null, bounds, 16, 16);

        var source = AfterImage ?? BeforeImage;
        if (source is null) return;

        double srcW = source.Width;
        double srcH = source.Height;
        if (srcW <= 0 || srcH <= 0) return;

        double effectiveZoom = ZoomToDetail ? 2.6 : _zoom;
        double fitScale = Math.Min(w / srcW, h / srcH);
        double drawW = srcW * fitScale * effectiveZoom;
        double drawH = srcH * fitScale * effectiveZoom;

        double left = (w - drawW) / 2.0 + (ZoomToDetail ? 0 : _panOffset.X);
        double top = (h - drawH) / 2.0 + (ZoomToDetail ? 0 : _panOffset.Y);
        var imgRect = new Rect(left, top, drawW, drawH);
        _lastImageRect = imgRect;

        // Rounded clip for the entire canvas
        dc.PushClip(new RectangleGeometry(bounds, 16, 16));

        double splitX = ShowSplit
            ? Math.Clamp(imgRect.Left + imgRect.Width * Math.Clamp(SplitPosition, 0.0, 1.0), 0, w)
            : 0;

        if (ShowSplit && BeforeImage is not null && AfterImage is not null)
        {
            // Left: BEFORE
            dc.PushClip(new RectangleGeometry(new Rect(0, 0, splitX, h)));
            dc.DrawImage(BeforeImage, imgRect);
            dc.Pop();

            // Right: AFTER
            dc.PushClip(new RectangleGeometry(new Rect(splitX, 0, w - splitX, h)));
            dc.DrawImage(AfterImage, imgRect);
            dc.Pop();

            // Divider line + handle
            dc.DrawLine(DividerPen, new Point(splitX, Math.Max(0, imgRect.Top)), new Point(splitX, Math.Min(h, imgRect.Bottom)));
            var handleCenter = new Point(splitX, Math.Clamp(imgRect.Top + imgRect.Height / 2.0, 24, h - 24));
            dc.DrawEllipse(HandleFill, HandleBorder, handleCenter, 13, 13);

            // Tiny left/right chevrons inside handle
            var arrowPen = new Pen(PillText, 1.5);
            dc.DrawLine(arrowPen, new Point(handleCenter.X - 3, handleCenter.Y - 4), new Point(handleCenter.X - 6, handleCenter.Y));
            dc.DrawLine(arrowPen, new Point(handleCenter.X - 6, handleCenter.Y), new Point(handleCenter.X - 3, handleCenter.Y + 4));
            dc.DrawLine(arrowPen, new Point(handleCenter.X + 3, handleCenter.Y - 4), new Point(handleCenter.X + 6, handleCenter.Y));
            dc.DrawLine(arrowPen, new Point(handleCenter.X + 6, handleCenter.Y), new Point(handleCenter.X + 3, handleCenter.Y + 4));

            DrawPill(dc, "BEFORE", new Point(14, 14));
            DrawPill(dc, "AFTER", new Point(Math.Max(90, splitX + 12), 14));
        }
        else
        {
            dc.DrawImage(source, imgRect);
        }

        // Histogram overlay (top-right)
        if (ShowHistogram && Histogram is not null && w > 220 && h > 160)
        {
            DrawHistogramOverlay(dc, Histogram, new Rect(w - 144, 14, 130, 54));
        }

        // Zoom indicator pill when zoomed in
        if (!ZoomToDetail && _zoom > 1.05)
        {
            DrawPill(dc, $"{_zoom:0.0}×  (double-click reset)", new Point(14, h - 38));
        }

        dc.Pop();
    }

    private void DrawPill(DrawingContext dc, string text, Point origin)
    {
        double dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        var ft = new FormattedText(text, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, PillTypeface, 10.5, PillText, dpi);
        var rect = new Rect(origin.X, origin.Y, ft.Width + 16, ft.Height + 8);
        dc.DrawRoundedRectangle(PillBg, PillBorder, rect, 6, 6);
        dc.DrawText(ft, new Point(origin.X + 8, origin.Y + 4));
    }

    private static void DrawHistogramOverlay(DrawingContext dc, HistogramData hist, Rect rect)
    {
        dc.DrawRoundedRectangle(PillBg, PillBorder, rect, 8, 8);
        var inner = new Rect(rect.X + 6, rect.Y + 6, rect.Width - 12, rect.Height - 12);

        DrawCurve(dc, hist.Red, inner, Color.FromArgb(145, 232, 121, 137), Color.FromArgb(45, 232, 121, 137));
        DrawCurve(dc, hist.Green, inner, Color.FromArgb(145, 110, 231, 183), Color.FromArgb(45, 110, 231, 183));
        DrawCurve(dc, hist.Blue, inner, Color.FromArgb(145, 129, 140, 248), Color.FromArgb(45, 129, 140, 248));
        DrawCurve(dc, hist.Luma, inner, Color.FromArgb(200, 225, 225, 237), null);
    }

    private static void DrawCurve(DrawingContext dc, float[] values, Rect inner, Color stroke, Color? fill)
    {
        if (values.Length < 2) return;
        var geo = new StreamGeometry();
        using (var ctx = geo.Open())
        {
            ctx.BeginFigure(new Point(inner.Left, inner.Bottom), fill.HasValue, false);
            for (int i = 0; i < values.Length; i++)
            {
                double x = inner.Left + (i / (double)(values.Length - 1)) * inner.Width;
                double y = inner.Bottom - Math.Clamp(values[i], 0f, 1f) * inner.Height;
                ctx.LineTo(new Point(x, y), true, true);
            }
            if (fill.HasValue)
            {
                ctx.LineTo(new Point(inner.Right, inner.Bottom), false, false);
                ctx.LineTo(new Point(inner.Left, inner.Bottom), false, false);
            }
        }
        geo.Freeze();

        Brush? fillBrush = fill.HasValue ? Freeze(new SolidColorBrush(fill.Value)) : null;
        var pen = Freeze(new Pen(new SolidColorBrush(stroke), 1.2));
        dc.DrawGeometry(fillBrush, pen, geo);
    }

    protected override void OnMouseDown(MouseButtonEventArgs e)
    {
        base.OnMouseDown(e);
        if (e.ClickCount == 2)
        {
            _zoom = 1.0;
            _panOffset = new Vector(0, 0);
            SplitPosition = 0.5;
            InvalidateVisual();
            return;
        }

        var pos = e.GetPosition(this);
        if (ShowSplit && !_lastImageRect.IsEmpty && e.ChangedButton == MouseButton.Left)
        {
            double splitX = _lastImageRect.Left + _lastImageRect.Width * SplitPosition;
            if (Math.Abs(pos.X - splitX) < 18 || _zoom <= 1.02)
            {
                _isDraggingSplit = true;
                UpdateSplitFromPoint(pos);
                CaptureMouse();
                return;
            }
        }

        if (!ZoomToDetail && _zoom > 1.02 && (e.ChangedButton == MouseButton.Left || e.ChangedButton == MouseButton.Middle))
        {
            _isPanning = true;
            _lastPanPoint = pos;
            CaptureMouse();
        }
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        var pos = e.GetPosition(this);

        if (_isDraggingSplit)
        {
            UpdateSplitFromPoint(pos);
            return;
        }

        if (_isPanning)
        {
            _panOffset += pos - _lastPanPoint;
            _lastPanPoint = pos;
            InvalidateVisual();
            return;
        }

        if (ShowSplit && !_lastImageRect.IsEmpty)
        {
            double splitX = _lastImageRect.Left + _lastImageRect.Width * SplitPosition;
            Cursor = Math.Abs(pos.X - splitX) < 14 ? Cursors.SizeWE : (_zoom > 1.02 ? Cursors.Hand : Cursors.Arrow);
        }
        else
        {
            Cursor = Cursors.Arrow;
        }
    }

    protected override void OnMouseUp(MouseButtonEventArgs e)
    {
        base.OnMouseUp(e);
        if (_isDraggingSplit || _isPanning)
        {
            _isDraggingSplit = false;
            _isPanning = false;
            ReleaseMouseCapture();
        }
    }

    protected override void OnMouseWheel(MouseWheelEventArgs e)
    {
        base.OnMouseWheel(e);
        if (ZoomToDetail) return;
        double delta = e.Delta > 0 ? 1.18 : 1.0 / 1.18;
        _zoom = Math.Clamp(_zoom * delta, 1.0, 5.0);
        if (_zoom <= 1.01) _panOffset = new Vector(0, 0);
        InvalidateVisual();
    }

    private void UpdateSplitFromPoint(Point p)
    {
        if (_lastImageRect.IsEmpty || _lastImageRect.Width <= 1) return;
        SplitPosition = Math.Clamp((p.X - _lastImageRect.Left) / _lastImageRect.Width, 0.0, 1.0);
    }

    private static T Freeze<T>(T freezable) where T : Freezable
    {
        freezable.Freeze();
        return freezable;
    }
}
