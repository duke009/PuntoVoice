using PuntoVoice.Core;

namespace PuntoVoice.Application.Abstractions;

public interface IKeyboardLayoutProvider
{
    InputLanguage GetForegroundLanguage();
}
