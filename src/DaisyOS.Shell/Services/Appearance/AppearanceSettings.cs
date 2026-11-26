using DaisyOS.Core.Models;

namespace DaisyOS.Shell.Services.Appearance;

public enum ShellMaterial { FrostedGlass, Mica }

/// <summary>Persisted preferences that affect the rendered shell appearance.</summary>
public sealed class AppearanceSettings
{
    public string ProfilePictureUri { get; set; } = string.Empty;

    public ThemeMode ThemeMode { get; set; } = ThemeMode.Dark;

    public string WallpaperUri { get; set; } = ShellSettings.DefaultWallpaperUri;

    /// <summary>True when the desktop uses SolidWallpaperColor instead of WallpaperUri.</summary>
    public bool UseSolidWallpaper { get; set; }

    /// <summary>Persisted as an opaque #RRGGBB colour so it is stable across themes.</summary>
    public string SolidWallpaperColor { get; set; } = "#2E3440";

    public AccentColor AccentColor { get; set; } = AccentColor.Default;

    public bool HighContrast { get; set; }
    public bool TransparencyEffects { get; set; } = true;

    public ShellMaterial ShellMaterial { get; set; } = ShellMaterial.FrostedGlass;

    public bool DisablePanelBorders { get; set; }

    public LockScreenAppearance LockScreen { get; set; } = new();

    public bool DeptEffectEnabled { get; set; } = true;
    public bool DeptEffectAutomatic { get; set; } = true;
    // Legacy preference retained for file compatibility; placement now chooses overlap automatically.
    public int DeptEffectStrength { get; set; } = 15;

    public bool ReduceMotion { get; set; }

    public string? CursorThemeId { get; set; } = "DaisyOS-Dark";

    public int CursorSize { get; set; } = 32;

    public string SystemFontFamily { get; set; } = DaisyOS.Shell.Services.Theming.TypographyPolicy.DefaultFamilyName;

    public string LanguageTag { get; set; } = SystemLanguages.DefaultTag;

    public int TextScalePercent { get; set; } = 100;

    public int TaskbarSize { get; set; } = 1;

    public TaskbarPreferences Taskbar { get; set; } = new();

    public bool? BottomComponentsAutoHide { get; set; }

    public bool TaskbarAutoHide { get; set; }

    public bool SystemBarAutoHide { get; set; }

    public bool MediaWidgetAutoHide { get; set; }
}
