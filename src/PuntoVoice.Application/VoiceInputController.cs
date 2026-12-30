using System.Diagnostics;
using System.Threading.Channels;
using PuntoVoice.Application.Abstractions;
using PuntoVoice.Core;

namespace PuntoVoice.Application;

public sealed class VoiceInputController : IVoiceInputController
{
    private enum CommandKind
    {
        Press,
        Release,
        Cancel,
        CancelRecording
    }

    private sealed record Command(
        CommandKind Kind,
        InputLanguage Language = InputLanguage.English,
        TaskCompletionSource<bool>? Completion = null,
        bool SkipPostProcessing = false);

    private readonly IAudioRecorder _audioRecorder;
    private readonly ISpeechRecognizer _speechRecognizer;
    private readonly ITextInjector _textInjector;
    private readonly ITextPostProcessor _textPostProcessor;
    private readonly ISettingsStore _settingsStore;
    private readonly IUserNotifier _notifier;
    private readonly IAppLogger _logger;

    private readonly Channel<Command> _commands;
    private readonly Task _commandLoop;
    private readonly CancellationTokenSource _lifetimeCts = new();
    private readonly SemaphoreSlim _recognitionGate = new(1, 1);
    private readonly SemaphoreSlim _settingsGate = new(1, 1);

    private AppSettings _settings = new AppSettings().Normalize();
    private CancellationTokenSource? _sessionCts;
    private IStreamingSpeechSession? _streamingSession;
    private string _lastPreviewText = string.Empty;
    private InputLanguage? _activeLanguage;
    private int _state = (int)VoiceInputState.Idle;
    private volatile bool _ready;
    private volatile bool _recognizerInitializing;
    private int _disposed;

    public VoiceInputController(
        IAudioRecorder audioRecorder,
        ISpeechRecognizer speechRecognizer,
        ITextInjector textInjector,
        ITextPostProcessor textPostProcessor,
        ISettingsStore settingsStore,
        IUserNotifier notifier,
        IAppLogger logger)
    {
        _audioRecorder = audioRecorder ?? throw new ArgumentNullException(nameof(audioRecorder));
        _speechRecognizer = speechRecognizer ?? throw new ArgumentNullException(nameof(speechRecognizer));
        _textInjector = textInjector ?? throw new ArgumentNullException(nameof(textInjector));
        _textPostProcessor = textPostProcessor ?? throw new ArgumentNullException(nameof(textPostProcessor));
        _settingsStore = settingsStore ?? throw new ArgumentNullException(nameof(settingsStore));
        _notifier = notifier ?? throw new ArgumentNullException(nameof(notifier));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _audioRecorder.AudioDataAvailable += OnAudioDataAvailable;

        _commands = Channel.CreateUnbounded<Command>(new UnboundedChannelOptions
        {
            SingleReader = true,
            SingleWriter = false,
            AllowSynchronousContinuations = false
        });

        _commandLoop = Task.Run(CommandLoopAsync);
    }

    public VoiceInputState State => (VoiceInputState)Volatile.Read(ref _state);

    public bool IsReady => _ready && !_recognizerInitializing && _speechRecognizer.IsReady;

    public AppSettings CurrentSettings => Volatile.Read(ref _settings);

    public event EventHandler<VoiceInputStateChangedEventArgs>? StateChanged;

    public event EventHandler<ModelProgressEventArgs>? ProgressChanged;

    public event EventHandler<SpeechPreviewEventArgs>? PreviewChanged;

    public async Task InitializeAsync(CancellationToken cancellationToken = default)
    {
        ThrowIfDisposed();

        try
        {
            AppSettings loaded = await _settingsStore.LoadAsync(cancellationToken).ConfigureAwait(false);
            Volatile.Write(ref _settings, loaded.Normalize());
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.Warn("Не удалось загрузить настройки, используются значения по умолчанию.", ex);
            Volatile.Write(ref _settings, new AppSettings().Normalize());
        }

        await ReloadRecognizerCoreAsync(cancellationToken).ConfigureAwait(false);
    }

