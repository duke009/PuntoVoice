using PuntoVoice.Core;

namespace PuntoVoice.Application.Abstractions;

public interface IHotkeySource : IDisposable
{
    event EventHandler<HotkeyPressedEventArgs>? Pressed;

    event EventHandler? Released;

    event EventHandler? Canceled;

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
