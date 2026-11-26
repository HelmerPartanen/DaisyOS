using Avalonia;
using Avalonia.Controls;
using Avalonia.Threading;

namespace DaisyOS.Shell.Apps.UIKit;

public partial class UIKitWindow : Window
{
    public UIKitWindow()
    {
        InitializeComponent();
        _ = new Services.Theming.WindowMaterial(this);
        Opened += (_, _) => Dispatcher.UIThread.Post(() =>
        {
            CatalogRoot.Focus();
            Dispatcher.UIThread.Post(() => CatalogScroll.Offset = default, DispatcherPriority.Background);
        }, DispatcherPriority.Background);
    }
}
