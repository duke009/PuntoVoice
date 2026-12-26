namespace PuntoVoice.Core;

public static class AudioMath
{
    public static double CalculateRms(ReadOnlySpan<float> samples)
    {
        if (samples.IsEmpty)
        {
            return 0d;
        }

        double sum = 0d;
        foreach (float sample in samples)
        {
            double value = sample;
            sum += value * value;
        }

        return Math.Sqrt(sum / samples.Length);
    }

    public static float CalculatePeak(ReadOnlySpan<float> samples)
    {
        float peak = 0f;
        foreach (float sample in samples)
        {
            float value = Math.Abs(sample);
            if (value > peak)
            {
                peak = value;
            }
        }

        return peak;
    }
}
