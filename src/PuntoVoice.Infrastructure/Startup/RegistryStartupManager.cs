using Microsoft.Win32;
using PuntoVoice.Application.Abstractions;

namespace PuntoVoice.Infrastructure.Startup;

public sealed class RegistryStartupManager : IStartupManager
{
    private const string RunKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string ValueName = "PuntoVoice";

    private readonly string _executablePath;
    private readonly IAppLogger _logger;

    public RegistryStartupManager(string executablePath, IAppLogger logger)
    {
        _executablePath = executablePath ?? throw new ArgumentNullException(nameof(executablePath));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    public bool IsEnabled
    {
        get
        {
            try
            {
                using RegistryKey? key = Registry.CurrentUser.OpenSubKey(RunKeyPath, writable: false);
                return key?.GetValue(ValueName) is string value && !string.IsNullOrWhiteSpace(value);
            }
            catch (Exception ex)
            {
                _logger.Warn("Не удалось прочитать состояние автозапуска.", ex);
                return false;
            }
        }
    }

    public void SetEnabled(bool enabled)
    {
        try
        {
            using RegistryKey key = Registry.CurrentUser.CreateSubKey(RunKeyPath, writable: true)
                ?? throw new InvalidOperationException("Не удалось открыть раздел реестра автозапуска.");

            if (enabled)
            {
                key.SetValue(ValueName, $"\"{_executablePath}\"", RegistryValueKind.String);
                _logger.Info($"Автозапуск включён: {_executablePath}");
            }
            else
            {
                key.DeleteValue(ValueName, throwOnMissingValue: false);
                _logger.Info("Автозапуск выключен.");
            }
        }
        catch (Exception ex) when (ex is not InvalidOperationException)
        {
            throw new InvalidOperationException("Не удалось изменить автозапуск в реестре Windows: " + ex.Message, ex);
        }
    }
}
