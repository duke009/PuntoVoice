using PuntoVoice.Core;

namespace PuntoVoice.Application.Abstractions;

public sealed class SpeechPreviewEventArgs : EventArgs
{
    public SpeechPreviewEventArgs(string text)
    {
        Text = text ?? string.Empty;
    }

    public string Text { get; }
}

public interface IStreamingSpeechSession : IAsyncDisposable
{
    event EventHandler<SpeechPreviewEventArgs>? PreviewChanged;

    void Push(float[] samples);

    Task<Transcript> FinishAsync(CancellationToken cancellationToken = default);
}
