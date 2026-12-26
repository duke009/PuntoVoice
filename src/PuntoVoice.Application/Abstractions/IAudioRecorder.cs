using PuntoVoice.Core;

namespace PuntoVoice.Application.Abstractions;

public interface IAudioRecorder : IAsyncDisposable
{
    bool IsRecording { get; }

    event EventHandler<float>? LevelChanged;

    Task StartAsync(int deviceNumber, CancellationToken cancellationToken = default);

    Task<AudioClip> StopAsync(CancellationToken cancellationToken = default);
}
