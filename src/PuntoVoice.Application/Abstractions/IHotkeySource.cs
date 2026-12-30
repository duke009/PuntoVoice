using PuntoVoice.Core;

namespace PuntoVoice.Application.Abstractions;

public interface IHotkeySource : IDisposable
{
    event EventHandler<HotkeyPressedEventArgs>? Pressed;

    event EventHandler<HotkeyReleasedEventArgs>? Released;

    event EventHandler? Canceled;

    event EventHandler<HotkeySkipAiChangedEventArgs>? SkipAiChanged;

    void Start();
}

public sealed class HotkeyPressedEventArgs : EventArgs
{
    public HotkeyPressedEventArgs(InputLanguage language)
    {
        Language = language;
    }

    public InputLanguage Language { get; }
}

public sealed class HotkeyReleasedEventArgs : EventArgs
{
    public HotkeyReleasedEventArgs(bool skipTextPostProcessing)
    {
        SkipTextPostProcessing = skipTextPostProcessing;
    }

    public bool SkipTextPostProcessing { get; }
}

public sealed class HotkeySkipAiChangedEventArgs : EventArgs
{
    public HotkeySkipAiChangedEventArgs(bool skipTextPostProcessing)
    {
        SkipTextPostProcessing = skipTextPostProcessing;
    }

    public bool SkipTextPostProcessing { get; }
}
