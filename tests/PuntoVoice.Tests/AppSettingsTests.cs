using PuntoVoice.Core;

namespace PuntoVoice.Tests;

public sealed class AppSettingsTests
{
    [Fact]
    public void Defaults_AreSane()
    {
        var normalized = new AppSettings().Normalize();

        Assert.Equal("base", normalized.ModelId);
        Assert.Equal(InjectionMode.UnicodeTyping, normalized.InjectionMode);
        Assert.True(normalized.AppendTrailingSpace);
        Assert.True(normalized.ShowOverlay);
        Assert.False(normalized.LaunchAtStartup);
        Assert.True(normalized.UseGpu);
        Assert.True(normalized.UseTextPostProcessing);
        Assert.Equal(8_000, normalized.TextPostProcessingTimeoutMs);
        Assert.Equal(-1, normalized.InputDeviceNumber);
        Assert.Equal(350, normalized.MinRecordingDurationMs);
        Assert.Equal(0, normalized.ThreadCount);
        Assert.True(normalized.SilenceRmsThreshold > 0);
    }

    [Fact]
    public void Normalize_ClampsAndCleansValues()
    {
        var dirty = new AppSettings
        {
            ModelId = "  SMALL ",
            InjectionMode = (InjectionMode)99,
            InputDeviceNumber = -10,
            MinRecordingDurationMs = 50,
            ThreadCount = 500,
            SilenceRmsThreshold = double.NaN
        };

        AppSettings normalized = dirty.Normalize();

        Assert.Equal("small", normalized.ModelId);
        Assert.Equal(InjectionMode.UnicodeTyping, normalized.InjectionMode);
        Assert.Equal(-1, normalized.InputDeviceNumber);
        Assert.Equal(100, normalized.MinRecordingDurationMs);
        Assert.Equal(64, normalized.ThreadCount);
        Assert.Equal(0.0008, normalized.SilenceRmsThreshold, precision: 8);
    }

    [Theory]
    [InlineData(0, 350)]
    [InlineData(-5, 350)]
    [InlineData(100, 100)]
    [InlineData(5_000, 5_000)]
    [InlineData(9_999, 5_000)]
    public void Normalize_ClampsRecordingDuration(int input, int expected)
    {
        Assert.Equal(expected, new AppSettings { MinRecordingDurationMs = input }.Normalize().MinRecordingDurationMs);
    }

    [Theory]
    [InlineData(-1d, 0d)]
    [InlineData(1d, 0.1d)]
    [InlineData(double.PositiveInfinity, 0.0008d)]
    public void Normalize_ClampsSilenceThreshold(double input, double expected)
    {
        Assert.Equal(expected, new AppSettings { SilenceRmsThreshold = input }.Normalize().SilenceRmsThreshold, precision: 8);
    }

    [Fact]
    public void Normalize_ReplacesBlankModelWithDefault()
    {
        Assert.Equal("base", new AppSettings { ModelId = "   " }.Normalize().ModelId);
    }

    [Theory]
    [InlineData(0, 8_000)]
    [InlineData(500, 1_000)]
    [InlineData(8_000, 8_000)]
    [InlineData(60_000, 30_000)]
    public void Normalize_ClampsTextPostProcessingTimeout(int input, int expected)
    {
        Assert.Equal(
            expected,
            new AppSettings { TextPostProcessingTimeoutMs = input }.Normalize().TextPostProcessingTimeoutMs);
    }
}
