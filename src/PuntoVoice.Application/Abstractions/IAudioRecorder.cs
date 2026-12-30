using PuntoVoice.Core;

namespace PuntoVoice.Application.Abstractions;

public sealed class AudioDataEventArgs : EventArgs
{
    public AudioDataEventArgs(float[] samples)
    {
        Samples = samples ?? throw new ArgumentNullException(nameof(samples));
    }

    public float[] Samples { get; }
}

public interface IAudioRecorder : IAsyncDisposable
{
    bool IsRecording { get; }

    event EventHandler<float>? LevelChanged;

    event EventHandler<AudioDataEventArgs>? AudioDataAvailable;

    Task StartAsync(int deviceNumber, CancellationToken cancellationToken = default);

    Task<AudioClip> StopAsync(CancellationToken cancellationToken = default);
}
