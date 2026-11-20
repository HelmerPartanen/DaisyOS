using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Presenters;
using Avalonia.Media;
using Avalonia.Layout;
using Avalonia.VisualTree;

namespace DaisyOS.Shell.Controls;

/// <summary>
/// An anchored material card. On DaisyOS Wayland its native popup surface lets KWin blur
/// the application's pixels underneath, rather than the desktop behind the whole window.
/// </summary>
public sealed class DaisyFloatingMaterial : UserControl
{
    public static readonly StyledProperty<Control?> MaterialContentProperty =
        AvaloniaProperty.Register<DaisyFloatingMaterial, Control?>(nameof(MaterialContent));
    public Control? MaterialContent { get => GetValue(MaterialContentProperty); set => SetValue(MaterialContentProperty, value); }
    public Rect? NativeMaterialBounds
    {
        get
        {
            if (!IsNativeMaterial || TopLevel.GetTopLevel(_frame) is not { } root ||
                Avalonia.Wayland.WaylandPopup.GetConfiguredBounds(root) is not { } placement || _frame.TranslatePoint(default, root) is not { } inset) return null;
            return new Rect(placement.Position + new Vector(inset.X, inset.Y), _frame.Bounds.Size);
        }
    }
    public Rect? NativePlacementBounds => _popup?.PlacementRect;
    public bool IsNativeMaterial => _popup is { IsOpen: true, IsUsingOverlayLayer: false };
    private readonly Grid _anchor = new();
    private readonly ContentPresenter _presenter = new() { HorizontalContentAlignment = HorizontalAlignment.Stretch, VerticalContentAlignment = VerticalAlignment.Stretch };
    private readonly Border _frame;
    private readonly Border _gutter;
    private readonly List<Visual> _ancestors = [];
    private Popup? _popup;
    private Window? _owner;
    private bool _native;
    private IDisposable? _materialBinding;
    private bool? _materialIsNative;

    public DaisyFloatingMaterial()
    {
        _frame = new Border { CornerRadius = new CornerRadius(999), BorderThickness = new Thickness(1), ClipToBounds = true, Child = _presenter };
        _frame.Bind(Border.BorderBrushProperty, this.GetResourceObservable("StrokeDefaultBrush"));
        _gutter = new Border { Margin = new Thickness(16), CornerRadius = new CornerRadius(999), BoxShadow = BoxShadows.Parse("0 3 12 0 #28000000") };
        Avalonia.Wayland.WaylandPopup.SetMaterialCornerRadius(_gutter, 999);
        _anchor.Children.Add(_frame);
        Content = _anchor;
        SetMaterial(false);
        PropertyChanged += (_, e) =>
        {
            if (e.Property == MaterialContentProperty) _presenter.Content = MaterialContent;
            if (e.Property == IsVisibleProperty || e.Property == BoundsProperty) UpdateMaterial();
        };
        LayoutUpdated += (_, _) => UpdateMaterial();
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        if (!_native && !_anchor.Children.Contains(_frame)) _anchor.Children.Add(_frame);
        SetMaterial(false);
        _owner = TopLevel.GetTopLevel(this) as Window;
        if (_owner is null) return;
        _owner.Opened += OwnerChanged;
        _owner.Activated += OwnerChanged;
        _owner.Deactivated += OwnerChanged;
        _owner.Closed += OwnerClosed;
        _owner.PropertyChanged += OwnerPropertyChanged;
        foreach (var ancestor in this.GetVisualAncestors())
        {
            _ancestors.Add(ancestor); ancestor.PropertyChanged += AncestorChanged;
        }
        UpdateMaterial();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        if (_owner is not null)
        {
            _owner.Opened -= OwnerChanged; _owner.Activated -= OwnerChanged;
            _owner.Deactivated -= OwnerChanged;
            _owner.Closed -= OwnerClosed; _owner.PropertyChanged -= OwnerPropertyChanged;
        }
        foreach (var ancestor in _ancestors) ancestor.PropertyChanged -= AncestorChanged;
        _ancestors.Clear();
        CloseNative(restoreInline: false);
        _materialBinding?.Dispose(); _materialBinding = null; _materialIsNative = null;
        _owner = null;
        base.OnDetachedFromVisualTree(e);
    }

