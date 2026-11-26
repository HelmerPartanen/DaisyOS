using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using DaisyOS.Shell.Controls;
using Xunit;

namespace DaisyOS.ShellDemo.Tests;

public sealed class StatusIconRenderingTests
{
    [AvaloniaFact]
    public async Task StatusVectorsRenderWithAntialiasedEdgesAtDisplayScales()
    {
        foreach (var scale in new[] { 1d, 1.25, 1.5, 2 })
        {
            var rows = new StackPanel { Width = 240, Height = 80, Spacing = 8, Background = Brushes.Transparent };
            foreach (var size in new[] { 16d, 18d })
            {
                var row = new StackPanel { Orientation = Avalonia.Layout.Orientation.Horizontal, Spacing = 16, Margin = new Thickness(8) };
                foreach (var name in new[] { "caret-up", "Ethernet", "speaker-high", "bell" })
                {
                    var icon = new DaisyIcon { Icon = name, Size = size, Foreground = Brushes.White };
                    row.Children.Add(icon);
                }
                rows.Children.Add(row);
            }
            RenderingQuality.SetEnabled(rows, true);
            var window = new Window { Content = rows, Width = 240, Height = 80, Background = Brushes.Transparent };
            window.Show();
            window.UpdateLayout();
            var icons = rows.Children.OfType<StackPanel>().SelectMany(row => row.Children.OfType<DaisyIcon>()).ToArray();
            for (int i = 0; i < 40 && icons.Any(icon => icon.Picture is null); ++i) await Task.Delay(25);
            Assert.All(icons, icon => Assert.NotNull(icon.Picture));
            rows.Measure(new Size(240, 80));
            rows.Arrange(new Rect(0, 0, 240, 80));
            using var bitmap = new RenderTargetBitmap(new PixelSize((int)(240 * scale), (int)(80 * scale)), new Vector(96 * scale, 96 * scale));
            bitmap.Render(rows);
            using var encoded = new MemoryStream();
            bitmap.Save(encoded);
            using var pixels = SkiaSharp.SKBitmap.Decode(encoded.ToArray());
            var intermediate = 0;
            for (int y = 0; y < pixels.Height; ++y)
                for (int x = 0; x < pixels.Width; ++x)
                    if (pixels.GetPixel(x, y).Alpha is > 0 and < 255) ++intermediate;
            Assert.True(intermediate > 30, "Vector edges must have partial coverage rather than aliased steps");
            var output = Environment.GetEnvironmentVariable("DAISYOS_UX_ARTIFACTS");
            if (output is not null)
            {
                Directory.CreateDirectory(output);
                bitmap.Save(Path.Combine(output, $"status-icons-{scale}.png"));
            }
            window.Close();
        }
    }
}
