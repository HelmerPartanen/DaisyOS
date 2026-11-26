using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Wayland;

namespace DaisyOS.Shell.Services.Theming;

/// <summary>One material per application window; unsupported compositors retain an opaque base.</summary>
public sealed class WindowMaterial : IDisposable
{
    private readonly Window _window;
    private bool _disposed;
    public bool IsSupported => _window.ActualTransparencyLevel == WindowTransparencyLevel.Mica;

    public WindowMaterial(Window window, WaylandMicaKind kind = WaylandMicaKind.Base)
    {
        _window = window;
        window.PropertyChanged += Changed;
        window.Closed += Closed;
        WaylandWindowMaterial.SetMica(window, kind);
        Update();
    }

    private void Changed(object? sender, AvaloniaPropertyChangedEventArgs args)
    {
        if (args.Property == Window.ActualTransparencyLevelProperty || args.Property == TopLevel.ActualThemeVariantProperty || args.Property == Window.WindowStateProperty)
            Update();
    }

    private void Update()
    {
        var dark = _window.ActualThemeVariant != ThemeVariant.Light;
        IBrush fallback = _window.TryFindResource("SurfaceBaseSolidBrush", out var value) && value is IBrush brush
            ? brush : new SolidColorBrush(dark ? Color.Parse("#202020") : Color.Parse("#F2F2F2"));
        var material = IsSupported && _window.WindowState != WindowState.FullScreen;
        _window.Resources["WindowChromeBrush"] = material ? Brushes.Transparent : fallback;
        _window.Resources["WindowContentLayerBrush"] = material
            ? new SolidColorBrush(dark ? Color.FromArgb(48, 32, 32, 32) : Color.FromArgb(96, 255, 255, 255)) : fallback;
        _window.Background = material ? Brushes.Transparent : fallback;
    }

    private void Closed(object? sender, EventArgs args) => Dispose();
    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _window.PropertyChanged -= Changed;
        _window.Closed -= Closed;
    }
}
