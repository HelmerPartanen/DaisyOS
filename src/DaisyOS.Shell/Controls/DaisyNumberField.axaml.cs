using System.Globalization;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Data;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;

namespace DaisyOS.Shell.Controls;

/// <summary>Compact, culture-aware numeric entry. Draft text is committed on Enter or blur, never on scroll.</summary>
public partial class DaisyNumberField : UserControl
{
    public static readonly StyledProperty<decimal?> ValueProperty = AvaloniaProperty.Register<DaisyNumberField, decimal?>(nameof(Value), 0m, defaultBindingMode: BindingMode.TwoWay);
    public static readonly StyledProperty<decimal> MinimumProperty = AvaloniaProperty.Register<DaisyNumberField, decimal>(nameof(Minimum), 0);
    public static readonly StyledProperty<decimal> MaximumProperty = AvaloniaProperty.Register<DaisyNumberField, decimal>(nameof(Maximum), 100);
    public static readonly StyledProperty<decimal> IncrementProperty = AvaloniaProperty.Register<DaisyNumberField, decimal>(nameof(Increment), 1);
    public static readonly StyledProperty<string> FormatStringProperty = AvaloniaProperty.Register<DaisyNumberField, string>(nameof(FormatString), "0.##");
    public static readonly StyledProperty<string> UnitProperty = AvaloniaProperty.Register<DaisyNumberField, string>(nameof(Unit), "");
    public static readonly StyledProperty<bool> IsCompactProperty = AvaloniaProperty.Register<DaisyNumberField, bool>(nameof(IsCompact));
    public bool IsCompact { get => GetValue(IsCompactProperty); set => SetValue(IsCompactProperty, value); }
    public static readonly StyledProperty<bool> ShowSteppersProperty = AvaloniaProperty.Register<DaisyNumberField, bool>(nameof(ShowSteppers), true);
    public decimal? Value { get => GetValue(ValueProperty); set => SetValue(ValueProperty, value); }
    public decimal Minimum { get => GetValue(MinimumProperty); set => SetValue(MinimumProperty, value); }
    public decimal Maximum { get => GetValue(MaximumProperty); set => SetValue(MaximumProperty, value); }
    public decimal Increment { get => GetValue(IncrementProperty); set => SetValue(IncrementProperty, value); }
    public string FormatString { get => GetValue(FormatStringProperty); set => SetValue(FormatStringProperty, value); }
    public string Unit { get => GetValue(UnitProperty); set => SetValue(UnitProperty, value); }
    public bool ShowSteppers { get => GetValue(ShowSteppersProperty); set => SetValue(ShowSteppersProperty, value); }
    public event EventHandler<NumericUpDownValueChangedEventArgs>? ValueChanged;
    public event EventHandler? Committed;
    private bool _syncing, _dirty, _focused;
    public bool HasError { get; private set; }

    public DaisyNumberField()
    {
        InitializeComponent();
        Entry.PropertyChanged += (_, e) =>
        {
            if (e.Property == TextBox.TextProperty && !_syncing)
            {
                _dirty = Entry.Text != FormattedValue();
                if (HasError) SetError(false);
                UpdateButtons();
            }
        };
        PropertyChanged += (_, e) =>
        {
            if (e.Property == ValueProperty)
            {
                SyncText();
                ValueChanged?.Invoke(this, new NumericUpDownValueChangedEventArgs(null, e.OldValue as decimal?, Value));
            }
            else if (e.Property == FormatStringProperty) SyncText();
            else if (e.Property == UnitProperty || e.Property == ShowSteppersProperty || e.Property == IsCompactProperty) UpdateChrome();
            else if (e.Property == MinimumProperty || e.Property == MaximumProperty) UpdateButtons();
        };
        SyncText(); UpdateChrome();
    }

