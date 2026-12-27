using PuntoVoice.Core;

namespace PuntoVoice.Application.Abstractions;

public interface ISpeechRecognizer : IAsyncDisposable
{
    bool IsReady { get; }

    string RuntimeDescription { get; }

    Task InitializeAsync(
        string modelId,
        int threadCount,
        bool useGpu,
        IProgress<ModelProgress>? progress,
        CancellationToken cancellationToken = default);

    Task<Transcript> RecognizeAsync(
        AudioClip audio,
        InputLanguage language,
        CancellationToken cancellationToken = default);
}
