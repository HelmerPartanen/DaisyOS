using System.Text.Json;
using Avalonia.Headless.XUnit;
using DaisyOS.Shell.Services.Theming;
using Xunit;

namespace DaisyOS.ShellDemo.Tests;

public sealed class MicaMaterialTests
{
    [AvaloniaFact]
    public async Task PolicyChangesReuseWallpaperGenerationAndMissingSourcesUseFallback()
    {
        var directory = Path.Combine(Path.GetTempPath(), "daisy-mica-" + Guid.NewGuid());
        var previousConfig = Environment.GetEnvironmentVariable("XDG_CONFIG_HOME");
        var previousCache = Environment.GetEnvironmentVariable("XDG_CACHE_HOME");
        Directory.CreateDirectory(directory);
        Environment.SetEnvironmentVariable("XDG_CONFIG_HOME", directory);
        Environment.SetEnvironmentVariable("XDG_CACHE_HOME", directory);
        try
        {
            var publisher = new MicaWallpaperPublisher();
            await publisher.PublishAsync("solid:#CC2020", true, false, true);
            var destination = Path.Combine(directory, "daisyos-mica.json");
            using var original = JsonDocument.Parse(await File.ReadAllTextAsync(destination));
            var generation = original.RootElement.GetProperty("generation").GetString();
            Assert.Equal("#CC2020", original.RootElement.GetProperty("solid").GetString());
            await publisher.PublishAsync("solid:#CC2020", false, true, false);
            using var policy = JsonDocument.Parse(await File.ReadAllTextAsync(destination));
            Assert.Equal(generation, policy.RootElement.GetProperty("generation").GetString());
            Assert.False(policy.RootElement.GetProperty("dark").GetBoolean());
            Assert.True(policy.RootElement.GetProperty("highContrast").GetBoolean());
            Assert.False(policy.RootElement.GetProperty("transparency").GetBoolean());
            Assert.Empty(Directory.GetFiles(directory, "*.png", SearchOption.AllDirectories));
            await publisher.PublishAsync(Path.Combine(directory, "missing.png"), true, true, true);
            using var fallback = JsonDocument.Parse(await File.ReadAllTextAsync(destination));
            Assert.Equal(JsonValueKind.Null, fallback.RootElement.GetProperty("image").ValueKind);
            Assert.Equal(JsonValueKind.Null, fallback.RootElement.GetProperty("solid").ValueKind);
            Assert.True(fallback.RootElement.GetProperty("highContrast").GetBoolean());
        }
        finally
        {
            Environment.SetEnvironmentVariable("XDG_CONFIG_HOME", previousConfig);
            Environment.SetEnvironmentVariable("XDG_CACHE_HOME", previousCache);
            Directory.Delete(directory, true);
        }
    }
}
