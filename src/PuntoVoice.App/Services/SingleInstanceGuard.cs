namespace PuntoVoice.App.Services;

internal sealed class SingleInstanceGuard : IDisposable
{
    private const string MutexName = @"Local\PuntoVoice.SingleInstance.7F1E6B1D";
    private const string ShowSettingsEventName = @"Local\PuntoVoice.ShowSettings.7F1E6B1D";

    private readonly Mutex _mutex;
    private readonly EventWaitHandle _showSettingsEvent;
    private RegisteredWaitHandle? _registeredWait;
    private bool _disposed;

    public SingleInstanceGuard()
    {
        _mutex = new Mutex(initiallyOwned: false, MutexName, out _);
        try
        {
            IsFirstInstance = _mutex.WaitOne(0);
        }
        catch (AbandonedMutexException)
        {
            // Предыдущий экземпляр был аварийно завершён — владение мьютексом перешло к нам.
            IsFirstInstance = true;
        }

        try
        {
            _showSettingsEvent = new EventWaitHandle(false, EventResetMode.AutoReset, ShowSettingsEventName);
        }
        catch (UnauthorizedAccessException)
        {
            _showSettingsEvent = new EventWaitHandle(false, EventResetMode.AutoReset);
        }
    }

    public bool IsFirstInstance { get; }

    public void SignalExistingInstance()
    {
        try
        {
            _showSettingsEvent.Set();
        }
        catch
        {
        }
    }

    public void StartListening(Action onShowSettings)
    {
        if (!IsFirstInstance || _disposed)
        {
            return;
        }

        _registeredWait = ThreadPool.RegisterWaitForSingleObject(
            _showSettingsEvent,
            (_, _) =>
            {
                try
                {
                    onShowSettings();
                }
                catch
                {
                }
            },
            state: null,
            millisecondsTimeOutInterval: Timeout.Infinite,
            executeOnlyOnce: false);
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _registeredWait?.Unregister(null);
        _showSettingsEvent.Dispose();

        if (IsFirstInstance)
        {
            try
            {
                _mutex.ReleaseMutex();
            }
            catch
            {
            }
        }

        _mutex.Dispose();
    }
}
