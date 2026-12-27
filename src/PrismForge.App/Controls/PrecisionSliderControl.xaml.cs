using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;

namespace PrismForge.App.Controls;

public partial class PrecisionSliderControl : UserControl
{
    public static readonly DependencyProperty LabelProperty =
        DependencyProperty.Register(nameof(Label), typeof(string), typeof(PrecisionSliderControl),
            new PropertyMetadata("", (d, e) => ((PrecisionSliderControl)d).LabelText.Text = (string)e.NewValue));

    public static readonly DependencyProperty ValueDisplayProperty =
        DependencyProperty.Register(nameof(ValueDisplay), typeof(string), typeof(PrecisionSliderControl),
            new PropertyMetadata("0", (d, e) => ((PrecisionSliderControl)d).ValueText.Text = (string)e.NewValue));

    public static readonly DependencyProperty ValueProperty =
        DependencyProperty.Register(nameof(Value), typeof(double), typeof(PrecisionSliderControl),
            new FrameworkPropertyMetadata(0.0, FrameworkPropertyMetadataOptions.BindsTwoWayByDefault, OnValuePropertyChanged));

    public static readonly DependencyProperty MinimumProperty =
        DependencyProperty.Register(nameof(Minimum), typeof(double), typeof(PrecisionSliderControl),
            new PropertyMetadata(0.0, (d, e) => ((PrecisionSliderControl)d).InnerSlider.Minimum = (double)e.NewValue));

    public static readonly DependencyProperty MaximumProperty =
        DependencyProperty.Register(nameof(Maximum), typeof(double), typeof(PrecisionSliderControl),
            new PropertyMetadata(100.0, (d, e) => ((PrecisionSliderControl)d).InnerSlider.Maximum = (double)e.NewValue));

    public static readonly DependencyProperty DefaultValueProperty =
        DependencyProperty.Register(nameof(DefaultValue), typeof(double), typeof(PrecisionSliderControl),
            new PropertyMetadata(0.0));

    public static readonly DependencyProperty IsBipolarProperty =
        DependencyProperty.Register(nameof(IsBipolar), typeof(bool), typeof(PrecisionSliderControl),
            new PropertyMetadata(false, (d, e) =>
                ((PrecisionSliderControl)d).MidpointTick.Visibility = (bool)e.NewValue ? Visibility.Visible : Visibility.Collapsed));

    public string Label { get => (string)GetValue(LabelProperty); set => SetValue(LabelProperty, value); }
    public string ValueDisplay { get => (string)GetValue(ValueDisplayProperty); set => SetValue(ValueDisplayProperty, value); }
    public double Value { get => (double)GetValue(ValueProperty); set => SetValue(ValueProperty, value); }
    public double Minimum { get => (double)GetValue(MinimumProperty); set => SetValue(MinimumProperty, value); }
    public double Maximum { get => (double)GetValue(MaximumProperty); set => SetValue(MaximumProperty, value); }
    public double DefaultValue { get => (double)GetValue(DefaultValueProperty); set => SetValue(DefaultValueProperty, value); }
    public bool IsBipolar { get => (bool)GetValue(IsBipolarProperty); set => SetValue(IsBipolarProperty, value); }

    public event EventHandler? DragStarted;
    public event EventHandler? DragCompleted;

    private bool _syncing;

    public PrecisionSliderControl()
    {
        InitializeComponent();
        InnerSlider.Minimum = Minimum;
        InnerSlider.Maximum = Maximum;
        InnerSlider.Value = Value;
    }

    private static void OnValuePropertyChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        var ctrl = (PrecisionSliderControl)d;
        if (ctrl._syncing) return;
        ctrl._syncing = true;
        ctrl.InnerSlider.Value = (double)e.NewValue;
        ctrl._syncing = false;
    }

    private void OnSliderValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_syncing) return;
        _syncing = true;
        Value = e.NewValue;
        _syncing = false;
    }

    private void OnSliderDragStarted(object sender, DragStartedEventArgs e) =>
        DragStarted?.Invoke(this, EventArgs.Empty);

    private void OnSliderDragCompleted(object sender, DragCompletedEventArgs e) =>
        DragCompleted?.Invoke(this, EventArgs.Empty);

    private void OnTrackDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (e.ClickCount == 2)
        {
            DragStarted?.Invoke(this, EventArgs.Empty);
            Value = DefaultValue;
            DragCompleted?.Invoke(this, EventArgs.Empty);
            e.Handled = true;
        }
    }
}
