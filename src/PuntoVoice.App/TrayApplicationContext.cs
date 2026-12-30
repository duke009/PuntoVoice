using PuntoVoice.App.Services;
using PuntoVoice.Application;
using PuntoVoice.Application.Abstractions;
using PuntoVoice.Core;
using PuntoVoice.Infrastructure.PostProcessing;
using PuntoVoice.Infrastructure.Speech;
using InputLanguage = PuntoVoice.Core.InputLanguage;

namespace PuntoVoice.App;

internal sealed class TrayApplicationContext : ApplicationContext
{
    private readonly AppComposition _services;
    private readonly SynchronizationContext _uiContext;
    private readonly NotifyIcon _notifyIcon;
    private readonly ContextMenuStrip _menu;
    private readonly ToolStripMenuItem _statusItem;
    private readonly ToolStripMenuItem _settingsItem;
    private readonly ToolStripMenuItem _reloadModelItem;
    private readonly ToolStripMenuItem _pressEnterItem;
    private readonly ToolStripMenuItem _startupItem;
    private readonly StatusOverlayForm _overlay;
    private readonly Icon _trayIcon;
    private readonly System.Windows.Forms.Timer _startupTimer;

    private AppSettings _settings = new AppSettings().Normalize();
    private SettingsForm? _settingsForm;
    private VoiceInputState _lastState = VoiceInputState.Idle;
    private bool _initializationStarted;
    private bool _modelInitializationInProgress;
    private bool _hotkeyActive;
    private bool _skipAiActive;
    private bool _exiting;
    private int _cleanedUp;

    public TrayApplicationContext(AppComposition services, SingleInstanceGuard singleInstance)
    {
        _services = services ?? throw new ArgumentNullException(nameof(services));
        ArgumentNullException.ThrowIfNull(singleInstance);

        _uiContext = SynchronizationContext.Current ?? new WindowsFormsSynchronizationContext();
        _overlay = new StatusOverlayForm();
        _trayIcon = AppIcons.Load();

        _statusItem = new ToolStripMenuItem("PuntoVoice: инициализация…") { Enabled = false };

        _settingsItem = new ToolStripMenuItem("Настройки…") { Enabled = false };
        _settingsItem.Click += (_, _) => ShowSettingsOnUi();

        _reloadModelItem = new ToolStripMenuItem("Перезагрузить модель распознавания") { Enabled = false };
        _reloadModelItem.Click += async (_, _) => await ReloadModelAsync();

        _pressEnterItem = new ToolStripMenuItem("Нажимать Enter после вставки")
        {
            Enabled = false,
            CheckOnClick = true
        };
        _pressEnterItem.Click += async (_, _) => await TogglePressEnterAsync();

        _startupItem = new ToolStripMenuItem("Запускать при входе в Windows") { Enabled = false };
        _startupItem.Click += async (_, _) => await ToggleStartupAsync();

        var exitItem = new ToolStripMenuItem("Выход");
        exitItem.Click += (_, _) => ExitApplication();

        _menu = new ContextMenuStrip();
        _menu.Items.AddRange(new ToolStripItem[]
        {
            _statusItem,
            new ToolStripSeparator(),
            _settingsItem,
            _reloadModelItem,
            _pressEnterItem,
            _startupItem,
            new ToolStripSeparator(),
            exitItem
        });

        _notifyIcon = new NotifyIcon
        {
            ContextMenuStrip = _menu,
            Icon = _trayIcon,
            Text = "PuntoVoice — голосовой ввод по Shift+Space",
            Visible = true
        };
        _notifyIcon.DoubleClick += (_, _) => ShowSettingsOnUi();

        _services.Notifier.SetHandler(OnNotificationFromAnyThread);
        _services.Controller.StateChanged += OnControllerStateChanged;
        _services.Controller.ProgressChanged += OnControllerProgressChanged;
        _services.Controller.PreviewChanged += OnControllerPreviewChanged;
        _services.Recorder.LevelChanged += OnRecorderLevelChanged;
        _services.HotkeySource.Pressed += OnHotkeyPressed;
        _services.HotkeySource.Released += OnHotkeyReleased;
        _services.HotkeySource.Canceled += OnHotkeyCanceled;
        _services.HotkeySource.SkipAiChanged += OnHotkeySkipAiChanged;

        _startupTimer = new System.Windows.Forms.Timer { Interval = 150 };
        _startupTimer.Tick += OnStartupTimerTick;
        _startupTimer.Start();
    }

