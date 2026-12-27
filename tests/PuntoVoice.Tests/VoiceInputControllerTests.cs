using PuntoVoice.Application;
using PuntoVoice.Application.Abstractions;
using PuntoVoice.Core;
using PuntoVoice.Infrastructure.Speech;
using PuntoVoice.Tests.Fakes;

namespace PuntoVoice.Tests;

public sealed class VoiceInputControllerTests
{
    [Fact]
    public async Task PressRelease_RecognizesInPressedLanguage_AndInjectsFormattedText()
    {
        await using var harness = new Harness(new AppSettings
        {
            MinRecordingDurationMs = 100,
            SilenceRmsThreshold = 0.001,
            AppendTrailingSpace = true,
            InjectionMode = InjectionMode.ClipboardPaste,
            ModelId = "base",
            ThreadCount = 2
        });

        await harness.Controller.InitializeAsync();

        Assert.True(harness.Controller.IsReady);
        Assert.Equal("base", harness.Recognizer.LastModelId);
        Assert.Equal(2, harness.Recognizer.LastThreadCount);

        Assert.True(await harness.Controller.PressAsync(InputLanguage.Russian));
        Assert.Equal(VoiceInputState.Recording, harness.Controller.State);
        Assert.Equal(-1, harness.Recorder.LastDeviceNumber);

        await harness.Controller.ReleaseAsync();
        await TestWait.UntilAsync(
            () => harness.Controller.State == VoiceInputState.Idle && harness.Injector.Calls == 1,
            description: "текст вставлен, состояние Idle");

        Assert.Equal(InputLanguage.Russian, harness.Recognizer.LastLanguage);
        Assert.Equal("ru", InputLanguage.Russian.ToWhisperCode());

        (string text, InjectionMode mode) = Assert.Single(harness.Injector.Injections);
        Assert.Equal("привет мир ", text);
        Assert.Equal(InjectionMode.ClipboardPaste, mode);

        Assert.Equal(
            new[]
            {
                VoiceInputState.Recording,
                VoiceInputState.Recognizing,
                VoiceInputState.Injecting,
                VoiceInputState.Idle
            },
            harness.States);
    }

    [Fact]
    public async Task PressRelease_UsesEnglishLanguageFromLayout()
    {
        await using var harness = new Harness();
        harness.Recognizer.ResultFactory = (_, _) => "hello world";
        await harness.Controller.InitializeAsync();

        Assert.True(await harness.Controller.PressAsync(InputLanguage.English));
        await harness.Controller.ReleaseAsync();
        await TestWait.UntilAsync(
            () => harness.Controller.State == VoiceInputState.Idle && harness.Injector.Calls == 1,
            description: "английский текст вставлен");

        Assert.Equal(InputLanguage.English, harness.Recognizer.LastLanguage);
        Assert.Equal("hello world ", Assert.Single(harness.Injector.Injections).Text);
    }

    [Fact]
    public async Task ShortRecording_DoesNotRecognizeOrInject()
    {
        await using var harness = new Harness();
        harness.Recorder.ClipToReturn = TestAudio.CreateTone(40, 0.2f);
        await harness.Controller.InitializeAsync();

        Assert.True(await harness.Controller.PressAsync(InputLanguage.Russian));
        await harness.Controller.ReleaseAsync();

        await TestWait.UntilAsync(
            () => harness.Notifier.HasMessage(NotificationSeverity.Info, "Слишком коротко"),
            description: "уведомление о короткой записи");

        Assert.Equal(VoiceInputState.Idle, harness.Controller.State);
        Assert.Equal(0, harness.Recognizer.RecognizeCalls);
        Assert.Equal(0, harness.Injector.Calls);
    }

    [Fact]
    public async Task SilentRecording_DoesNotRecognizeOrInject()
    {
        await using var harness = new Harness();
        harness.Recorder.ClipToReturn = TestAudio.CreateSilence(1_000);
        await harness.Controller.InitializeAsync();

        Assert.True(await harness.Controller.PressAsync(InputLanguage.Russian));
        await harness.Controller.ReleaseAsync();

        await TestWait.UntilAsync(
            () => harness.Notifier.HasMessage(NotificationSeverity.Warning, "Ничего не слышно"),
            description: "уведомление о тишине");

        Assert.Equal(VoiceInputState.Idle, harness.Controller.State);
        Assert.Equal(0, harness.Recognizer.RecognizeCalls);
        Assert.Equal(0, harness.Injector.Calls);
    }

