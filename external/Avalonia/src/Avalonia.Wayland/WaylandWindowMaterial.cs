using System;
using Avalonia.Controls;

namespace Avalonia.Wayland;

/// <summary>Wallpaper material variants supported by DaisyOS compositors.</summary>
public enum WaylandMicaKind { Base = 1, Alt = 2 }

/// <summary>Requests a compositor-owned backdrop; ActualTransparencyLevel reports negotiation.</summary>
public static class WaylandWindowMaterial
{
    public static void SetMica(Window window, WaylandMicaKind kind = WaylandMicaKind.Base)
    {
        ArgumentNullException.ThrowIfNull(window);
        if (kind != WaylandMicaKind.Base && kind != WaylandMicaKind.Alt)
            throw new ArgumentOutOfRangeException(nameof(kind));
        if (window.PlatformImpl is WindowImpl implementation) implementation.SetMicaKind((uint)kind);
        window.TransparencyLevelHint = new[] { WindowTransparencyLevel.Mica, WindowTransparencyLevel.Transparent };
    }
}