    public void ShowSettings()
    {
        PostToUi(ShowSettingsOnUi);
    }

    protected override void ExitThreadCore()
    {
        Cleanup();
        base.ExitThreadCore();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            Cleanup();
        }

        base.Dispose(disposing);
    }

    private void OnStartupTimerTick(object? sender, EventArgs e)
    {
        _startupTimer.Stop();
        if (_initializationStarted)
        {
            return;
        }

        _initializationStarted = true;
        _ = StartAsync();
    }

    private async Task StartAsync()
    {
        try
        {
            _modelInitializationInProgress = true;
            _services.Logger.Info("Запуск фоновых сервисов PuntoVoice.");

            try
            {
                _services.HotkeySource.Start();
                _hotkeyActive = true;
            }
            catch (Exception ex)
            {
                _hotkeyActive = false;
                _services.Logger.Error("Не удалось установить глобальный хоткей Shift+Space.", ex);
                HandleNotificationOnUi(new UserNotification(
                    "Не удалось установить хоткей Shift+Space: " + ex.Message,
                    NotificationSeverity.Error));
            }

            await _services.Controller.InitializeAsync().ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _services.Logger.Error("Ошибка инициализации PuntoVoice.", ex);
            PostToUi(() => HandleNotificationOnUi(new UserNotification(
                "Ошибка запуска PuntoVoice: " + ex.Message,
                NotificationSeverity.Error)));
        }
        finally
        {
            PostToUi(OnStartupCompletedOnUi);
        }
    }

    private void OnStartupCompletedOnUi()
    {
        _modelInitializationInProgress = false;
        _settings = _services.Controller.CurrentSettings;

        _settingsItem.Enabled = true;
        _reloadModelItem.Enabled = true;
        _pressEnterItem.Enabled = true;
        _pressEnterItem.Checked = _settings.PressEnterAfterInsert;
        _startupItem.Enabled = true;
        UpdateStartupMenu();

        if (!_settings.ShowOverlay)
        {
            _overlay.HideOverlay();
        }

        UpdateTrayStatus(ResolveReadyStatus());
        RefreshStatusItem();
    }

    private async Task ReloadModelAsync()
    {
        if (_modelInitializationInProgress)
        {
            return;
        }

        _modelInitializationInProgress = true;
        _reloadModelItem.Enabled = false;
        UpdateTrayStatus("PuntoVoice: загрузка модели…");
        _statusItem.Text = "Загрузка модели…";

        try
        {
            await _services.Controller.ReloadRecognizerAsync().ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _services.Logger.Error("Не удалось перезагрузить модель распознавания.", ex);
        }
        finally
        {
            PostToUi(() =>
            {
                _modelInitializationInProgress = false;
                _reloadModelItem.Enabled = true;
                _settings = _services.Controller.CurrentSettings;
                UpdateTrayStatus(ResolveReadyStatus());
                RefreshStatusItem();
            });
        }
    }

    private void ShowSettingsOnUi()
    {
        if (_exiting)
        {
            return;
        }

        if (_settingsForm is { IsDisposed: false })
        {
            _settingsForm.Activate();
            return;
        }

        if (!_settingsItem.Enabled)
        {
            ShowBalloon("PuntoVoice", "Настройки будут доступны после завершения запуска.", ToolTipIcon.Info);
            return;
        }

        if (_modelInitializationInProgress)
        {
            ShowBalloon("PuntoVoice", "Дождитесь завершения загрузки модели — затем настройки снова будут доступны.", ToolTipIcon.Info);
            return;
        }

        AppSettings current = _services.Controller.CurrentSettings with
        {
            LaunchAtStartup = _services.StartupManager.IsEnabled
        };

        IReadOnlyList<AudioDeviceInfo> devices = _services.DeviceCatalog.GetInputDevices();
        var form = new SettingsForm(current, devices);
        _settingsForm = form;

        try
        {
            DialogResult result = form.ShowDialog();
            if (result == DialogResult.OK && form.Result is { } newSettings)
            {
                _ = ApplySettingsAsync(newSettings);
            }
        }
        finally
        {
            _settingsForm = null;
            form.Dispose();
        }
    }

    private async Task ApplySettingsAsync(AppSettings newSettings)
    {
        try
        {
            try
            {
                _services.StartupManager.SetEnabled(newSettings.LaunchAtStartup);
            }
            catch (Exception ex)
            {
                _services.Logger.Error("Не удалось изменить автозапуск Windows.", ex);
                MessageBox.Show(
                    "Не удалось изменить автозапуск Windows:\n" + ex.Message,
                    "PuntoVoice",
                    MessageBoxButtons.OK,
                    MessageBoxIcon.Warning);
                newSettings = newSettings with { LaunchAtStartup = _services.StartupManager.IsEnabled };
            }

            await _services.Controller.UpdateSettingsAsync(newSettings).ConfigureAwait(false);

            PostToUi(() =>
            {
                _modelInitializationInProgress = false;
                _settingsItem.Enabled = true;
                _reloadModelItem.Enabled = true;
                _settings = _services.Controller.CurrentSettings;
                _pressEnterItem.Checked = _settings.PressEnterAfterInsert;
                UpdateStartupMenu();

                if (!_settings.ShowOverlay)
                {
                    _overlay.HideOverlay();
                }

                UpdateTrayStatus(ResolveReadyStatus());
                RefreshStatusItem();
            });
        }
        catch (Exception ex)
        {
            _services.Logger.Error("Не удалось сохранить настройки.", ex);
            PostToUi(() =>
            {
                _modelInitializationInProgress = false;
                _settingsItem.Enabled = true;
                _reloadModelItem.Enabled = true;
                RefreshStatusItem();
                MessageBox.Show(
                    "Не удалось сохранить настройки:\n" + ex.Message,
                    "PuntoVoice",
                    MessageBoxButtons.OK,
                    MessageBoxIcon.Warning);
            });
        }
    }

    private async Task TogglePressEnterAsync()
    {
        bool enable = _pressEnterItem.Checked;
        _pressEnterItem.Enabled = false;

        try
        {
            AppSettings updated = _services.Controller.CurrentSettings with { PressEnterAfterInsert = enable };
            await _services.Controller.UpdateSettingsAsync(updated).ConfigureAwait(false);

            PostToUi(() =>
            {
                _settings = _services.Controller.CurrentSettings;
                _pressEnterItem.Checked = _settings.PressEnterAfterInsert;
                _pressEnterItem.Enabled = true;
                HandleNotificationOnUi(new UserNotification(
                    enable
                        ? "После вставки текста будет нажиматься Enter."
                        : "Автонажатие Enter после вставки выключено.",
                    NotificationSeverity.Info,
                    ShowBalloon: false));
            });
        }
        catch (Exception ex)
        {
            _services.Logger.Error("Не удалось переключить автонажатие Enter.", ex);
            PostToUi(() =>
            {
                _pressEnterItem.Checked = !enable;
                _pressEnterItem.Enabled = true;
            });
        }
    }

    private async Task ToggleStartupAsync()
    {
        bool enable = !_services.StartupManager.IsEnabled;

        try
        {
            _services.StartupManager.SetEnabled(enable);
            AppSettings updated = _services.Controller.CurrentSettings with { LaunchAtStartup = enable };
            await _services.Controller.UpdateSettingsAsync(updated).ConfigureAwait(false);

            PostToUi(() =>
            {
                _settings = _services.Controller.CurrentSettings;
                UpdateStartupMenu();
                HandleNotificationOnUi(new UserNotification(
                    enable ? "Автозапуск при входе в Windows включён." : "Автозапуск при входе в Windows выключен.",
                    NotificationSeverity.Info,
                    ShowBalloon: false));
            });
        }
        catch (Exception ex)
        {
            _services.Logger.Error("Не удалось переключить автозапуск.", ex);
            PostToUi(() =>
            {
                UpdateStartupMenu();
                MessageBox.Show(
                    "Не удалось изменить автозапуск:\n" + ex.Message,
                    "PuntoVoice",
                    MessageBoxButtons.OK,
                    MessageBoxIcon.Warning);
            });
        }
    }

    private void OnHotkeyPressed(object? sender, HotkeyPressedEventArgs e)
    {
        _ = _services.Controller.PressAsync(e.Language).AsTask();
    }

    private void OnHotkeyReleased(object? sender, HotkeyReleasedEventArgs e)
    {
        _ = _services.Controller.ReleaseAsync(e.SkipTextPostProcessing).AsTask();
    }

    private void OnHotkeySkipAiChanged(object? sender, HotkeySkipAiChangedEventArgs e)
    {
        bool skip = e.SkipTextPostProcessing;
        PostToUi(() =>
        {
            _skipAiActive = skip;
            if (_lastState == VoiceInputState.Recording)
            {
                _overlay.ShowSkipAiNotice(skip);
            }
        });
    }

    private void OnHotkeyCanceled(object? sender, EventArgs e)
    {
        _ = _services.Controller.CancelRecordingAsync().AsTask();
    }

    private void OnControllerStateChanged(object? sender, VoiceInputStateChangedEventArgs e)
    {
        PostToUi(() => HandleStateChangedOnUi(e));
    }

    private void HandleStateChangedOnUi(VoiceInputStateChangedEventArgs e)
    {
        VoiceInputState previous = _lastState;
        _lastState = e.State;
        if (e.State != VoiceInputState.Recording)
        {
            _skipAiActive = false;
        }

        switch (e.State)
        {
            case VoiceInputState.Recording:
                if (_settings.ShowOverlay)
                {
                    _overlay.ShowRecording(e.Language ?? InputLanguage.English);
                    if (_skipAiActive)
                    {
                        _overlay.ShowSkipAiNotice(true);
                    }
                }

                UpdateTrayStatus(e.Language is { } recordLanguage
                    ? $"PuntoVoice: слушаю ({recordLanguage.ToShortLabel()})…"
                    : "PuntoVoice: слушаю…");
                _statusItem.Text = $"● Запись ({e.Language?.ToShortLabel() ?? "—"})…";
                break;

            case VoiceInputState.Recognizing:
                if (_settings.ShowOverlay)
                {
                    _overlay.ShowBusy("Распознаю…", e.Language);
                }

                UpdateTrayStatus("PuntoVoice: распознаю речь…");
                _statusItem.Text = "Распознавание…";
                break;

            case VoiceInputState.Polishing:
                if (_settings.ShowOverlay)
                {
                    _overlay.ShowBusy("Улучшаю текст…", e.Language, "ИИ приводит текст в порядок");
                }

                UpdateTrayStatus("PuntoVoice: улучшаю текст…");
                _statusItem.Text = "Улучшение текста…";
                break;

            case VoiceInputState.Injecting:
                if (_settings.ShowOverlay)
                {
                    _overlay.ShowBusy("Вставляю текст…", e.Language, "Печатаю в активное поле");
                }

                UpdateTrayStatus("PuntoVoice: вставляю текст…");
                _statusItem.Text = "Вставка текста…";
                break;

            case VoiceInputState.Idle:
                if (previous == VoiceInputState.Injecting)
                {
                    if (_settings.ShowOverlay)
                    {
                        _overlay.ShowTransient(
                            "Готово",
                            "Текст вставлен в активное поле",
                            NotificationSeverity.Success,
                            1000);
                    }
                }
                else
                {
                    _overlay.HideOverlay();
                }

                UpdateTrayStatus(ResolveReadyStatus());
                RefreshStatusItem();
                break;
        }
    }

    private void OnControllerProgressChanged(object? sender, ModelProgressEventArgs e)
    {
        ModelProgress progress = e.Progress;
        PostToUi(() => HandleProgressOnUi(progress));
    }

    private void OnControllerPreviewChanged(object? sender, SpeechPreviewEventArgs e)
    {
        string text = e.Text;
        PostToUi(() =>
        {
            if (_lastState == VoiceInputState.Recording)
            {
                _overlay.UpdatePreview(text);
            }
        });
    }

    private void HandleProgressOnUi(ModelProgress progress)
    {
        bool isTextModel = progress.ModelId.StartsWith("text-", StringComparison.OrdinalIgnoreCase);
        string modelName = ResolveModelDisplayName(progress.ModelId);
        bool showOverlay = _services.Controller.CurrentSettings.ShowOverlay;
        string loadingTitle = isTextModel
            ? "Загрузка ИИ-модели для текста"
            : "Загрузка модели распознавания";
        string modelPrefix = isTextModel ? "ИИ-модель" : "Модель";

        if (progress.Stage == ModelProgressStage.Downloading)
        {
            double? fraction = progress.Fraction;
            long receivedMegabytes = progress.BytesReceived / (1024 * 1024);

            string subtitle;
            if (fraction is double value && progress.TotalBytes is long totalBytes)
            {
                long totalMegabytes = Math.Max(1, totalBytes / (1024 * 1024));
                subtitle = $"{modelPrefix} {modelName} • {receivedMegabytes} из {totalMegabytes} МБ";
                UpdateTrayStatus($"PuntoVoice: загрузка {(isTextModel ? "ИИ-модели" : "модели")} {value * 100d:F0}%");
                _statusItem.Text = $"Загрузка {(isTextModel ? "ИИ-модели" : "модели")}… {value * 100d:F0}%";
            }
            else
            {
                subtitle = $"{modelPrefix} {modelName} • {receivedMegabytes} МБ";
                UpdateTrayStatus($"PuntoVoice: загрузка {(isTextModel ? "ИИ-модели" : "модели")}…");
                _statusItem.Text = $"Загрузка {(isTextModel ? "ИИ-модели" : "модели")}…";
            }

            if (showOverlay)
            {
                _overlay.ShowLoading(loadingTitle, subtitle, fraction);
            }
        }
        else
        {
            UpdateTrayStatus($"PuntoVoice: загрузка {(isTextModel ? "ИИ-модели" : "модели")} в память…");
            _statusItem.Text = $"Загрузка {(isTextModel ? "ИИ-модели" : "модели")} в память…";

            if (showOverlay)
            {
                _overlay.ShowLoading(
                    isTextModel ? "Загрузка ИИ-модели в память" : "Загрузка модели в память",
                    $"{modelPrefix} {modelName} — это займёт несколько секунд",
                    null);
            }
        }
    }

    private void OnRecorderLevelChanged(object? sender, float level)
    {
        PostToUi(() =>
        {
            if (_lastState == VoiceInputState.Recording)
            {
                _overlay.UpdateLevel(level);
            }
        });
    }

    private void OnNotificationFromAnyThread(UserNotification notification)
    {
        PostToUi(() => HandleNotificationOnUi(notification));
    }

    private void HandleNotificationOnUi(UserNotification notification)
    {
        if (notification.ShowBalloon && notification.Severity >= NotificationSeverity.Warning)
        {
            ShowBalloon(
                notification.Severity == NotificationSeverity.Error ? "PuntoVoice — ошибка" : "PuntoVoice — внимание",
                notification.Message,
                notification.Severity == NotificationSeverity.Error ? ToolTipIcon.Error : ToolTipIcon.Warning);
        }

        if (_services.Controller.CurrentSettings.ShowOverlay)
        {
            if (notification.Severity == NotificationSeverity.Info
                && notification.Message.Contains("загружается", StringComparison.OrdinalIgnoreCase))
            {
                // Не перекрываем индикатор загрузки модели.
            }
            else if (notification.Severity == NotificationSeverity.Success
                     && notification.Message.StartsWith("Модель распознавания готова", StringComparison.Ordinal))
            {
                _overlay.ShowTransient(
                    "Модель распознавания готова",
                    "Удерживайте Shift+Space и говорите — язык возьмётся из раскладки",
                    NotificationSeverity.Success,
                    2200);
            }
            else
            {
                string title = notification.Severity switch
                {
                    NotificationSeverity.Error => "Ошибка",
                    NotificationSeverity.Warning => "Внимание",
                    NotificationSeverity.Success => "Готово",
                    _ => "PuntoVoice"
                };
                int duration = Math.Clamp(1600 + notification.Message.Length * 25, 1900, 5000);
                _overlay.ShowTransient(title, notification.Message, notification.Severity, duration);
            }
        }

        if (notification.Message.Contains("модел", StringComparison.OrdinalIgnoreCase))
        {
            UpdateTrayStatus(ResolveReadyStatus());
            RefreshStatusItem();
        }
    }

    private void ExitApplication()
    {
        if (_exiting)
        {
            return;
        }

        _exiting = true;
        try
        {
            _notifyIcon.Visible = false;
        }
        catch
        {
        }

        ExitThread();
    }

    private void Cleanup()
    {
        if (Interlocked.Exchange(ref _cleanedUp, 1) != 0)
        {
            return;
        }

        _exiting = true;

        try
        {
            _startupTimer.Stop();
            _startupTimer.Dispose();
        }
        catch
        {
        }

        _services.Controller.StateChanged -= OnControllerStateChanged;
        _services.Controller.ProgressChanged -= OnControllerProgressChanged;
        _services.Controller.PreviewChanged -= OnControllerPreviewChanged;
        _services.Recorder.LevelChanged -= OnRecorderLevelChanged;
        _services.HotkeySource.Pressed -= OnHotkeyPressed;
        _services.HotkeySource.Released -= OnHotkeyReleased;
        _services.HotkeySource.Canceled -= OnHotkeyCanceled;
        _services.HotkeySource.SkipAiChanged -= OnHotkeySkipAiChanged;

        try
        {
            _notifyIcon.Visible = false;
            _notifyIcon.Dispose();
        }
        catch
        {
        }

        _menu.Dispose();
        _trayIcon.Dispose();
        _overlay.Dispose();
        _services.Dispose();
    }

    private void PostToUi(Action action)
    {
        if (_exiting)
        {
            return;
        }

        if (SynchronizationContext.Current == _uiContext)
        {
            ExecuteUiAction(action);
            return;
        }

        try
        {
            _uiContext.Post(_ => ExecuteUiAction(action), null);
        }
        catch (Exception ex) when (ex is InvalidOperationException or ObjectDisposedException)
        {
        }
    }

    private void ExecuteUiAction(Action action)
    {
        if (_exiting && _cleanedUp != 0)
        {
            return;
        }

        try
        {
            action();
        }
        catch (Exception ex)
        {
            _services.Logger.Error("Ошибка UI-обработчика PuntoVoice.", ex);
        }
    }

    private void UpdateStartupMenu()
    {
        try
        {
            _startupItem.Checked = _services.StartupManager.IsEnabled;
        }
        catch
        {
            _startupItem.Checked = false;
        }
    }

    private string ResolveReadyStatus()
    {
        if (!_hotkeyActive && _initializationStarted && _settingsItem.Enabled)
        {
            return "PuntoVoice: хоткей Shift+Space недоступен";
        }

        if (_services.Controller.IsReady)
        {
            return "PuntoVoice: готов — удерживайте Shift+Space";
        }

        return _modelInitializationInProgress
            ? "PuntoVoice: загрузка модели…"
            : "PuntoVoice: модель не загружена";
    }

    private void RefreshStatusItem()
    {
        if (!_hotkeyActive && _initializationStarted && _settingsItem.Enabled)
        {
            _statusItem.Text = "Хоткей Shift+Space недоступен";
        }
        else if (_services.Controller.IsReady)
        {
            _statusItem.Text = "PuntoVoice: готов (Shift+Space)";
        }
        else
        {
            _statusItem.Text = _modelInitializationInProgress
                ? "Загрузка модели…"
                : "PuntoVoice: модель не загружена";
        }
    }

    private void UpdateTrayStatus(string text)
    {
        try
        {
            if (text.Length > 63)
            {
                text = text[..60] + "…";
            }

            if (!string.Equals(_notifyIcon.Text, text, StringComparison.Ordinal))
            {
                _notifyIcon.Text = text;
            }
        }
        catch
        {
        }
    }

    private void ShowBalloon(string title, string text, ToolTipIcon icon)
    {
        try
        {
            if (text.Length > 240)
            {
                text = text[..237] + "…";
            }

            _notifyIcon.ShowBalloonTip(3500, title, text, icon);
        }
        catch
        {
        }
    }

    private string ResolveModelDisplayName(string modelId)
    {
        if (string.Equals(modelId, TinyAsrModelCatalog.DefaultModelId, StringComparison.OrdinalIgnoreCase))
        {
            return "TinyASR (RU/EN)";
        }

        foreach (TextModelDescriptor textModel in _services.TextModelCatalog.All)
        {
            if (string.Equals(textModel.ProgressId, modelId, StringComparison.OrdinalIgnoreCase))
            {
                return textModel.DisplayName;
            }
        }

        return modelId;
    }
}
