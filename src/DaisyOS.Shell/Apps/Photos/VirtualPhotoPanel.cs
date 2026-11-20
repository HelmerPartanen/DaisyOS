using Avalonia;
using Avalonia.Controls;
namespace DaisyOS.Shell.Apps.Photos;

/// <summary>Continuous, pixel-scrolling photo grid. Only viewport rows and a small overscan are realized.</summary>
internal sealed class VirtualPhotoPanel : Panel
{
    private IReadOnlyList<string> _items = Array.Empty<string>();
    private readonly Dictionary<int, PhotoTile> _realized = [];
    private double _contentTop = 8;
    private double _offset, _viewportHeight = 700, _width = 900, _requested = 110, _cell = 110, _stride = 122;
    private int _columns = 1;
    private const double Gap = 8, Top = 8;
    public Func<string, double, PhotoTile>? CreateTile { get; set; }
    public event Action<double>? OffsetAdjustmentRequested;
    public int ItemCount => _items.Count;
    public double CellWidth => _cell;
    public int FirstVisibleIndex => Math.Clamp((int)Math.Floor(Math.Max(0, _offset - _contentTop) / _stride) * _columns, 0, Math.Max(0, _items.Count - 1));
    public IEnumerable<PhotoTile> RealizedTiles => _realized.Values;
    public double RequestedSize
    {
        get => _requested;
        set { if (Math.Abs(value - _requested) < .01) return; _requested = value; InvalidateMeasure(); }
    }
    public void SetViewport(Vector offset, Size viewport)
    {
        if (Math.Abs(offset.Y - _offset) < .1 && Math.Abs(viewport.Height - _viewportHeight) < .1) return;
        _offset = offset.Y; _viewportHeight = Math.Max(1, viewport.Height); InvalidateMeasure();
    }
    public double OffsetForIndex(int index) => _contentTop + Math.Max(0, index) / _columns * _stride;
    public void SetItems(IReadOnlyList<string> items)
    {
        if (_items.Count == items.Count && _items.SequenceEqual(items)) return;
        _items = items;
        foreach (var tile in _realized.Values) { tile.ReleasePreview(); Children.Remove(tile); }
        _realized.Clear(); InvalidateMeasure();
    }
    public void RefreshPreviews() { foreach (var tile in _realized.Values) tile.RefreshPreview(); }
    private void Geometry(double width)
    {
        var anchor = FirstVisibleIndex;
        var inset = _offset - OffsetForIndex(anchor);
        var previousCell = _cell; var previousColumns = _columns;
        _width = Math.Max(1, width);
        _columns = Math.Max(1, (int)Math.Floor((_width + Gap) / (_requested + Gap)));
        _cell = (_width - Gap * (_columns - 1)) / _columns;
        _stride = PhotoTile.HeightForSize(_cell) + Gap;
        if (Math.Abs(previousCell - _cell) > .1 || previousColumns != _columns)
            OffsetAdjustmentRequested?.Invoke(Math.Max(0, OffsetForIndex(anchor) + inset));
    }
    protected override Size MeasureOverride(Size availableSize)
    {
        Geometry(double.IsFinite(availableSize.Width) ? availableSize.Width : _width);
        var rows = (int)Math.Ceiling((double)_items.Count / _columns);
        _contentTop = Math.Max(Top, _viewportHeight - (rows * _stride - Gap) - Top);
        int firstRow = Math.Max(0, (int)Math.Floor((_offset - _contentTop) / _stride) - 2);
        int lastRow = Math.Max(firstRow, (int)Math.Ceiling((_offset + _viewportHeight) / _stride) + 2);
        int first = firstRow * _columns, last = Math.Min(_items.Count, (lastRow + 1) * _columns);
        foreach (var pair in _realized.ToArray())
            if ((pair.Key < first || pair.Key >= last) && pair.Value.ContextMenu?.IsOpen != true)
            { pair.Value.ReleasePreview(); Children.Remove(pair.Value); _realized.Remove(pair.Key); }
        if (CreateTile is not null)
            for (int i = first; i < last; i++)
                if (!_realized.ContainsKey(i)) { var tile = CreateTile(_items[i], _cell); _realized.Add(i, tile); Children.Add(tile); }
        foreach (var tile in _realized.Values) { tile.SetSize(_cell); tile.Measure(new Size(_cell, PhotoTile.HeightForSize(_cell))); }
        return new Size(_width, rows == 0 ? 0 : Math.Max(_viewportHeight, Top * 2 + rows * _stride - Gap));
    }
    protected override Size ArrangeOverride(Size finalSize)
    {
        foreach (var pair in _realized)
            pair.Value.Arrange(new Rect(pair.Key % _columns * (_cell + Gap), _contentTop + pair.Key / _columns * _stride, _cell, PhotoTile.HeightForSize(_cell)));
        return finalSize;
    }
    public void Clear()
    {
        foreach (var tile in _realized.Values) tile.ReleasePreview();
        _realized.Clear(); Children.Clear(); _items = Array.Empty<string>();
    }
}
