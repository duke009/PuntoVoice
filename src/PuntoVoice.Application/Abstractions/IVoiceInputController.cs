using PuntoVoice.Core;

namespace PuntoVoice.Application.Abstractions;

public interface IVoiceInputController : IAsyncDisposable
{
    VoiceInputState State { get; }

    bool IsReady { get; }

    AppSettings CurrentSettings { get; }

    event EventHandler<VoiceInputStateChangedEventArgs>? StateChanged;

    event EventHandler<ModelProgressEventArgs>? ProgressChanged;

    event EventHandler<SpeechPreviewEventArgs>? PreviewChanged;

    Task InitializeAsync(CancellationToken cancellationToken = default);

    ValueTask<bool> PressAsync(InputLanguage language, CancellationToken cancellationToken = default);

    ValueTask ReleaseAsync(bool skipTextPostProcessing = false);

    ValueTask CancelAsync();

    ValueTask CancelRecordingAsync();

    Task UpdateSettingsAsync(AppSettings settings, CancellationToken cancellationToken = default);

    Task ReloadRecognizerAsync(CancellationToken cancellationToken = default);
}

public sealed class VoiceInputStateChangedEventArgs : EventArgs
{
    public VoiceInputStateChangedEventArgs(VoiceInputState state, InputLanguage? language)
    {
        State = state;
        Language = language;
    }

    public VoiceInputState State { get; }

    public InputLanguage? Language { get; }
}

public sealed class ModelProgressEventArgs : EventArgs
{
    public ModelProgressEventArgs(ModelProgress progress)
    {
        Progress = progress;
    }

    public ModelProgress Progress { get; }
}
