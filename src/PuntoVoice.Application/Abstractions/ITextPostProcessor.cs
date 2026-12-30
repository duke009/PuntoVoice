using PuntoVoice.Core;

namespace PuntoVoice.Application.Abstractions;

public interface ITextPostProcessor : IAsyncDisposable
{
    bool IsAvailable { get; }

    Task EnsureReadyAsync(
        InputLanguage language,
        IProgress<ModelProgress>? progress,
        CancellationToken cancellationToken = default);

    Task<string> CorrectAsync(
        string text,
        InputLanguage language,
        CancellationToken cancellationToken = default);
}
