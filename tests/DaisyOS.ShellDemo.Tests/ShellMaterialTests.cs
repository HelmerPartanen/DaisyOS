using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Media;
using DaisyOS.Shell.Services.Appearance;
using DaisyOS.Shell.Services.Compositor;
using Xunit;

namespace DaisyOS.ShellDemo.Tests;

public sealed class ShellMaterialTests
{
    [Fact]
    public async Task MaterialPersistsAndOldOrInvalidPreferencesUseFrostedGlass()
    {
        var path = Path.Combine(Path.GetTempPath(), $"daisy-material-{Guid.NewGuid():N}.json");
        try
        {
            var store = new AppearanceSettingsStore(path);
            Assert.Equal(ShellMaterial.FrostedGlass, store.Load().ShellMaterial);
            await store.SaveAsync(new AppearanceSettings { ShellMaterial = ShellMaterial.Mica });
            Assert.Equal(ShellMaterial.Mica, store.Load().ShellMaterial);
            await File.WriteAllTextAsync(path, "{\"ShellMaterial\":999}");
            Assert.Equal(ShellMaterial.FrostedGlass, store.Load().ShellMaterial);
            await File.WriteAllTextAsync(path, "{}");
            Assert.Equal(ShellMaterial.FrostedGlass, store.Load().ShellMaterial);
        }
        finally { File.Delete(path); }
    }

    [AvaloniaFact]
    public void ShellMaterialSwitchRestoresFrostedBrushesAndKeepsSolidFallbackReadable()
    {
        var mica = false;
        var solid = false;
        var card = new Border { Width = 200, Height = 80 };
        DaisyOS.Shell.Services.Theming.ThemeTransitionPolicy.SetEnabled(card, false);
        card.Bind(Border.BackgroundProperty, card.GetResourceObservable("SurfaceBaseBrush"));
        var window = new Window { Width = 240, Height = 120, Content = card };
        using var material = new KWinBlur(window, card) { UseMica = () => mica, UseSolidFallback = () => solid };
        window.Show();
        try
        {
            window.UpdateLayout();
            material.RefreshImmediately();
            var windowBackground = window.Background;
            var frosted = Assert.IsAssignableFrom<ISolidColorBrush>(card.Background).Color;
            Assert.True(frosted.A < 255);
            mica = true;
            material.RefreshImmediately();
            // Headless has no compositor protocol: fallback only fills the card.
            Assert.Equal((byte)255, Assert.IsAssignableFrom<ISolidColorBrush>(card.Background).Color.A);
            Assert.Same(windowBackground, window.Background);
            mica = false;
            material.RefreshImmediately();
            Assert.Equal(frosted, Assert.IsAssignableFrom<ISolidColorBrush>(card.Background).Color);
            solid = true;
            material.RefreshImmediately();
            Assert.Equal((byte)255, Assert.IsAssignableFrom<ISolidColorBrush>(card.Background).Color.A);
            solid = false;
            material.RefreshImmediately();
            Assert.Equal(frosted, Assert.IsAssignableFrom<ISolidColorBrush>(card.Background).Color);
        }
        finally { window.Close(); }
    }
}
