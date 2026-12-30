using PuntoVoice.Core;
using PuntoVoice.Infrastructure.Settings;
using PuntoVoice.Tests.Fakes;

namespace PuntoVoice.Tests;

public sealed class JsonSettingsStoreTests : IDisposable
{
    private readonly string _directory = Path.Combine(
        Path.GetTempPath(),
        "PuntoVoiceTests",
        Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_directory))
            {
                Directory.Delete(_directory, recursive: true);
            }
        }
        catch
        {
        }
    }

    [Fact]
    public async Task LoadAsync_ReturnsDefaults_WhenFileMissing()
    {
        var store = new JsonSettingsStore(Path.Combine(_directory, "settings.json"), new FakeLogger());

        AppSettings settings = await store.LoadAsync();

        Assert.Equal(InjectionMode.UnicodeTyping, settings.InjectionMode);
        Assert.False(settings.LaunchAtStartup);
        Assert.False(settings.UseTextPostProcessing);
        Assert.False(settings.PressEnterAfterInsert);
    }

    [Fact]
    public async Task SaveAndLoad_RoundTripsAllSettings()
    {
        string path = Path.Combine(_directory, "nested", "settings.json");
        var logger = new FakeLogger();
        var store = new JsonSettingsStore(path, logger);
        var expected = new AppSettings
        {
            InjectionMode = InjectionMode.ClipboardPaste,
            AppendTrailingSpace = false,
            ShowOverlay = false,
            LaunchAtStartup = true,
            UseGpu = false,
            UseTextPostProcessing = true,
            PressEnterAfterInsert = true,
            InputDeviceNumber = 2,
            MinRecordingDurationMs = 700,
            ThreadCount = 6,
            SilenceRmsThreshold = 0.002
        };

        await store.SaveAsync(expected);
        AppSettings actual = await store.LoadAsync();

        Assert.Equal(expected.Normalize(), actual);
        Assert.False(File.Exists(path + ".tmp"));
        string json = await File.ReadAllTextAsync(path);
        Assert.Contains("\"ClipboardPaste\"", json, StringComparison.Ordinal);
    }

    [Fact]
    public async Task LoadAsync_ReturnsDefaults_WhenJsonCorrupted()
    {
        string path = Path.Combine(_directory, "settings.json");
        Directory.CreateDirectory(_directory);
        await File.WriteAllTextAsync(path, "{ definitely not json");
        var logger = new FakeLogger();
        var store = new JsonSettingsStore(path, logger);

        AppSettings settings = await store.LoadAsync();

        Assert.Equal(InjectionMode.UnicodeTyping, settings.InjectionMode);
        Assert.Contains(logger.Entries, entry => entry.StartsWith("WARN", StringComparison.Ordinal));
    }

    [Fact]
    public async Task LoadAsync_NormalizesValuesFromDisk()
    {
        string path = Path.Combine(_directory, "settings.json");
        Directory.CreateDirectory(_directory);
        await File.WriteAllTextAsync(
            path,
            """
            {
              "ModelId": "  BASE ",
              "MinRecordingDurationMs": 10,
              "ThreadCount": 999,
              "InjectionMode": "UnicodeTyping"
            }
            """);
        var store = new JsonSettingsStore(path, new FakeLogger());

        AppSettings settings = await store.LoadAsync();

        Assert.Equal(InjectionMode.UnicodeTyping, settings.InjectionMode);
        Assert.Equal(100, settings.MinRecordingDurationMs);
        Assert.Equal(64, settings.ThreadCount);
    }
}