    private void OwnerChanged(object? s, EventArgs e) => UpdateMaterial();
    private void OwnerClosed(object? s, EventArgs e) => CloseNative();
    private void AncestorChanged(object? s, AvaloniaPropertyChangedEventArgs e)
    {
        if (e.Property == IsVisibleProperty) UpdateMaterial();
    }
    private void OwnerPropertyChanged(object? s, AvaloniaPropertyChangedEventArgs e)
    {
        if (e.Property == Window.WindowStateProperty || e.Property == IsVisibleProperty) UpdateMaterial();
    }

    private void SetMaterial(bool native)
    {
        if (_materialIsNative == native && _materialBinding is not null) return;
        _materialBinding?.Dispose();
        _materialBinding = _frame.Bind(Border.BackgroundProperty,
            this.GetResourceObservable(native ? "ContextMenuBackgroundBrush" : "SurfaceBaseSolidBrush"));
        _materialIsNative = native;
    }

    private void UpdateMaterial()
    {
        if (_owner is null) return;
        // Use the actual backend, not WAYLAND_DISPLAY: headless/X11 may run in a Wayland session.
        var supportsNative = _owner.PlatformImpl?.GetType().Namespace?.StartsWith("Avalonia.Wayland", StringComparison.Ordinal) == true;
        if (!supportsNative) return;
        if (!_owner.IsActive) { CloseNative(); return; }
        var visible = _owner.IsVisible && _owner.WindowState != WindowState.Minimized && IsEffectivelyVisible && Bounds.Width > 0 && Bounds.Height > 0;
        if (!visible) { if (_popup is not null) _popup.IsOpen = false; return; }
        if (!_native)
        {
            _anchor.Children.Remove(_frame);
            // Anchor in owner coordinates: local control bounds can stay unchanged
            // while ancestor layout moves during maximize/restore.
            _popup = new Popup
            {
                PlacementTarget = _owner, Placement = PlacementMode.AnchorAndGravity,
                PlacementConstraintAdjustment = Avalonia.Controls.Primitives.PopupPositioning.PopupPositionerConstraintAdjustment.None,
                PlacementAnchor = Avalonia.Controls.Primitives.PopupPositioning.PopupAnchor.TopLeft,
                PlacementGravity = Avalonia.Controls.Primitives.PopupPositioning.PopupGravity.BottomRight,
                HorizontalOffset = -16, VerticalOffset = -16,
                ShouldUseOverlayLayer = false, IsLightDismissEnabled = false,
                TakesFocusFromNativeControl = false, WindowManagerAddShadowHint = false,
                Child = _gutter
            };
            _popup.Opened += (_, _) => SetMaterial(!_popup.IsUsingOverlayLayer);
            _anchor.Children.Add(_popup);
            _gutter.Child = _frame;
            _native = true;
        }
        if (Math.Abs(_frame.Width - Bounds.Width) > .1 || double.IsNaN(_frame.Width)) _frame.Width = Bounds.Width;
        if (Math.Abs(_frame.Height - Bounds.Height) > .1 || double.IsNaN(_frame.Height)) _frame.Height = Bounds.Height;
        var origin = this.TranslatePoint(default, _owner);
        if (origin is null) return;
        var placement = new Rect(origin.Value, Bounds.Size);
        if (_popup!.PlacementRect != placement) _popup.PlacementRect = placement;
        if (!_popup.IsOpen) _popup.IsOpen = true;
    }

    private void CloseNative(bool restoreInline = true)
    {
        if (_popup is null) return;
        _popup.IsOpen = false; _popup.Child = null;
        _anchor.Children.Remove(_popup); _popup = null;
        _gutter.Child = null;
        _frame.Width = double.NaN; _frame.Height = double.NaN;
        if (restoreInline) _anchor.Children.Add(_frame);
        _native = false;
        SetMaterial(false);
    }
}
