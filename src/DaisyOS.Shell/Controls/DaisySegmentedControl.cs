using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Data;
using Avalonia.Input;
using Avalonia.Layout;

namespace DaisyOS.Shell.Controls;

/// <summary>A mutually exclusive, keyboard-accessible segmented selector using DaisyOS surfaces.</summary>
public sealed class DaisySegmentedControl : UserControl
{
    public static readonly StyledProperty<string> LabelsProperty = AvaloniaProperty.Register<DaisySegmentedControl, string>(nameof(Labels), "");
    public static readonly StyledProperty<int> SelectedIndexProperty = AvaloniaProperty.Register<DaisySegmentedControl, int>(nameof(SelectedIndex), 0, defaultBindingMode: BindingMode.TwoWay);
    public string Labels { get => GetValue(LabelsProperty); set => SetValue(LabelsProperty, value); }
    public int SelectedIndex { get => GetValue(SelectedIndexProperty); set => SetValue(SelectedIndexProperty, value); }
    public event EventHandler? SelectionChanged;
    private readonly Grid _grid = new() { ColumnSpacing = 3 };
    private readonly List<ToggleButton> _buttons = [];
    public DaisySegmentedControl()
    {
        var surface = new Border { Padding = new Thickness(3), CornerRadius = new CornerRadius(12), Child = _grid };
        surface.Bind(Border.BackgroundProperty, this.GetResourceObservable("SurfaceSunkenBrush"));
        Content = surface;
        PropertyChanged += (_, e) =>
        {
            if (e.Property == LabelsProperty) Rebuild();
            else if (e.Property == SelectedIndexProperty) { UpdateSelection(); SelectionChanged?.Invoke(this, EventArgs.Empty); }
        };
        KeyDown += (_, e) =>
        {
            if (_buttons.Count == 0 || e.Key is not (Key.Left or Key.Right or Key.Home or Key.End)) return;
            var next = e.Key switch { Key.Home => 0, Key.End => _buttons.Count-1, Key.Left => Math.Max(0, SelectedIndex-1), _ => Math.Min(_buttons.Count-1, SelectedIndex+1) };
            SetCurrentValue(SelectedIndexProperty, next); _buttons[next].Focus(); e.Handled = true;
        };
    }
    private void Rebuild()
    {
        _grid.Children.Clear(); _buttons.Clear();
        var labels = Labels.Split('|', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        _grid.ColumnDefinitions = new ColumnDefinitions(string.Join(',', labels.Select(_ => "*")));
        for (int i = 0; i < labels.Length; i++)
        {
            int index = i;
            var button = new DaisySegmentButton
            {
                Content = labels[i], Height = 32, MinHeight = 32, MinWidth = 0, Transitions = new Avalonia.Animation.Transitions(), Padding = new Thickness(8,0),
                CornerRadius = new CornerRadius(9), HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Center
            };
            Avalonia.Automation.AutomationProperties.SetName(button, labels[i]);
            button.Click += (_, _) => { SetCurrentValue(SelectedIndexProperty, index); UpdateSelection(); };
            Grid.SetColumn(button,index); _grid.Children.Add(button); _buttons.Add(button);
        }
        UpdateSelection();
    }
    private void UpdateSelection()
    {
        if (_buttons.Count > 0 && (SelectedIndex < 0 || SelectedIndex >= _buttons.Count))
        {
            SetCurrentValue(SelectedIndexProperty, Math.Clamp(SelectedIndex, 0, _buttons.Count - 1));
            return;
        }
        for (int i = 0; i < _buttons.Count; i++)
        {
            var selected = i == SelectedIndex;
            _buttons[i].IsChecked = selected;

        }
    }
}

public sealed class DaisySegmentButton : ToggleButton
{
    protected override Type StyleKeyOverride => typeof(DaisySegmentButton);
}
