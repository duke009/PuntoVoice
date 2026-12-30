using PuntoVoice.Core;

namespace PuntoVoice.Application.Abstractions;

public interface ISpeechRecognizer : IAsyncDisposable
{
    bool IsReady { get; }

    string RuntimeDescription { get; }

    Task InitializeAsync(
        int threadCount,
        IProgress<ModelProgress>? progress,
        CancellationToken cancellationToken = default);

    Task<IStreamingSpeechSession?> StartStreamingAsync(
        InputLanguage language,
        CancellationToken cancellationToken = default);

    Task<Transcript> RecognizeAsync(
        AudioClip audio,
        InputLanguage language,
        CancellationToken cancellationToken = default);
}