    public async ValueTask<bool> PressAsync(InputLanguage language, CancellationToken cancellationToken = default)
    {
        if (Volatile.Read(ref _disposed) != 0)
        {
            return false;
        }

        if (State != VoiceInputState.Idle)
        {
            Notify(new UserNotification(
                "PuntoVoice ещё обрабатывает предыдущую запись — подождите секунду.",
                NotificationSeverity.Info,
                ShowBalloon: false));
            return false;
        }

        var completion = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        if (!_commands.Writer.TryWrite(new Command(CommandKind.Press, language, completion)))
        {
            return false;
        }

        CancellationTokenRegistration registration = cancellationToken.CanBeCanceled
            ? cancellationToken.Register(static state => ((TaskCompletionSource<bool>)state!).TrySetCanceled(), completion)
            : default;

        using (registration)
        {
            return await completion.Task.ConfigureAwait(false);
        }
    }

    public ValueTask ReleaseAsync(bool skipTextPostProcessing = false)
    {
        if (Volatile.Read(ref _disposed) == 0)
        {
            _commands.Writer.TryWrite(new Command(
                CommandKind.Release,
                SkipPostProcessing: skipTextPostProcessing));
        }

        return default;
    }

    public ValueTask CancelAsync()
    {
        if (Volatile.Read(ref _disposed) != 0)
        {
            return default;
        }

        CancelActiveSession();
        _commands.Writer.TryWrite(new Command(CommandKind.Cancel));
        return default;
    }

    public ValueTask CancelRecordingAsync()
    {
        if (Volatile.Read(ref _disposed) == 0)
        {
            _commands.Writer.TryWrite(new Command(CommandKind.CancelRecording));
        }

        return default;
    }

