using System.Globalization;
using System.Text;
using PuntoVoice.Application.Abstractions;

namespace PuntoVoice.Infrastructure.Logging;

public sealed class RollingFileLogger : IAppLogger, IDisposable
{
    private const long MaxFileBytes = 2 * 1024 * 1024;
    private const int MaxArchivedFiles = 4;

    private readonly string _logDirectory;
    private readonly string _currentLogPath;
    private readonly object _sync = new();
    private bool _disposed;

    public RollingFileLogger(string logDirectory)
    {
        _logDirectory = logDirectory ?? throw new ArgumentNullException(nameof(logDirectory));
        _currentLogPath = Path.Combine(_logDirectory, "puntovoice.log");

        try
        {
            Directory.CreateDirectory(_logDirectory);
        }
        catch
        {
        }
    }

    public void Info(string message) => Write("INFO", message, null);

    public void Warn(string message, Exception? exception = null) => Write("WARN", message, exception);

    public void Error(string message, Exception? exception = null) => Write("ERROR", message, exception);

    public void Dispose()
    {
        lock (_sync)
        {
            _disposed = true;
        }
    }

    private void Write(string level, string message, Exception? exception)
    {
        lock (_sync)
        {
            if (_disposed)
            {
                return;
            }

            try
            {
                Directory.CreateDirectory(_logDirectory);
                RollIfNeeded();

                var builder = new StringBuilder();
                builder.Append('[')
                    .Append(DateTimeOffset.Now.ToString("yyyy-MM-dd HH:mm:ss.fff", CultureInfo.InvariantCulture))
                    .Append("] [")
                    .Append(level)
                    .Append("] ")
                    .AppendLine(message);

                if (exception is not null)
                {
                    builder.AppendLine(exception.ToString());
                }

                File.AppendAllText(_currentLogPath, builder.ToString(), Encoding.UTF8);
            }
            catch
            {
                // Журналирование не должно ронять приложение.
            }
        }
    }

    private void RollIfNeeded()
    {
        var current = new FileInfo(_currentLogPath);
        if (!current.Exists || current.Length < MaxFileBytes)
        {
            return;
        }

        string oldest = GetArchivePath(MaxArchivedFiles);
        if (File.Exists(oldest))
        {
            File.Delete(oldest);
        }

        for (int index = MaxArchivedFiles - 1; index >= 1; index--)
        {
            string source = GetArchivePath(index);
            string destination = GetArchivePath(index + 1);
            if (File.Exists(source))
            {
                File.Move(source, destination, overwrite: true);
            }
        }

        File.Move(_currentLogPath, GetArchivePath(1), overwrite: true);
    }

    private string GetArchivePath(int index) => Path.Combine(_logDirectory, $"puntovoice.{index}.log");
}