    [Fact]
    public async Task NonSpeechArtifact_IsNotInjected()
    {
        await using var harness = new Harness();
        harness.Recognizer.ResultFactory = (_, _) => "[BLANK_AUDIO]";
        await harness.Controller.InitializeAsync();

        Assert.True(await harness.Controller.PressAsync(InputLanguage.Russian));
        await harness.Controller.ReleaseAsync();

        await TestWait.UntilAsync(
            () => harness.Notifier.HasMessage(NotificationSeverity.Warning, "Речь не распознана"),
            description: "уведомление о нераспознанной речи");

        Assert.Equal(VoiceInputState.Idle, harness.Controller.State);
        Assert.Equal(1, harness.Recognizer.RecognizeCalls);
        Assert.Equal(0, harness.Injector.Calls);
    }

    [Fact]
    public async Task RecognitionFailure_NotifiesAndAllowsNextAttempt()
    {
        await using var harness = new Harness();
        await harness.Controller.InitializeAsync();
        harness.Recognizer.RecognizeException = new InvalidOperationException("boom");

        Assert.True(await harness.Controller.PressAsync(InputLanguage.Russian));
        await harness.Controller.ReleaseAsync();

        await TestWait.UntilAsync(
            () => harness.Notifier.HasMessage(NotificationSeverity.Error, "Ошибка распознавания"),
            description: "уведомление об ошибке распознавания");

        Assert.Equal(VoiceInputState.Idle, harness.Controller.State);
        Assert.Equal(0, harness.Injector.Calls);

        harness.Recognizer.RecognizeException = null;
        harness.Recognizer.ResultFactory = (_, _) => "ok";

        Assert.True(await harness.Controller.PressAsync(InputLanguage.English));
        await harness.Controller.ReleaseAsync();
        await TestWait.UntilAsync(
            () => harness.Controller.State == VoiceInputState.Idle && harness.Injector.Calls == 1,
            description: "повторная попытка успешна");

        Assert.Equal("ok ", Assert.Single(harness.Injector.Injections).Text);
        Assert.Equal(2, harness.Recognizer.RecognizeCalls);
    }

    [Fact]
    public async Task InitializeFailure_LeavesNotReady_AndRejectsHotkey()
    {
        await using var harness = new Harness();
        harness.Recognizer.InitializeException = new ModelProvisioningException("нет сети");

        await harness.Controller.InitializeAsync();

        Assert.False(harness.Controller.IsReady);
        Assert.True(harness.Notifier.HasMessage(NotificationSeverity.Error, "нет сети"));
        Assert.True(harness.Notifier.HasMessage(NotificationSeverity.Error, "Не удалось загрузить модель"));

        Assert.False(await harness.Controller.PressAsync(InputLanguage.Russian));
        Assert.Equal(0, harness.Recorder.StartCalls);
        Assert.True(harness.Notifier.HasMessage(NotificationSeverity.Warning, "не загружена"));
    }

    [Fact]
    public async Task PressWhileRecognizing_IsRejected_AndCancelPreventsInjection()
    {
        await using var harness = new Harness();
        harness.Recognizer.BlockRecognition = true;
        await harness.Controller.InitializeAsync();

        Assert.True(await harness.Controller.PressAsync(InputLanguage.Russian));
        await harness.Controller.ReleaseAsync();
        await harness.Recognizer.RecognitionStarted.Task.WaitAsync(TimeSpan.FromSeconds(4));
        Assert.Equal(VoiceInputState.Recognizing, harness.Controller.State);

        Assert.False(await harness.Controller.PressAsync(InputLanguage.English));
        Assert.Equal(1, harness.Recorder.StartCalls);

        await harness.Controller.CancelAsync();
        await TestWait.UntilAsync(
            () => harness.Controller.State == VoiceInputState.Idle,
            description: "отмена распознавания вернула Idle");

        Assert.Equal(0, harness.Injector.Calls);
        Assert.True(harness.Notifier.HasMessage(NotificationSeverity.Info, "обрабатывает предыдущую запись"));
    }

    [Fact]
    public async Task CancelWhileRecording_StopsRecorderWithoutRecognition()
    {
        await using var harness = new Harness();
        await harness.Controller.InitializeAsync();

        Assert.True(await harness.Controller.PressAsync(InputLanguage.Russian));
        await harness.Controller.CancelAsync();

        await TestWait.UntilAsync(
            () => harness.Controller.State == VoiceInputState.Idle && harness.Recorder.StopCalls == 1,
            description: "запись остановлена по отмене");

        Assert.Equal(0, harness.Recognizer.RecognizeCalls);
        Assert.Equal(0, harness.Injector.Calls);
    }

