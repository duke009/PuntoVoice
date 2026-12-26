namespace PuntoVoice.Core;

public enum NotificationSeverity
{
    Info = 0,
    Success = 1,
    Warning = 2,
    Error = 3
}

public sealed record UserNotification(
    string Message,
    NotificationSeverity Severity = NotificationSeverity.Info,
    bool ShowBalloon = true);

public sealed record AudioDeviceInfo(int Number, string Name);
