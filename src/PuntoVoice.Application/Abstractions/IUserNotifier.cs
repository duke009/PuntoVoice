using PuntoVoice.Core;

namespace PuntoVoice.Application.Abstractions;

public interface IUserNotifier
{
    void Notify(UserNotification notification);
}
