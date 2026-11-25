using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Styling;
using Xunit;

namespace DaisyOS.ShellDemo.Tests;

public class ButtonInteractionTests
{
    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task HoverKeepsRenderedAppearanceAndPressChangesColorWithoutScaling(bool light)
    {
        foreach (var variant in new[] { "Primary", "Secondary", "Ghost", "Danger" })
        {
            var button = new Button { Content = "Action", Width = 120, Height = 40 };
            button.Classes.Add(variant);
            var window = new Window
            {
                Width = 240, Height = 100, Content = button,
                Background = light ? Brushes.White : Brushes.Black,
                RequestedThemeVariant = light ? ThemeVariant.Light : ThemeVariant.Dark
            };
            window.Show();
            try
            {
                window.MouseMove(new Point(2, 2));
                await Task.Delay(250);
                var normal = Capture(window);
                var center = button.TranslatePoint(new Point(60, 20), window)!.Value;
                window.MouseMove(center);
                await Task.Delay(250);
                Assert.True(button.IsPointerOver);
                var hovered = Capture(window);
                Assert.Equal(normal, hovered);
                window.MouseDown(center, MouseButton.Left);
                await Task.Delay(250);
                Assert.False(normal.SequenceEqual(Capture(window)));
                Assert.True(button.RenderTransform is null || button.RenderTransform.Value == Matrix.Identity);
                window.MouseMove(new Point(2, 2));
                window.MouseUp(new Point(2, 2), MouseButton.Left);
            }
            finally { window.Close(); }
        }
    }

    private static byte[] Capture(Window window)
    {
        using var frame = window.CaptureRenderedFrame()!;
        using var stream = new MemoryStream();
        frame.Save(stream);
        return stream.ToArray();
    }
}
