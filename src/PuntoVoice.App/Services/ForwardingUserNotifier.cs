namespace PuntoVoice.App.Services;

internal sealed class ForwardingUserNotifier : PuntoVoice.Application.Abstractions.IUserNotifier
{
    private volatile Action<PuntoVoice.Core.UserNotification>? _handler;

    public void SetHandler(Action<PuntoVoice.Core.UserNotification> handler)
    {
        _handler = handler ?? throw new ArgumentNullException(nameof(handler));
    }

    public void Notify(PuntoVoice.Core.UserNotification notification)
    {
        _handler?.Invoke(notification);
    }
}
