using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Avalonia;
using Avalonia.Media.Imaging;
using DaisyOS.Shell.Services.Wallpaper;
using DaisyOS.Shell.Services.Wallpaper.VideoWallpaper;

namespace DaisyOS.Shell.Services.Theming;

/// <summary>Publishes bounded, wallpaper-only sources. Never captures a composed desktop.</summary>
internal sealed class MicaWallpaperPublisher
{
    private readonly SemaphoreSlim _gate = new(1, 1);
    private CancellationTokenSource? _pending;
    private string? _sourceKey, _imagePath;
    private string _generation = "fallback";
    private string? _lastDescriptor;

    public async Task PublishAsync(string source, bool dark, bool highContrast, bool transparency, string lightTint = "#F2F2F2", string darkTint = "#171717")
    {
        _pending?.Cancel();
        var cancellation = new CancellationTokenSource();
        _pending = cancellation;
        var token = cancellation.Token;
        try
        {
            await _gate.WaitAsync(token);
            try
            {
                string? solid = null;
                var path = WallpaperSource.ResolveWallpaperPath(source);
                if (WallpaperSource.TryGetSolidColor(source, out var color)) solid = $"#{color.R:X2}{color.G:X2}{color.B:X2}";
                if (Path.GetExtension(path).Equals(".heic", StringComparison.OrdinalIgnoreCase) || Path.GetExtension(path).Equals(".heif", StringComparison.OrdinalIgnoreCase))
                    path = await HeicWallpaper.ResolveFrameAsync(path, dark, DateTimeOffset.Now, token);
                var info = File.Exists(path) ? new FileInfo(path) : null;
                var key = $"mica-source-v1\n{path}\n{info?.Length}\n{info?.LastWriteTimeUtc.Ticks}\n{solid}";
                if (_sourceKey != key)
                {
                    var generation = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(key)));
                    var directory = Path.Combine(CacheDirectory, "daisyos", "mica");
                    Directory.CreateDirectory(directory);
                    var imagePath = Path.Combine(directory, generation + ".png");
                    if (solid is null && !File.Exists(imagePath))
                    {
                        if (WallpaperFileTypes.IsVideo(path))
                        {
                            var metadata = await VideoMetadata.ProbeAsync(path, token);
                            var scale = Math.Min(1, 512d / Math.Max(metadata.Width, metadata.Height));
                            using var poster = await MpvWallpaperSession.PreviewAsync(path,
                                Math.Max(1, (int)(metadata.Width * scale)), Math.Max(1, (int)(metadata.Height * scale)), token);
                            if (poster is not null) await SaveAsync(poster, imagePath, token);
                        }
                        else
                        {
                            using var lease = await WallpaperSourceCache.AcquireAsync(path, new WallpaperDiagnostics(), token);
                            if (lease is not null) await SaveAsync(lease.Bitmap, imagePath, token);
                        }
                    }
                    token.ThrowIfCancellationRequested();
                    _sourceKey = key;
                    _generation = generation;
                    _imagePath = solid is null && File.Exists(imagePath) ? imagePath : null;
                    // Bound historical generations; no per-window cache or permanently growing posters.
                    foreach (var stale in new DirectoryInfo(directory).GetFiles("*.png").OrderByDescending(f => f.LastWriteTimeUtc).Skip(8))
                        try { stale.Delete(); } catch (IOException) { }
                }
                var paletteGeneration = _generation + ":" + lightTint + ":" + darkTint;
                var descriptor = BuildDescriptor(paletteGeneration, _imagePath, solid, dark, highContrast, transparency, lightTint, darkTint);
                if (descriptor == _lastDescriptor) return;
                token.ThrowIfCancellationRequested();
                var config = ConfigDirectory;
                Directory.CreateDirectory(config);
                var destination = Path.Combine(config, "daisyos-mica.json");
                var temporary = destination + $".{Environment.ProcessId}.tmp";
                await File.WriteAllTextAsync(temporary, descriptor, token);
                token.ThrowIfCancellationRequested();
                File.Move(temporary, destination, true);
                _lastDescriptor = descriptor;
            }
            finally { _gate.Release(); }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            Console.Error.WriteLine($"[daisy-mica] Wallpaper publication failed: {error.Message}");
            // A broken image must not prevent accessibility policy from reaching KWin.
            try
            {
                await _gate.WaitAsync(token);
                try
                {
                    token.ThrowIfCancellationRequested();
                    var descriptor = BuildDescriptor("failed:" + source, null, null, dark, highContrast, transparency, lightTint, darkTint);
                    Directory.CreateDirectory(ConfigDirectory);
                    var destination = Path.Combine(ConfigDirectory, "daisyos-mica.json");
                    var temporary = destination + $".{Environment.ProcessId}.tmp";
                    await File.WriteAllTextAsync(temporary, descriptor, token);
                    token.ThrowIfCancellationRequested();
                    File.Move(temporary, destination, true);
                    _lastDescriptor = descriptor;
                }
                finally { _gate.Release(); }
            }
            catch (Exception fallbackError) when (fallbackError is not OutOfMemoryException)
            { Console.Error.WriteLine($"[daisy-mica] Fallback publication: {fallbackError.Message}"); }
        }
        finally
        {
            if (ReferenceEquals(_pending, cancellation)) _pending = null;
            cancellation.Dispose();
        }
    }

    private static Task SaveAsync(Bitmap bitmap, string destination, CancellationToken token) => Task.Run(() =>
    {
        token.ThrowIfCancellationRequested();
        var factor = Math.Min(1, 512d / Math.Max(bitmap.PixelSize.Width, bitmap.PixelSize.Height));
        using var scaled = bitmap.CreateScaledBitmap(new PixelSize(Math.Max(1, (int)(bitmap.PixelSize.Width * factor)), Math.Max(1, (int)(bitmap.PixelSize.Height * factor))));
        var temporary = destination + ".tmp";
        try { scaled.Save(temporary, PngBitmapEncoderOptions.Default); token.ThrowIfCancellationRequested(); File.Move(temporary, destination, true); }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }, token);

    private static string BuildDescriptor(string generation, string? image, string? solid, bool dark, bool highContrast, bool transparency, string lightTint, string darkTint)
    {
        using var stream = new MemoryStream();
        using (var json = new Utf8JsonWriter(stream))
        {
            json.WriteStartObject();
            json.WriteNumber("version", 1);
            json.WriteString("generation", generation);
            json.WriteString("image", image);
            json.WriteString("solid", solid);
            json.WriteString("stretch", "UniformToFill");
            json.WriteString("lightTint", lightTint);
            json.WriteString("darkTint", darkTint);
            json.WriteBoolean("dark", dark);
            json.WriteBoolean("highContrast", highContrast);
            json.WriteBoolean("transparency", transparency);
            json.WriteEndObject();
        }
        return Encoding.UTF8.GetString(stream.ToArray());
    }

    private static string ConfigDirectory => Environment.GetEnvironmentVariable("XDG_CONFIG_HOME") is { } configured && Path.IsPathRooted(configured)
        ? configured : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".config");
    private static string CacheDirectory => Environment.GetEnvironmentVariable("XDG_CACHE_HOME") is { } configured && Path.IsPathRooted(configured)
        ? configured : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".cache");
}
