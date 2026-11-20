using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;

namespace DaisyOS.Shell.Controls;

/// <summary>A precision range editor with native slider interaction, exact number entry and one-gesture commits.</summary>
public sealed class DaisyAdjustmentSlider : Slider
{
    public static readonly StyledProperty<string> LabelProperty = AvaloniaProperty.Register<DaisyAdjustmentSlider, string>(nameof(Label), "Adjustment");
    public static readonly StyledProperty<string> UnitProperty = AvaloniaProperty.Register<DaisyAdjustmentSlider, string>(nameof(Unit), "");
    public static readonly StyledProperty<double> DisplayScaleProperty = AvaloniaProperty.Register<DaisyAdjustmentSlider, double>(nameof(DisplayScale), 100);
    public static readonly StyledProperty<double> DefaultValueProperty = AvaloniaProperty.Register<DaisyAdjustmentSlider, double>(nameof(DefaultValue), 0);
    public string Label { get => GetValue(LabelProperty); set => SetValue(LabelProperty, value); }
    public string Unit { get => GetValue(UnitProperty); set => SetValue(UnitProperty, value); }
    public double DisplayScale { get => GetValue(DisplayScaleProperty); set => SetValue(DisplayScaleProperty, value); }
    public double DefaultValue { get => GetValue(DefaultValueProperty); set => SetValue(DefaultValueProperty, value); }
    protected override Type StyleKeyOverride => typeof(DaisyAdjustmentSlider);
    private DaisyNumberField? _number;
    private Button? _reset;
    private bool _syncing;
    public event EventHandler? EditCompleted;
    public DaisyAdjustmentSlider()
    {
        PropertyChanged += (_, e) => { if (e.Property == ValueProperty || e.Property == MinimumProperty || e.Property == MaximumProperty || e.Property == DisplayScaleProperty || e.Property == UnitProperty) SyncNumber(); };
        AddHandler(PointerReleasedEvent, (_, _) => CompleteEdit(), RoutingStrategies.Bubble, handledEventsToo: true);
        AddHandler(PointerCaptureLostEvent, (_, _) => CompleteEdit(), RoutingStrategies.Bubble, handledEventsToo: true);
        AddHandler(KeyUpEvent, (_, e) => { if (e.Key is Key.Left or Key.Right or Key.Up or Key.Down or Key.Home or Key.End or Key.PageUp or Key.PageDown) CompleteEdit(); }, RoutingStrategies.Bubble, handledEventsToo: true);
        LostFocus += (_, _) => CompleteEdit();
    }
    protected override void OnApplyTemplate(TemplateAppliedEventArgs e)
    {
        if (_number is not null) { _number.ValueChanged -= OnNumberChanged; _number.Committed -= OnNumberCommitted; }
        if (_reset is not null) _reset.Click -= OnReset;
        base.OnApplyTemplate(e);
        _number = e.NameScope.Find<DaisyNumberField>("PART_Number");
        _reset = e.NameScope.Find<Button>("PART_Reset");
        if (_number is not null) { _number.ValueChanged += OnNumberChanged; _number.Committed += OnNumberCommitted; }
        if (_reset is not null) _reset.Click += OnReset;
        SyncNumber();
    }
    private void SyncNumber()
    {
        if (_number is null) return;
        _syncing = true;
        var scale = Math.Max(.0001, DisplayScale);
        _number.Minimum = (decimal)(Minimum * scale); _number.Maximum = (decimal)(Maximum * scale);
        _number.Increment = (decimal)(SmallChange * scale); _number.Unit = Unit;
        _number.FormatString = scale < 10 ? "+0.00;-0.00;0.00" : "+0;-0;0";
        _number.Value = (decimal)(Value * scale);
        Avalonia.Automation.AutomationProperties.SetName(_number, Label);
        if (_reset is not null) { _reset.IsEnabled = Math.Abs(Value - DefaultValue) > .00001; ToolTip.SetTip(_reset, "Reset " + Label.ToLowerInvariant()); }
        _syncing = false;
    }
    public void FocusInput() { this.BringIntoView(); _number?.FocusInput(); }
    public void CancelInput() => _number?.Revert();
    public bool CommitInput() => _number?.Commit() ?? true;
    private void OnNumberChanged(object? s, NumericUpDownValueChangedEventArgs e)
    {
        if (!_syncing && e.NewValue is { } value) SetCurrentValue(ValueProperty, Math.Clamp((double)value / Math.Max(.0001, DisplayScale), Minimum, Maximum));
    }
    private void OnNumberCommitted(object? s, EventArgs e) => CompleteEdit();
    private void OnReset(object? s, RoutedEventArgs e) { SetCurrentValue(ValueProperty, DefaultValue); CompleteEdit(); }
    private void CompleteEdit() => EditCompleted?.Invoke(this, EventArgs.Empty);
}

/// <summary>Range rail that fills outwards from a neutral point, including negative adjustments.</summary>
public sealed class DaisyRangeRail : Control
{
    public static readonly StyledProperty<double> MinimumProperty = AvaloniaProperty.Register<DaisyRangeRail, double>(nameof(Minimum), -1);
    public static readonly StyledProperty<double> MaximumProperty = AvaloniaProperty.Register<DaisyRangeRail, double>(nameof(Maximum), 1);
    public static readonly StyledProperty<double> ValueProperty = AvaloniaProperty.Register<DaisyRangeRail, double>(nameof(Value));
    public static readonly StyledProperty<IBrush?> FillProperty = AvaloniaProperty.Register<DaisyRangeRail, IBrush?>(nameof(Fill));
    public static readonly StyledProperty<IBrush?> TrackBrushProperty = AvaloniaProperty.Register<DaisyRangeRail, IBrush?>(nameof(TrackBrush));
    public static readonly StyledProperty<IBrush?> NeutralBrushProperty = AvaloniaProperty.Register<DaisyRangeRail, IBrush?>(nameof(NeutralBrush));
    public double Minimum { get => GetValue(MinimumProperty); set => SetValue(MinimumProperty, value); }
    public double Maximum { get => GetValue(MaximumProperty); set => SetValue(MaximumProperty, value); }
    public double Value { get => GetValue(ValueProperty); set => SetValue(ValueProperty, value); }
    public IBrush? Fill { get => GetValue(FillProperty); set => SetValue(FillProperty, value); }
    public IBrush? TrackBrush { get => GetValue(TrackBrushProperty); set => SetValue(TrackBrushProperty, value); }
    public IBrush? NeutralBrush { get => GetValue(NeutralBrushProperty); set => SetValue(NeutralBrushProperty, value); }
    static DaisyRangeRail() => AffectsRender<DaisyRangeRail>(MinimumProperty, MaximumProperty, ValueProperty, FillProperty, TrackBrushProperty, NeutralBrushProperty);
    public override void Render(DrawingContext context)
    {
        var width = Bounds.Width; var y = Bounds.Height / 2;
        var range = Math.Max(.00001, Maximum - Minimum);
        var neutral = Math.Clamp(-Minimum / range, 0, 1) * width;
        var value = Math.Clamp((Value - Minimum) / range, 0, 1) * width;
        context.DrawRectangle(TrackBrush, null, new Rect(0, y - 2, width, 4), 2, 2);
        context.DrawRectangle(Fill, null, new Rect(Math.Min(neutral, value), y - 2, Math.Abs(value - neutral), 4), 2, 2);
        if (NeutralBrush is not null) context.DrawLine(new Pen(NeutralBrush, 1), new Point(neutral, y-5), new Point(neutral, y+5));
    }
}