    [Fact]
    public async Task CancelRecordingAsync_StopsActiveRecording_WithoutRecognition()
    {
        await using var harness = new Harness();
        await harness.Controller.InitializeAsync();

        Assert.True(await harness.Controller.PressAsync(InputLanguage.Russian));
        await harness.Controller.CancelRecordingAsync();

        await TestWait.UntilAsync(
            () => harness.Controller.State == VoiceInputState.Idle && harness.Recorder.StopCalls == 1,
            description: "запись остановлена отменой короткого нажатия");

        Assert.Equal(0, harness.Recognizer.RecognizeCalls);
        Assert.Equal(0, harness.Injector.Calls);
    }

    [Fact]
    public async Task CancelRecordingAsync_WhileRecognizing_DoesNotAbortOngoingRecognition()
    {
        await using var harness = new Harness();
        await harness.Controller.InitializeAsync();
        harness.Recognizer.RecognitionGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        harness.Recognizer.ResultFactory = (_, _) => "важный текст";

        Assert.True(await harness.Controller.PressAsync(InputLanguage.Russian));
        await harness.Controller.ReleaseAsync();
        await harness.Recognizer.RecognitionStarted.Task.WaitAsync(TimeSpan.FromSeconds(4));
        Assert.Equal(VoiceInputState.Recognizing, harness.Controller.State);

        // Короткое нажатие Shift+Space во время распознавания не должно отменять чужую сессию.
        await harness.Controller.CancelRecordingAsync();
        await Task.Delay(120);

        Assert.Equal(VoiceInputState.Recognizing, harness.Controller.State);
        Assert.Equal(0, harness.Injector.Calls);

        harness.Recognizer.RecognitionGate.TrySetResult();
        await TestWait.UntilAsync(
            () => harness.Controller.State == VoiceInputState.Idle && harness.Injector.Calls == 1,
            description: "распознавание завершилось и вставило текст");

        Assert.Equal("важный текст ", Assert.Single(harness.Injector.Injections).Text);
    }

    [Fact]
    public async Task UpdateSettings_AppliesTrailingSpaceAndInjectionMode_WithoutReload()
    {
        await using var harness = new Harness(new AppSettings
        {
            MinRecordingDurationMs = 100,
            SilenceRmsThreshold = 0.001,
            AppendTrailingSpace = true,
            InjectionMode = InjectionMode.ClipboardPaste,
            ModelId = "base",
            ThreadCount = 2
        });
        harness.Recognizer.ResultFactory = (_, _) => "hello";
        await harness.Controller.InitializeAsync();
        int initializeCalls = harness.Recognizer.InitializeCalls;

        AppSettings updated = harness.Controller.CurrentSettings with
        {
            AppendTrailingSpace = false,
            InjectionMode = InjectionMode.UnicodeTyping
        };

        await harness.Controller.UpdateSettingsAsync(updated);

        Assert.Equal(initializeCalls, harness.Recognizer.InitializeCalls);
        Assert.NotNull(harness.SettingsStore.Saved);
        Assert.Equal(InjectionMode.UnicodeTyping, harness.SettingsStore.Saved!.InjectionMode);
        Assert.False(harness.SettingsStore.Saved.AppendTrailingSpace);

        Assert.True(await harness.Controller.PressAsync(InputLanguage.English));
        await harness.Controller.ReleaseAsync();
        await TestWait.UntilAsync(
            () => harness.Controller.State == VoiceInputState.Idle && harness.Injector.Calls == 1,
            description: "текст вставлен с новыми настройками");

        (string text, InjectionMode mode) = Assert.Single(harness.Injector.Injections);
        Assert.Equal("hello", text);
        Assert.Equal(InjectionMode.UnicodeTyping, mode);
    }

    [Fact]
    public async Task UpdateSettings_WithNewModel_ReinitializesRecognizer()
    {
        await using var harness = new Harness();
        await harness.Controller.InitializeAsync();
        Assert.Equal(1, harness.Recognizer.InitializeCalls);

        AppSettings updated = harness.Controller.CurrentSettings with
        {
            ModelId = "small",
            ThreadCount = 3
        };

        await harness.Controller.UpdateSettingsAsync(updated);

        Assert.Equal(2, harness.Recognizer.InitializeCalls);
        Assert.Equal("small", harness.Recognizer.LastModelId);
        Assert.Equal(3, harness.Recognizer.LastThreadCount);
        Assert.True(harness.Controller.IsReady);
        Assert.Equal("small", harness.SettingsStore.Saved!.ModelId);
    }

