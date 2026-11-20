using System;
using Avalonia.Controls;

namespace Avalonia.Wayland;

/// <summary>Material metadata for native popup surfaces. Set before opening the popup.</summary>
public sealed class WaylandPopup : AvaloniaObject
{
    private WaylandPopup() { }

    /// <summary>The corner radius of the visible material, inside the standard 16px shadow gutter.</summary>
    public static readonly AttachedProperty<double> MaterialCornerRadiusProperty =
        AvaloniaProperty.RegisterAttached<WaylandPopup, Control, double>("MaterialCornerRadius", 14,
            validate: value => double.IsFinite(value) && value >= 0);

    /// <summary>The compositor-configured rectangle relative to the parent window geometry, in logical pixels.</summary>
    public static Rect? GetConfiguredBounds(TopLevel popup) => popup.PlatformImpl is PopupImpl native ? native.ConfiguredBounds : null;

    public static double GetMaterialCornerRadius(Control content) => content.GetValue(MaterialCornerRadiusProperty);
    public static void SetMaterialCornerRadius(Control content, double value) => content.SetValue(MaterialCornerRadiusProperty, value);
}