    private void UpdateChrome()
    {
        Entry.Height = IsCompact ? 24 : 32;
        Surface.Padding = IsCompact ? new Thickness(0,0,3,0) : new Thickness(0,2,3,2);
        UnitLabel.Text = Unit; UnitLabel.IsVisible = !string.IsNullOrEmpty(Unit);
        Steps.IsVisible = ShowSteppers; UpdateButtons();
    }
    private void UpdateButtons()
    {
        var current = TryRead(out var draft) ? draft : Value ?? Minimum;
        Decrease.IsEnabled = current > Minimum;
        Increase.IsEnabled = current < Maximum;
        var name = AutomationProperties.GetName(this) ?? "Value";
        AutomationProperties.SetName(Entry, name);
        AutomationProperties.SetName(Decrease, "Decrease " + name.ToLowerInvariant());
        AutomationProperties.SetName(Increase, "Increase " + name.ToLowerInvariant());
        ToolTip.SetTip(Decrease, "Decrease"); ToolTip.SetTip(Increase, "Increase");
    }
    private string FormattedValue() => Value?.ToString(FormatString, CultureInfo.CurrentCulture) ?? "";
    private void SyncText()
    {
        _syncing = true;
        Entry.Text = FormattedValue();
        _dirty = false; SetError(false); UpdateButtons();
        _syncing = false;
    }
    private bool TryRead(out decimal number)
    {
        const NumberStyles style = NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint | NumberStyles.AllowLeadingWhite | NumberStyles.AllowTrailingWhite;
        return (decimal.TryParse(Entry.Text, style, CultureInfo.CurrentCulture, out number) ||
            decimal.TryParse(Entry.Text, style, CultureInfo.InvariantCulture, out number)) && number >= Minimum && number <= Maximum;
    }
    public bool Commit()
    {
        if (Entry.Text == FormattedValue()) { _dirty = false; return !HasError; }
        if (!TryRead(out var number)) { SetError(true); return false; }
        if (FormatString is "0" or "+0;-0;0") number = Math.Round(number, 0, MidpointRounding.AwayFromZero);
        SetCurrentValue(ValueProperty, number);
        SyncText(); Committed?.Invoke(this, EventArgs.Empty);
        return true;
    }
    public void Revert() => SyncText();
    public void FocusInput() { Entry.Focus(); Entry.SelectAll(); }
    private void SetError(bool error)
    {
        HasError = error;
        Surface.Bind(Border.BorderBrushProperty, this.GetResourceObservable(error ? "ActionDangerBrush" : _focused ? "FocusRingBrush" : "StrokeDefaultBrush"));
        ToolTip.SetTip(Entry, error ? $"Enter a number from {Minimum} to {Maximum}." : null);
    }
    private void Step(int direction)
    {
        var start = _dirty && TryRead(out var parsed) ? parsed : Value ?? Minimum;
        SetCurrentValue(ValueProperty, Math.Clamp(start + direction * Math.Max(.0001m, Increment), Minimum, Maximum));
        SyncText(); Committed?.Invoke(this, EventArgs.Empty);
    }
    private void OnDecrease(object? s, RoutedEventArgs e) => Step(-1);
    private void OnIncrease(object? s, RoutedEventArgs e) => Step(1);
    private void OnEntryFocused(object? s, FocusChangedEventArgs e) { _focused = true; SetError(HasError); if (e.NavigationMethod is NavigationMethod.Tab) Entry.SelectAll(); }
    private void OnEntryLostFocus(object? s, RoutedEventArgs e) { _focused = false; Commit(); SetError(HasError); }
    private void OnEntryKeyDown(object? s, KeyEventArgs e)
    {
        if (e.Key == Key.Enter) { if (Commit()) Entry.SelectAll(); e.Handled = true; }
        else if (e.Key == Key.Escape) { SyncText(); e.Handled = true; }
        else if (e.Key is Key.Up or Key.Down) { Step(e.Key == Key.Up ? 1 : -1); e.Handled = true; }
    }
}
