using PuntoVoice.Core;

namespace PuntoVoice.Application.Abstractions;

public interface ISpeechRecognizer : IAsyncDisposable
{
    bool IsReady { get; }

    Task InitializeAsync(
        string modelId,
        int threadCount,
        IProgress<ModelProgress>? progress,
        CancellationToken cancellationToken = default);

    Task<Transcript> RecognizeAsync(
        AudioClip audio,
        InputLanguage language,
        CancellationToken cancellationToken = default);
}