    [Fact]
    public async Task UpdateSettings_UseGpuChange_IsSavedAndRequiresRestart()
    {
        await using var harness = new Harness();
        await harness.Controller.InitializeAsync();
        Assert.True(harness.Recognizer.LastUseGpu);

        AppSettings gpuOff = harness.Controller.CurrentSettings with { UseGpu = false };
        await harness.Controller.UpdateSettingsAsync(gpuOff);

        Assert.Equal(1, harness.Recognizer.InitializeCalls);
        Assert.False(harness.SettingsStore.Saved!.UseGpu);
        Assert.False(harness.Controller.CurrentSettings.UseGpu);
        Assert.True(harness.Notifier.HasMessage(NotificationSeverity.Info, "после перезапуска"));
        Assert.True(harness.Controller.IsReady);
    }

    [Fact]
    public async Task InjectorFailure_NotifiesAndAllowsNextAttempt()
    {
        await using var harness = new Harness();
        await harness.Controller.InitializeAsync();
        harness.Injector.ExceptionToThrow = new InvalidOperationException("буфер обмена занят");

        Assert.True(await harness.Controller.PressAsync(InputLanguage.Russian));
        await harness.Controller.ReleaseAsync();

        await TestWait.UntilAsync(
            () => harness.Notifier.HasMessage(NotificationSeverity.Error, "Не удалось вставить текст"),
            description: "уведомление об ошибке вставки");

        Assert.Equal(VoiceInputState.Idle, harness.Controller.State);
        Assert.Empty(harness.Injector.Injections);

        harness.Injector.ExceptionToThrow = null;
        harness.Recognizer.ResultFactory = (_, _) => "готово";

        Assert.True(await harness.Controller.PressAsync(InputLanguage.Russian));
        await harness.Controller.ReleaseAsync();
        await TestWait.UntilAsync(
            () => harness.Controller.State == VoiceInputState.Idle && harness.Injector.Injections.Count == 1,
            description: "повторная вставка успешна");

        Assert.Equal("готово ", Assert.Single(harness.Injector.Injections).Text);
    }

    [Fact]
    public async Task StartRecordingFailure_NotifiesAndReturnsToIdle()
    {
        await using var harness = new Harness();
        harness.Recorder.StartException = new InvalidOperationException("микрофон занят");
        await harness.Controller.InitializeAsync();

        Assert.False(await harness.Controller.PressAsync(InputLanguage.Russian));

        Assert.Equal(VoiceInputState.Idle, harness.Controller.State);
        Assert.True(harness.Notifier.HasMessage(NotificationSeverity.Error, "Не удалось открыть микрофон"));
        Assert.Equal(0, harness.Recognizer.RecognizeCalls);
    }

    private sealed class Harness : IAsyncDisposable
    {
        private readonly object _statesSync = new();
        private readonly List<VoiceInputState> _states = new();

        public Harness(AppSettings? settings = null)
        {
            SettingsStore = new FakeSettingsStore
            {
                Settings = (settings ?? new AppSettings
                {
                    MinRecordingDurationMs = 100,
                    SilenceRmsThreshold = 0.001,
                    ThreadCount = 2
                }).Normalize()
            };

            Recorder = new FakeAudioRecorder();
            Recognizer = new FakeSpeechRecognizer();
            Injector = new FakeTextInjector();
            Notifier = new FakeNotifier();
            Logger = new FakeLogger();

            Controller = new VoiceInputController(
                Recorder,
                Recognizer,
                Injector,
                SettingsStore,
                Notifier,
                Logger);

            Controller.StateChanged += (_, e) =>
            {
                lock (_statesSync)
                {
                    _states.Add(e.State);
                }
            };
        }

        public FakeAudioRecorder Recorder { get; }

        public FakeSpeechRecognizer Recognizer { get; }

        public FakeTextInjector Injector { get; }

        public FakeSettingsStore SettingsStore { get; }

        public FakeNotifier Notifier { get; }

        public FakeLogger Logger { get; }

        public VoiceInputController Controller { get; }

        public VoiceInputState[] States
        {
            get
            {
                lock (_statesSync)
                {
                    return _states.ToArray();
                }
            }
        }

        public ValueTask DisposeAsync() => Controller.DisposeAsync();
    }
}