    public async Task UpdateSettingsAsync(AppSettings settings, CancellationToken cancellationToken = default)
    {
        ThrowIfDisposed();
        ArgumentNullException.ThrowIfNull(settings);

        await _settingsGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            AppSettings normalized = settings.Normalize();
            AppSettings previous = CurrentSettings;

            await _settingsStore.SaveAsync(normalized, cancellationToken).ConfigureAwait(false);
            Volatile.Write(ref _settings, normalized);

            bool threadsChanged = ResolveThreadCount(previous) != ResolveThreadCount(normalized);
            _logger.Info("Настройки сохранены.");

            if (threadsChanged)
            {
                await ReloadRecognizerCoreAsync(cancellationToken).ConfigureAwait(false);
            }
        }
        finally
        {
            _settingsGate.Release();
        }
    }

    public async Task ReloadRecognizerAsync(CancellationToken cancellationToken = default)
    {
        ThrowIfDisposed();
        await ReloadRecognizerCoreAsync(cancellationToken).ConfigureAwait(false);
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        CancelActiveSession();
        _commands.Writer.TryComplete();
        _lifetimeCts.Cancel();

        try
        {
            await _commandLoop.WaitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
            _logger.Warn("Не удалось дождаться завершения обработчика голосового ввода за 5 секунд.");
        }
        catch (Exception ex)
        {
            _logger.Warn("Цикл обработки завершился с ошибкой при остановке.", ex);
        }

        try
        {
            if (_audioRecorder.IsRecording)
            {
                await _audioRecorder.StopAsync(CancellationToken.None).ConfigureAwait(false);
            }
        }
        catch (Exception ex)
        {
            _logger.Warn("Ошибка остановки записи при выходе.", ex);
        }

        ResetSession();
        _audioRecorder.AudioDataAvailable -= OnAudioDataAvailable;

        try
        {
            await _audioRecorder.DisposeAsync().ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _logger.Warn("Ошибка освобождения аудиорекордера.", ex);
        }

        try
        {
            await _speechRecognizer.DisposeAsync().ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _logger.Warn("Ошибка освобождения распознавателя.", ex);
        }

        try
        {
            await _textPostProcessor.DisposeAsync().ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _logger.Warn("Ошибка освобождения ИИ-постобработки текста.", ex);
        }

        _recognitionGate.Dispose();
        _settingsGate.Dispose();
        _lifetimeCts.Dispose();
    }

    private async Task CommandLoopAsync()
    {
        try
        {
            await foreach (Command command in _commands.Reader.ReadAllAsync(_lifetimeCts.Token).ConfigureAwait(false))
            {
                try
                {
                    switch (command.Kind)
                    {
                        case CommandKind.Press:
                            await HandlePressAsync(command.Language, command.Completion).ConfigureAwait(false);
                            break;
                        case CommandKind.Release:
                            await HandleReleaseAsync(command.SkipPostProcessing).ConfigureAwait(false);
                            break;
                        case CommandKind.Cancel:
                            await HandleCancelAsync().ConfigureAwait(false);
                            break;
                        case CommandKind.CancelRecording:
                            await HandleCancelRecordingAsync().ConfigureAwait(false);
                            break;
                    }
                }
                catch (OperationCanceledException) when (_lifetimeCts.IsCancellationRequested)
                {
                    command.Completion?.TrySetResult(false);
                    await SafeResetToIdleAsync().ConfigureAwait(false);
                    break;
                }
                catch (Exception ex)
                {
                    _logger.Error("Непредвиденная ошибка в цикле обработки голосового ввода.", ex);
                    command.Completion?.TrySetResult(false);
                    await SafeResetToIdleAsync().ConfigureAwait(false);
                    Notify(new UserNotification(
                        "Внутренняя ошибка PuntoVoice. Подробности — в журнале.",
                        NotificationSeverity.Error));
                }
            }
        }
        catch (OperationCanceledException) when (_lifetimeCts.IsCancellationRequested)
        {
        }
    }

    private async Task HandlePressAsync(InputLanguage language, TaskCompletionSource<bool>? completion)
    {
        if (State != VoiceInputState.Idle)
        {
            Notify(new UserNotification(
                "PuntoVoice ещё обрабатывает предыдущую запись — подождите секунду.",
                NotificationSeverity.Info,
                ShowBalloon: false));
            completion?.TrySetResult(false);
            return;
        }

        if (!_ready || !_speechRecognizer.IsReady)
        {
            if (_recognizerInitializing)
            {
                Notify(new UserNotification(
                    "Модель распознавания ещё загружается. Попробуйте через несколько секунд.",
                    NotificationSeverity.Info,
                    ShowBalloon: false));
            }
            else
            {
                Notify(new UserNotification(
                    "Модель распознавания не загружена. В меню PuntoVoice в трее выберите «Перезагрузить модель распознавания».",
                    NotificationSeverity.Warning));
            }

            completion?.TrySetResult(false);
            return;
        }

        AppSettings settings = CurrentSettings;
        var sessionCts = CancellationTokenSource.CreateLinkedTokenSource(_lifetimeCts.Token);
        Volatile.Write(ref _sessionCts, sessionCts);
        _activeLanguage = language;
        Volatile.Write(ref _lastPreviewText, string.Empty);
        SetState(VoiceInputState.Recording, language);

        try
        {
            IStreamingSpeechSession? streaming = await _speechRecognizer
                .StartStreamingAsync(language, sessionCts.Token)
                .ConfigureAwait(false);
            if (streaming is not null)
            {
                streaming.PreviewChanged += OnStreamingPreviewChanged;
                Volatile.Write(ref _streamingSession, streaming);
                _logger.Info("Потоковое распознавание TinyASR запущено — доступен живой предпросмотр текста.");
            }
        }
        catch (Exception ex)
        {
            _logger.Warn("Не удалось запустить потоковый предпросмотр; используется обычное распознавание.", ex);
        }

        try
        {
            await _audioRecorder.StartAsync(settings.InputDeviceNumber, sessionCts.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            _logger.Info("Запуск записи отменён.");
            ResetSession();
            SetState(VoiceInputState.Idle, null);
            completion?.TrySetResult(false);
            return;
        }
        catch (Exception ex)
        {
            _logger.Error("Не удалось начать запись с микрофона.", ex);
            ResetSession();
            SetState(VoiceInputState.Idle, null);
            Notify(new UserNotification(
                "Не удалось открыть микрофон: " + ex.Message,
                NotificationSeverity.Error));
            completion?.TrySetResult(false);
            return;
        }

        _logger.Info($"Запись началась: язык {language.ToShortLabel()} ({language.ToDisplayName()}), устройство {settings.InputDeviceNumber}.");
        completion?.TrySetResult(true);
    }

    private async Task HandleReleaseAsync(bool skipTextPostProcessing)
    {
        if (State != VoiceInputState.Recording)
        {
            return;
        }

        CancellationTokenSource? sessionCts = Volatile.Read(ref _sessionCts);
        if (sessionCts is null)
        {
            SetState(VoiceInputState.Idle, null);
            return;
        }

        AppSettings settings = CurrentSettings;
        InputLanguage language = _activeLanguage ?? InputLanguage.English;

        AudioClip clip;
        try
        {
            clip = await _audioRecorder.StopAsync(CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _logger.Error("Ошибка при остановке записи.", ex);
            ResetSession();
            SetState(VoiceInputState.Idle, null);
            Notify(new UserNotification(
                "Не удалось завершить запись звука: " + ex.Message,
                NotificationSeverity.Error));
            return;
        }

        if (sessionCts.IsCancellationRequested)
        {
            _logger.Info("Запись отменена.");
            ResetSession();
            SetState(VoiceInputState.Idle, null);
            return;
        }

        if (clip.Duration.TotalMilliseconds < settings.MinRecordingDurationMs)
        {
            _logger.Info($"Слишком короткая запись: {clip.Duration.TotalMilliseconds:F0} мс (минимум {settings.MinRecordingDurationMs} мс).");
            ResetSession();
            SetState(VoiceInputState.Idle, null);
            Notify(new UserNotification(
                "Слишком коротко. Удерживайте Shift+Space, пока говорите, и отпустите, когда закончите.",
                NotificationSeverity.Info,
                ShowBalloon: false));
            return;
        }

        if (settings.SilenceRmsThreshold > 0 && clip.IsSilent(settings.SilenceRmsThreshold))
        {
            _logger.Info($"Тишина в записи: RMS={clip.Rms:F5} ниже порога {settings.SilenceRmsThreshold:F5}.");
            ResetSession();
            SetState(VoiceInputState.Idle, null);
            Notify(new UserNotification(
                "Ничего не слышно. Проверьте выбранный микрофон.",
                NotificationSeverity.Warning));
            return;
        }

        SetState(VoiceInputState.Recognizing, language);

        long startedAt = Stopwatch.GetTimestamp();
        Transcript transcript;
        try
        {
            IStreamingSpeechSession? streaming = Interlocked.Exchange(ref _streamingSession, null);
            if (streaming is not null)
            {
                streaming.PreviewChanged -= OnStreamingPreviewChanged;
                try
                {
                    await streaming.DisposeAsync().ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    _logger.Warn("Ошибка освобождения потоковой сессии TinyASR.", ex);
                }
            }

            transcript = await _speechRecognizer.RecognizeAsync(clip, language, sessionCts.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            _logger.Info("Распознавание отменено.");
            ResetSession();
            SetState(VoiceInputState.Idle, null);
            return;
        }
        catch (Exception ex)
        {
            _logger.Error("Ошибка распознавания речи.", ex);
            ResetSession();
            SetState(VoiceInputState.Idle, null);
            Notify(new UserNotification(
                "Ошибка распознавания: " + ex.Message,
                NotificationSeverity.Error));
            return;
        }

        double recognitionMs = Stopwatch.GetElapsedTime(startedAt).TotalMilliseconds;
        if (string.IsNullOrWhiteSpace(transcript.Text))
        {
            string previewFallback = Volatile.Read(ref _lastPreviewText);
            if (!string.IsNullOrWhiteSpace(previewFallback))
            {
                _logger.Warn("Финальный проход TinyASR не вернул текст — использую текст живого предпросмотра.");
                transcript = new Transcript(previewFallback, language);
            }
        }

        string text = TranscriptFormatter.Format(transcript.Text, settings.AppendTrailingSpace);

        if (text.Length == 0)
        {
            _logger.Info($"Речь не распознана (язык {language.ToShortLabel()}, аудио {clip.Duration.TotalSeconds:F2} с).");
            ResetSession();
            SetState(VoiceInputState.Idle, null);
            Notify(new UserNotification(
                "Речь не распознана. Попробуйте сказать ещё раз чуть громче.",
                NotificationSeverity.Warning,
                ShowBalloon: false));
            return;
        }

        if (sessionCts.IsCancellationRequested)
        {
            ResetSession();
            SetState(VoiceInputState.Idle, null);
            return;
        }

        if (skipTextPostProcessing)
        {
            if (settings.UseTextPostProcessing)
            {
                _logger.Info("ИИ-улучшение текста пропущено: при отпускании удерживался Ctrl.");
            }
        }
        else if (ShouldPostProcess(settings, text))
        {
            SetState(VoiceInputState.Polishing, language);
            string trimmed = text.Trim();
            try
            {
                var progress = new DelegateProgress<ModelProgress>(RaiseProgress);
                await _textPostProcessor
                    .EnsureReadyAsync(language, progress, sessionCts.Token)
                    .ConfigureAwait(false);

                using var polishCts = CancellationTokenSource.CreateLinkedTokenSource(sessionCts.Token);
                polishCts.CancelAfter(settings.TextPostProcessingTimeoutMs);

                string candidate = await _textPostProcessor
                    .CorrectAsync(trimmed, language, polishCts.Token)
                    .ConfigureAwait(false);

                CorrectionDecision decision = TextCorrectionGuard.Validate(trimmed, candidate, language);
                if (decision.Accepted)
                {
                    text = TranscriptFormatter.Format(decision.Text, settings.AppendTrailingSpace);
                    _logger.Info($"ИИ-улучшение текста применено: {trimmed.Length} -> {text.Trim().Length} символов.");
                }
                else
                {
                    _logger.Info($"ИИ-улучшение текста отклонено ({decision.Reason}) — вставлен исходный текст.");
                }
            }
            catch (OperationCanceledException) when (sessionCts.IsCancellationRequested)
            {
                _logger.Info("ИИ-улучшение текста отменено.");
                ResetSession();
                SetState(VoiceInputState.Idle, null);
                return;
            }
            catch (OperationCanceledException)
            {
                _logger.Warn(
                    $"ИИ-улучшение текста не успело за {settings.TextPostProcessingTimeoutMs} мс — вставлен исходный текст.");
            }
            catch (Exception ex)
            {
                _logger.Error("Ошибка ИИ-улучшения текста — вставлен исходный текст.", ex);
                Notify(new UserNotification(
                    "Не удалось улучшить текст с помощью ИИ — вставлен исходный вариант.",
                    NotificationSeverity.Warning));
            }

            if (sessionCts.IsCancellationRequested)
            {
                ResetSession();
                SetState(VoiceInputState.Idle, null);
                return;
            }
        }

        SetState(VoiceInputState.Injecting, language);

        try
        {
            await _textInjector.InjectAsync(text, settings.InjectionMode, sessionCts.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            _logger.Info("Вставка текста отменена.");
            ResetSession();
            SetState(VoiceInputState.Idle, null);
            return;
        }
        catch (Exception ex)
        {
            _logger.Error("Не удалось вставить распознанный текст.", ex);
            ResetSession();
            SetState(VoiceInputState.Idle, null);
            Notify(new UserNotification(
                "Не удалось вставить текст: " + ex.Message,
                NotificationSeverity.Error));
            return;
        }

        if (settings.PressEnterAfterInsert)
        {
            try
            {
                await _textInjector.PressEnterAsync(sessionCts.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                _logger.Info("Нажатие Enter отменено.");
                ResetSession();
                SetState(VoiceInputState.Idle, null);
                return;
            }
            catch (Exception ex)
            {
                _logger.Warn("Текст вставлен, но не удалось нажать Enter.", ex);
                Notify(new UserNotification(
                    "Текст вставлен, но Enter нажать не удалось: " + ex.Message,
                    NotificationSeverity.Warning));
            }
        }

        _logger.Info(
            $"Готово: язык={language.ToShortLabel()}, аудио={clip.Duration.TotalSeconds:F2} с, " +
            $"распознавание={recognitionMs:F0} мс, символов={text.Length}, режим={settings.InjectionMode}.");

        ResetSession();
        SetState(VoiceInputState.Idle, null);
    }

    private bool ShouldPostProcess(AppSettings settings, string formattedText) =>
        settings.UseTextPostProcessing
        && settings.UseGpu
        && _textPostProcessor.IsAvailable
        && TextCorrectionGuard.CountWords(formattedText) >= 4;

    private async Task HandleCancelAsync()
    {
        VoiceInputState state = State;

        if (state == VoiceInputState.Recording)
        {
            try
            {
                await _audioRecorder.StopAsync(CancellationToken.None).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                _logger.Warn("Ошибка остановки записи при отмене.", ex);
            }

            ResetSession();
            SetState(VoiceInputState.Idle, null);
            _logger.Info("Запись отменена пользователем.");
        }
        else if (state == VoiceInputState.Idle)
        {
            ResetSession();
        }
    }

    private async Task HandleCancelRecordingAsync()
    {
        if (State != VoiceInputState.Recording)
        {
            // Запись уже не идёт (например, предыдущая сессия распознаётся) — ничего не отменяем.
            return;
        }

        try
        {
            await _audioRecorder.StopAsync(CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _logger.Warn("Ошибка остановки записи при отмене короткого нажатия.", ex);
        }

        ResetSession();
        SetState(VoiceInputState.Idle, null);
        _logger.Info("Запись отменена (короткое нажатие Shift+Space).");
    }

    private async Task ReloadRecognizerCoreAsync(CancellationToken cancellationToken)
    {
        await _recognitionGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            _recognizerInitializing = true;
            _ready = false;

            AppSettings settings = CurrentSettings;
            int threads = ResolveThreadCount(settings);

            using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _lifetimeCts.Token);
            _logger.Info($"Инициализация распознавателя TinyASR, потоков {threads}.");

            try
            {
                var progress = new DelegateProgress<ModelProgress>(RaiseProgress);
                await _speechRecognizer
                    .InitializeAsync(threads, progress, linkedCts.Token)
                    .ConfigureAwait(false);
                _recognizerInitializing = false;
                _ready = true;
                string device = _speechRecognizer.RuntimeDescription;
                _logger.Info($"Распознаватель готов: {device}.");
                Notify(new UserNotification(
                    $"Модель распознавания готова ({device}). Удерживайте Shift+Space и говорите.",
                    NotificationSeverity.Success));
            }
            catch (OperationCanceledException) when (linkedCts.IsCancellationRequested)
            {
                _logger.Info("Инициализация распознавателя отменена.");
            }
            catch (Exception ex)
            {
                _ready = false;
                _logger.Error("Не удалось инициализировать распознаватель TinyASR.", ex);
                Notify(new UserNotification(
                    "Не удалось загрузить модель распознавания: " + ex.Message,
                    NotificationSeverity.Error));
            }
            finally
            {
                _recognizerInitializing = false;
            }
        }
        finally
        {
            _recognitionGate.Release();
        }
    }

    private async Task SafeResetToIdleAsync()
    {
        try
        {
            if (_audioRecorder.IsRecording)
            {
                await _audioRecorder.StopAsync(CancellationToken.None).ConfigureAwait(false);
            }
        }
        catch (Exception ex)
        {
            _logger.Warn("Ошибка аварийной остановки записи.", ex);
        }

        ResetSession();
        if (State != VoiceInputState.Idle)
        {
            SetState(VoiceInputState.Idle, null);
        }
    }

    private void CancelActiveSession()
    {
        CancellationTokenSource? cts = Volatile.Read(ref _sessionCts);
        if (cts is null)
        {
            return;
        }

        try
        {
            cts.Cancel();
        }
        catch (ObjectDisposedException)
        {
        }
    }

    private void OnAudioDataAvailable(object? sender, AudioDataEventArgs e)
    {
        IStreamingSpeechSession? streaming = Volatile.Read(ref _streamingSession);
        if (streaming is null || State != VoiceInputState.Recording)
        {
            return;
        }

        try
        {
            streaming.Push(e.Samples);
        }
        catch (Exception ex)
        {
            _logger.Warn("Не удалось передать аудио в потоковое распознавание.", ex);
        }
    }

    private void OnStreamingPreviewChanged(object? sender, SpeechPreviewEventArgs e)
    {
        if (State != VoiceInputState.Recording)
        {
            return;
        }

        Volatile.Write(ref _lastPreviewText, e.Text);
        RaisePreview(e.Text);
    }

    private void DisposeStreamingSession()
    {
        IStreamingSpeechSession? streaming = Interlocked.Exchange(ref _streamingSession, null);
        if (streaming is null)
        {
            return;
        }

        streaming.PreviewChanged -= OnStreamingPreviewChanged;
        try
        {
            streaming.DisposeAsync().AsTask().GetAwaiter().GetResult();
        }
        catch (Exception ex)
        {
            _logger.Warn("Ошибка освобождения потоковой сессии распознавания.", ex);
        }
    }

    private void ResetSession()
    {
        DisposeStreamingSession();
        Volatile.Write(ref _lastPreviewText, string.Empty);

        CancellationTokenSource? cts = Interlocked.Exchange(ref _sessionCts, null);
        if (cts is not null)
        {
            try
            {
                cts.Cancel();
            }
            catch (ObjectDisposedException)
            {
            }

            cts.Dispose();
        }

        _activeLanguage = null;
    }

    private void SetState(VoiceInputState newState, InputLanguage? language)
    {
        Volatile.Write(ref _state, (int)newState);
        var args = new VoiceInputStateChangedEventArgs(newState, language);
        EventHandler<VoiceInputStateChangedEventArgs>? handler = StateChanged;
        if (handler is null)
        {
            return;
        }

        foreach (Delegate subscriber in handler.GetInvocationList())
        {
            try
            {
                ((EventHandler<VoiceInputStateChangedEventArgs>)subscriber)(this, args);
            }
            catch (Exception ex)
            {
                _logger.Warn("Обработчик изменения состояния завершился с ошибкой.", ex);
            }
        }
    }

    private void RaisePreview(string text)
    {
        var args = new SpeechPreviewEventArgs(text);
        EventHandler<SpeechPreviewEventArgs>? handler = PreviewChanged;
        if (handler is null)
        {
            return;
        }

        foreach (Delegate subscriber in handler.GetInvocationList())
        {
            try
            {
                ((EventHandler<SpeechPreviewEventArgs>)subscriber)(this, args);
            }
            catch (Exception ex)
            {
                _logger.Warn("Обработчик предпросмотра текста завершился с ошибкой.", ex);
            }
        }
    }

    private void RaiseProgress(ModelProgress progress)
    {
        var args = new ModelProgressEventArgs(progress);
        EventHandler<ModelProgressEventArgs>? handler = ProgressChanged;
        if (handler is null)
        {
            return;
        }

        foreach (Delegate subscriber in handler.GetInvocationList())
        {
            try
            {
                ((EventHandler<ModelProgressEventArgs>)subscriber)(this, args);
            }
            catch (Exception ex)
            {
                _logger.Warn("Обработчик прогресса модели завершился с ошибкой.", ex);
            }
        }
    }

    private void Notify(UserNotification notification)
    {
        try
        {
            _notifier.Notify(notification);
        }
        catch (Exception ex)
        {
            _logger.Warn("Не удалось показать уведомление.", ex);
        }
    }

    private void ThrowIfDisposed()
    {
        if (Volatile.Read(ref _disposed) != 0)
        {
            throw new ObjectDisposedException(nameof(VoiceInputController));
        }
    }

    private static int ResolveThreadCount(AppSettings settings) =>
        settings.ThreadCount > 0
            ? settings.ThreadCount
            : Math.Clamp(Environment.ProcessorCount / 2, 2, 8);

    private sealed class DelegateProgress<T> : IProgress<T>
    {
        private readonly Action<T> _handler;

        public DelegateProgress(Action<T> handler)
        {
            _handler = handler;
        }

        public void Report(T value) => _handler(value);
    }
}
