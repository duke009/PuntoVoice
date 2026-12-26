namespace PuntoVoice.Infrastructure.Audio;

public sealed class AudioCaptureException : Exception
{
    public AudioCaptureException(string message)
        : base(message)
    {
    }

    public AudioCaptureException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}
