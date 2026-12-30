using PuntoVoice.Core;

namespace PuntoVoice.Application.Abstractions;

public interface ITextInjector
{
    Task InjectAsync(string text, InjectionMode mode, CancellationToken cancellationToken = default);

    Task PressEnterAsync(CancellationToken cancellationToken = default);
}
