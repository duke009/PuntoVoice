using PuntoVoice.Core;

namespace PuntoVoice.Tests;

public sealed class AudioClipTests
{
    [Fact]
    public void EmptyClip_HasZeroDurationAndRms()
    {
        Assert.Equal(TimeSpan.Zero, AudioClip.Empty.Duration);
        Assert.Equal(0d, AudioClip.Empty.Rms);
    }

    [Fact]
    public void Duration_IsComputedFromSampleRate()
    {
        var clip = new AudioClip(new float[8_000], 16_000);

        Assert.Equal(TimeSpan.FromMilliseconds(500), clip.Duration);
    }

    [Fact]
    public void RmsAndSilence_AreCalculatedCorrectly()
    {
        var constant = new AudioClip(new[] { 0.5f, -0.5f, 0.5f, -0.5f });
        var silent = new AudioClip(new[] { 0f, 0f, 0f });

        Assert.Equal(0.5d, constant.Rms, precision: 6);
        Assert.False(constant.IsSilent(0.001));
        Assert.True(silent.IsSilent(0.001));
        Assert.Equal(0.5f, AudioMath.CalculatePeak(new[] { -0.5f, 0.2f }));
    }

    [Fact]
    public void InvalidSampleRate_IsRejected()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new AudioClip(ReadOnlyMemory<float>.Empty, 0));
    }
}
