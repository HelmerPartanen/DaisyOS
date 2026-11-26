using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml.Styling;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Themes.Fluent;
using Avalonia.Threading;
using Avalonia.Wayland;
using DaisyOS.Shell.Services.Theming;
using System.Diagnostics;

internal static class Program
{
    public static int Result = 1;
    public static bool Panel;
    [STAThread]
    public static int Main(string[] args)
    {
        Panel = args.Contains("--panel");
        AppBuilder.Configure<ProbeApplication>().UseSkia().UseHarfBuzz().UseWayland().LogToTrace().StartWithClassicDesktopLifetime(args);
        return Result;
    }
}

internal sealed class ProbeApplication : Application
{
    public override void Initialize()
    {
        Styles.Add(new FluentTheme());
        Resources.MergedDictionaries.Add(new ResourceInclude(new Uri("avares://DaisyOS.Shell/"))
        { Source = new Uri("avares://DaisyOS.Shell/Themes/DaisyTheme.axaml") });
    }
    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            if (Program.Panel)
            {
                var panel = LayerShellWindow.Create(new Avalonia.Wayland.Server.LayerShell.LayerShellOptions(
                    Avalonia.Wayland.Server.LayerShell.ZwlrLayerShellV1.Layer.Overlay,
                    Avalonia.Wayland.Server.LayerShell.ZwlrLayerSurfaceV1.Anchor.Bottom |
                    Avalonia.Wayland.Server.LayerShell.ZwlrLayerSurfaceV1.Anchor.Left |
                    Avalonia.Wayland.Server.LayerShell.ZwlrLayerSurfaceV1.Anchor.Right,
                    40, Avalonia.Wayland.Server.LayerShell.ZwlrLayerSurfaceV1.KeyboardInteractivity.None,
                    "daisyos.primary-panel", Height: 100), () => new Window
                    {
                        Title = "Daisy Mica Panel Probe", Background = Brushes.Transparent,
                        TransparencyBackgroundFallback = Brushes.Transparent, WindowDecorations = WindowDecorations.None,
                        Content = new Avalonia.Controls.Border { Background = Brushes.Transparent }
                    });
                desktop.MainWindow = panel;
                LayerShellWindow.SetMicaRegions(panel, [new WaylandBlurRect(0, 60, 1280, 40)], true);
                panel.Opened += async (_, _) => await VerifyPanelAsync(panel);
                base.OnFrameworkInitializationCompleted();
                return;
            }
            var window = new Window { Title = "Daisy Mica Avalonia Probe", Width = 500, Height = 350,
                WindowDecorations = WindowDecorations.None, TransparencyBackgroundFallback = Brushes.Transparent,
                Content = new TextBlock { Text = "DaisyOS Mica", Margin = new Thickness(30), Foreground = Brushes.White } };
            desktop.MainWindow = window;
            _ = new WindowMaterial(window);
            var step = 0;
            var timeout = new DispatcherTimer { Interval = TimeSpan.FromSeconds(8) };
            timeout.Tick += (_, _) => { Console.Error.WriteLine($"FAIL: Mica negotiation timed out at step {step}, actual={window.ActualTransparencyLevel}"); timeout.Stop(); window.Close(); };
            timeout.Start();
            window.PropertyChanged += (_, args) =>
            {
                if (args.Property != Window.ActualTransparencyLevelProperty) return;
                var mica = window.ActualTransparencyLevel == WindowTransparencyLevel.Mica;
                Console.WriteLine($"Mica probe step {step}: {window.ActualTransparencyLevel}");
                if (step == 0 && mica)
                {
                    step = 1;
                    window.RequestedThemeVariant = ThemeVariant.Light;
                    Dispatcher.UIThread.Post(() => window.WindowState = WindowState.FullScreen);
                }
                else if (step == 1 && !mica)
                {
                    step = 2;
                    Dispatcher.UIThread.Post(() => window.WindowState = WindowState.Normal);
                }
                else if (step == 2 && mica)
                {
                    step = 3;
                    _ = ChangeEffectAsync("unloadEffect");
                }
                else if (step == 3 && !mica)
                {
                    step = 4;
                    _ = ChangeEffectAsync("loadEffect");
                }
                else if (step == 4 && mica)
                {
                    step = 5;
                    window.TransparencyLevelHint = [WindowTransparencyLevel.Transparent];
                }
                else if (step == 5 && !mica)
                {
                    timeout.Stop(); Program.Result = 0;
                    Console.WriteLine("PASS: Avalonia Mica native negotiation, theme, fullscreen fallback, live provider removal/recovery and None");
                    Dispatcher.UIThread.Post(window.Close);
                }
            };
        }
        base.OnFrameworkInitializationCompleted();
    }

    private static async Task VerifyPanelAsync(Window panel)
    {
        try
        {
            for (int i = 0; i < 80 && panel.ActualTransparencyLevel != WindowTransparencyLevel.Mica; ++i)
                await Task.Delay(50);
            if (panel.ActualTransparencyLevel != WindowTransparencyLevel.Mica) throw new Exception("Panel Mica negotiation failed");
            await Task.Delay(250);
            var path = Path.Combine(Environment.GetEnvironmentVariable("DAISY_MICA_ARTIFACTS")!, "mica-panel.png");
            await CaptureAsync(path);
            using (var pixels = SkiaSharp.SKBitmap.Decode(path))
            {
                var gap = pixels.GetPixel(100, 650);
                var left = pixels.GetPixel(100, 700);
                var right = pixels.GetPixel(1100, 700);
                if (gap.Red > 4 || gap.Green > 4 || gap.Blue > 4) throw new Exception($"Panel gap must stay transparent: {gap}");
                if (left.Red <= left.Blue + 8 || right.Blue <= right.Red + 8)
                    throw new Exception($"Unfocused panel must retain wallpaper material: {left}, {right}");
            }
            // Many rounded shell components can exceed the v1 mask limit.
            LayerShellWindow.SetMicaRegions(panel, Enumerable.Range(0, 300)
                .Select(i => new WaylandBlurRect(100 + i * 2, 60, 1, 40)).ToArray(), true);
            await Task.Delay(250);
            var large = Path.Combine(Path.GetDirectoryName(path)!, "mica-shell-large-mask.png");
            await CaptureAsync(large);
            using (var pixels = SkiaSharp.SKBitmap.Decode(large))
            {
                var last = pixels.GetPixel(698, 700);
                var outside = pixels.GetPixel(699, 700);
                if (Math.Max(last.Red, last.Blue) <= 8 || outside.Red > 4 || outside.Blue > 4)
                    throw new Exception($"Version 2 shell mask was truncated or leaked: {last}, {outside}");
            }
            LayerShellWindow.SetMicaRegions(panel, [], true);
            await Task.Delay(250);
            var hidden = Path.Combine(Path.GetDirectoryName(path)!, "mica-panel-hidden.png");
            await CaptureAsync(hidden);
            using (var pixels = SkiaSharp.SKBitmap.Decode(hidden))
            {
                var sample = pixels.GetPixel(100, 700);
                if (sample.Red > 4 || sample.Green > 4 || sample.Blue > 4) throw new Exception($"Hidden panel leaked material: {sample}");
            }
            LayerShellWindow.SetMicaRegions(panel, [], false);
            for (int i = 0; i < 40 && panel.ActualTransparencyLevel == WindowTransparencyLevel.Mica; ++i)
                await Task.Delay(50);
            if (panel.ActualTransparencyLevel == WindowTransparencyLevel.Mica) throw new Exception("Panel material removal failed");
            Console.WriteLine("PASS: layer-shell Mica negotiation, unfocused wallpaper colors, transparent gap, hidden mask and removal");
            Program.Result = 0;
        }
        catch (Exception error) { Console.Error.WriteLine(error); }
        finally { panel.Close(); }
    }

    private static async Task CaptureAsync(string destination)
    {
        var start = new ProcessStartInfo("/usr/local/libexec/daisyos/daisy-screenshot-helper") { UseShellExecute = false };
        foreach (var arg in new[] { "--mode", "screen", "--output", destination }) start.ArgumentList.Add(arg);
        start.Environment["QT_QPA_PLATFORM"] = "offscreen";
        using var process = Process.Start(start)!;
        await process.WaitForExitAsync();
        if (process.ExitCode != 0) throw new Exception("Panel screenshot failed");
    }

    private static async Task ChangeEffectAsync(string method)
    {
        var start = new ProcessStartInfo("qdbus6") { UseShellExecute = false };
        foreach (var arg in new[] { "org.kde.KWin", "/Effects", "org.kde.kwin.Effects." + method, "daisymica" }) start.ArgumentList.Add(arg);
        using var process = Process.Start(start)!;
        await process.WaitForExitAsync();
    }
}
