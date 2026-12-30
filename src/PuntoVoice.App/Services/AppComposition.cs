using PuntoVoice.Application;
using PuntoVoice.Application.Abstractions;
using PuntoVoice.Core;
using PuntoVoice.Infrastructure;
using PuntoVoice.Infrastructure.Audio;
using PuntoVoice.Infrastructure.Input;
using PuntoVoice.Infrastructure.Logging;
using PuntoVoice.Infrastructure.PostProcessing;
using PuntoVoice.Infrastructure.Settings;
using PuntoVoice.Infrastructure.Speech;
using PuntoVoice.Infrastructure.Startup;

namespace PuntoVoice.App.Services;

internal sealed class AppComposition : IDisposable
{
    private readonly RollingFileLogger _fileLogger;
    private int _disposed;

    public AppComposition()
    {
        Paths = new AppPaths();
        Paths.EnsureDirectories();

        _fileLogger = new RollingFileLogger(Paths.LogsDirectory);
        Logger = _fileLogger;
        Logger.Info($"PuntoVoice запускается. Каталог данных: {Paths.BaseDirectory}");

        SettingsStore = new JsonSettingsStore(Paths.SettingsFile, Logger);
        ModelCatalog = new TinyAsrModelCatalog();
        ModelManager = new TinyAsrModelManager(Paths.ModelsDirectory, ModelCatalog, Logger);
        Recognizer = new TinyAsrSpeechRecognizer(ModelCatalog, ModelManager, Logger);
        Recorder = new WaveInAudioRecorder(Logger);
        TextInjector = new WindowsTextInjector(Logger);
        TextModelCatalog = new TextModelCatalog();
        TextModelManager = new TextModelManager(Paths.TextModelsDirectory, TextModelCatalog, Logger);
        TextPostProcessor = new LlamaTextPostProcessor(TextModelCatalog, TextModelManager, Logger);
        LayoutProvider = new KeyboardLayoutService();
        DeviceCatalog = new WaveInAudioDeviceCatalog(Logger);
        HotkeySource = new PushToTalkHotkeySource(LayoutProvider, Logger);

        string executablePath = Environment.ProcessPath ?? string.Empty;
        StartupManager = new RegistryStartupManager(executablePath, Logger);

        Notifier = new ForwardingUserNotifier();
        Controller = new VoiceInputController(
            Recorder,
            Recognizer,
            TextInjector,
            TextPostProcessor,
            SettingsStore,
            Notifier,
            Logger);
    }

    public AppPaths Paths { get; }

    public IAppLogger Logger { get; }

    public ISettingsStore SettingsStore { get; }

    public TinyAsrModelCatalog ModelCatalog { get; }

    public TinyAsrModelManager ModelManager { get; }

    public TinyAsrSpeechRecognizer Recognizer { get; }

    public WaveInAudioRecorder Recorder { get; }

    public WindowsTextInjector TextInjector { get; }

    public TextModelCatalog TextModelCatalog { get; }

    public TextModelManager TextModelManager { get; }

    public LlamaTextPostProcessor TextPostProcessor { get; }

    public KeyboardLayoutService LayoutProvider { get; }

    public WaveInAudioDeviceCatalog DeviceCatalog { get; }

    public PushToTalkHotkeySource HotkeySource { get; }

    public RegistryStartupManager StartupManager { get; }

    public ForwardingUserNotifier Notifier { get; }

    public VoiceInputController Controller { get; }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        try
        {
            HotkeySource.Dispose();
        }
        catch (Exception ex)
        {
            Logger.Warn("Ошибка остановки клавиатурного хука.", ex);
        }

        try
        {
            Controller.DisposeAsync().AsTask().GetAwaiter().GetResult();
        }
        catch (Exception ex)
        {
            Logger.Warn("Ошибка остановки контроллера голосового ввода.", ex);
        }

        try
        {
            ModelManager.Dispose();
        }
        catch (Exception ex)
        {
            Logger.Warn("Ошибка освобождения менеджера моделей.", ex);
        }

        try
        {
            TextModelManager.Dispose();
        }
        catch (Exception ex)
        {
            Logger.Warn("Ошибка освобождения менеджера текстовых ИИ-моделей.", ex);
        }

        Logger.Info("PuntoVoice остановлен.");
        _fileLogger.Dispose();
    }
}
