namespace PuntoVoice.Core;

public sealed class AudioClip
{
    public const int DefaultSampleRate = 16_000;

    public AudioClip(ReadOnlyMemory<float> samples, int sampleRate = DefaultSampleRate)
    {
        if (sampleRate <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(sampleRate), "Частота дискретизации должна быть положительной.");
        }

        Samples = samples;
        SampleRate = sampleRate;
    }

    public static AudioClip Empty { get; } = new(ReadOnlyMemory<float>.Empty, DefaultSampleRate);

    public ReadOnlyMemory<float> Samples { get; }

    public int SampleRate { get; }

    public TimeSpan Duration => TimeSpan.FromSeconds((double)Samples.Length / SampleRate);

    public double Rms => AudioMath.CalculateRms(Samples.Span);

    public bool IsSilent(double threshold) => Rms < threshold;
}
