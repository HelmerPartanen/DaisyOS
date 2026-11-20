using DaisyOS.Shell.Apps.Photos;
using DaisyOS.Shell.Services;
namespace DaisyOS.Photos;
internal static class Program
{
    [STAThread]
    public static int Main(string[] args) => StandaloneApplication.Run("photos", args,
        _ => new PhotosWindow(), (window, activation) => ((PhotosWindow)window).OpenPaths(activation));
}
