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
            ThreadCount = 2
        });

        await harness.Controller.InitializeAsync();

        Assert.True(harness.Controller.IsReady);
        Assert.Equal(2, harness.Recognizer.LastThreadCount);

        Assert.True(await harness.Controller.PressAsync(InputLanguage.Russian));
        Assert.Equal(VoiceInputState.Recording, harness.Controller.State);
        Assert.Equal(-1, harness.Recorder.LastDeviceNumber);

        await harness.Controller.ReleaseAsync();
        await TestWait.UntilAsync(
            () => harness.Controller.State == VoiceInputState.Idle && harness.Injector.Calls == 1,
            description: "текст вставлен, состояние Idle");

        Assert.Equal(InputLanguage.Russian, harness.Recognizer.LastLanguage);
        Assert.Equal("ru", InputLanguage.Russian.ToRecognitionCode());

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

        UserNotification notification = Assert.Single(
            harness.Notifier.Messages,
            message => message.Message.Contains("Речь не распознана", StringComparison.Ordinal));
        Assert.False(notification.ShowBalloon);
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
    public async Task UpdateSettings_WithNewThreadCount_ReinitializesRecognizer()
    {
        await using var harness = new Harness();
        await harness.Controller.InitializeAsync();
        Assert.Equal(1, harness.Recognizer.InitializeCalls);

        AppSettings updated = harness.Controller.CurrentSettings with
        {
            ThreadCount = 3
        };

        await harness.Controller.UpdateSettingsAsync(updated);

        Assert.Equal(2, harness.Recognizer.InitializeCalls);
        Assert.Equal(3, harness.Recognizer.LastThreadCount);
        Assert.True(harness.Controller.IsReady);
        Assert.Equal(3, harness.SettingsStore.Saved!.ThreadCount);
    }

    [Fact]
    public async Task UpdateSettings_UseGpuChange_IsSavedWithoutRestart()
    {
        await using var harness = new Harness();
        await harness.Controller.InitializeAsync();

        AppSettings gpuOff = harness.Controller.CurrentSettings with { UseGpu = false };
        await harness.Controller.UpdateSettingsAsync(gpuOff);

        Assert.Equal(1, harness.Recognizer.InitializeCalls);
        Assert.False(harness.SettingsStore.Saved!.UseGpu);
        Assert.False(harness.Controller.CurrentSettings.UseGpu);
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

    [Fact]
    public async Task WithAiPostProcessing_ReplacesRecognizedText_AndPassesThroughPolishingState()
    {
        await using var harness = new Harness(new AppSettings
        {
            MinRecordingDurationMs = 100,
            SilenceRmsThreshold = 0.001,
            ThreadCount = 2,
            AppendTrailingSpace = true,
            UseTextPostProcessing = true,
        });
        harness.Recognizer.RuntimeDescription = "GPU (Vulkan)";
        harness.Recognizer.ResultFactory = (_, _) => "я хачу сказать што эта программ очень удобная";
        harness.TextPostProcessor.Candidate = "Я хочу сказать, что эта программа очень удобная.";

        await harness.Controller.InitializeAsync();
        Assert.True(await harness.Controller.PressAsync(InputLanguage.Russian));
        await harness.Controller.ReleaseAsync();

        await TestWait.UntilAsync(
            () => harness.Controller.State == VoiceInputState.Idle && harness.Injector.Calls == 1,
            description: "улучшенный текст вставлен, состояние Idle");

        Assert.Equal(
            "Я хочу сказать, что эта программа очень удобная. ",
            Assert.Single(harness.Injector.Injections).Text);
        Assert.Equal(1, harness.TextPostProcessor.EnsureCalls);
        Assert.Equal(1, harness.TextPostProcessor.CorrectCalls);
        Assert.Equal(InputLanguage.Russian, harness.TextPostProcessor.LastLanguage);
        Assert.Equal("я хачу сказать што эта программ очень удобная", harness.TextPostProcessor.LastText);
        Assert.Equal(
            new[]
            {
                VoiceInputState.Recording,
                VoiceInputState.Recognizing,
                VoiceInputState.Polishing,
                VoiceInputState.Injecting,
                VoiceInputState.Idle
            },
            harness.States);
    }

    [Fact]
    public async Task WithAiPostProcessing_RejectedUnrelatedCandidate_FallsBackToOriginal()
    {
        await using var harness = new Harness(new AppSettings
        {
            MinRecordingDurationMs = 100,
            SilenceRmsThreshold = 0.001,
            ThreadCount = 2,
            AppendTrailingSpace = true,
            UseTextPostProcessing = true,
        });
        harness.Recognizer.RuntimeDescription = "GPU (Vulkan)";
        harness.Recognizer.ResultFactory = (_, _) => "вчера мы ходили в магазин и купили хлеб молоко и сыр";
        harness.TextPostProcessor.Candidate = "Привет, это проверка связи. Ты меня слышишь?";

        await harness.Controller.InitializeAsync();
        Assert.True(await harness.Controller.PressAsync(InputLanguage.Russian));
        await harness.Controller.ReleaseAsync();

        await TestWait.UntilAsync(
            () => harness.Controller.State == VoiceInputState.Idle && harness.Injector.Calls == 1,
            description: "исходный текст вставлен после отклонения");

        Assert.Equal(
            "вчера мы ходили в магазин и купили хлеб молоко и сыр ",
            Assert.Single(harness.Injector.Injections).Text);
        Assert.Equal(1, harness.TextPostProcessor.CorrectCalls);
        Assert.DoesNotContain(harness.Notifier.Messages, message => message.Severity == NotificationSeverity.Warning);
    }

    [Fact]
    public async Task WithAiPostProcessing_Timeout_FallsBackToOriginal()
    {
        await using var harness = new Harness(new AppSettings
        {
            MinRecordingDurationMs = 100,
            SilenceRmsThreshold = 0.001,
            ThreadCount = 2,
            AppendTrailingSpace = true,
            UseTextPostProcessing = true,
        });
        harness.Recognizer.RuntimeDescription = "GPU (Vulkan)";
        harness.Recognizer.ResultFactory = (_, _) => "программа работает быстро и стабильно но иногда путает слова";
        harness.TextPostProcessor.CorrectExceptionToThrow = new OperationCanceledException("timeout");

        await harness.Controller.InitializeAsync();
        Assert.True(await harness.Controller.PressAsync(InputLanguage.Russian));
        await harness.Controller.ReleaseAsync();

        await TestWait.UntilAsync(
            () => harness.Controller.State == VoiceInputState.Idle && harness.Injector.Calls == 1,
            description: "исходный текст вставлен после таймаута");

        Assert.Equal(
            "программа работает быстро и стабильно но иногда путает слова ",
            Assert.Single(harness.Injector.Injections).Text);
        Assert.Contains(harness.Logger.Entries, entry => entry.Contains("не успело", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task WithAiPostProcessing_Error_NotifiesAndFallsBackToOriginal()
    {
        await using var harness = new Harness(new AppSettings
        {
            MinRecordingDurationMs = 100,
            SilenceRmsThreshold = 0.001,
            ThreadCount = 2,
            AppendTrailingSpace = true,
            UseTextPostProcessing = true,
        });
        harness.Recognizer.RuntimeDescription = "GPU (Vulkan)";
        harness.Recognizer.ResultFactory = (_, _) => "программа работает быстро и стабильно но иногда путает слова";
        harness.TextPostProcessor.CorrectExceptionToThrow = new InvalidOperationException("модель недоступна");

        await harness.Controller.InitializeAsync();
        Assert.True(await harness.Controller.PressAsync(InputLanguage.Russian));
        await harness.Controller.ReleaseAsync();

        await TestWait.UntilAsync(
            () => harness.Controller.State == VoiceInputState.Idle && harness.Injector.Calls == 1,
            description: "исходный текст вставлен после ошибки ИИ");

        Assert.Equal(
            "программа работает быстро и стабильно но иногда путает слова ",
            Assert.Single(harness.Injector.Injections).Text);
        Assert.True(harness.Notifier.HasMessage(NotificationSeverity.Warning, "Не удалось улучшить текст с помощью ИИ"));
    }

    [Fact]
    public async Task WithAiPostProcessing_CancelDuringPolishing_AbortsWithoutInjection()
    {
        await using var harness = new Harness(new AppSettings
        {
            MinRecordingDurationMs = 100,
            SilenceRmsThreshold = 0.001,
            ThreadCount = 2,
            AppendTrailingSpace = true,
            UseTextPostProcessing = true,
        });
        harness.Recognizer.RuntimeDescription = "GPU (Vulkan)";
        harness.Recognizer.ResultFactory = (_, _) => "программа работает быстро и стабильно но иногда путает слова";
        harness.TextPostProcessor.Candidate = "Программа работает быстро и стабильно, но иногда путает слова.";
        harness.TextPostProcessor.CorrectGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        await harness.Controller.InitializeAsync();
        Assert.True(await harness.Controller.PressAsync(InputLanguage.Russian));
        await harness.Controller.ReleaseAsync();
        await TestWait.UntilAsync(
            () => harness.TextPostProcessor.CorrectCalls == 1 && harness.Controller.State == VoiceInputState.Polishing,
            description: "контроллер ждёт ответ LLM в состоянии Polishing");

        await harness.Controller.CancelAsync();

        await TestWait.UntilAsync(
            () => harness.Controller.State == VoiceInputState.Idle,
            description: "отмена во время улучшения текста возвращает Idle");
        Assert.Equal(VoiceInputState.Idle, harness.Controller.State);
        Assert.Equal(0, harness.Injector.Calls);
        Assert.Empty(harness.Injector.Injections);
    }

    [Fact]
    public async Task WithAiPostProcessing_ShortTextOrCpuMode_SkipsPostProcessor()
    {
        await using (var shortHarness = new Harness(new AppSettings
        {
            MinRecordingDurationMs = 100,
            SilenceRmsThreshold = 0.001,
            ThreadCount = 2,
            UseTextPostProcessing = true,
        }))
        {
            shortHarness.Recognizer.RuntimeDescription = "GPU (Vulkan)";
            shortHarness.Recognizer.ResultFactory = (_, _) => "привет мир";
            shortHarness.TextPostProcessor.Candidate = "Привет, мир!";

            await shortHarness.Controller.InitializeAsync();
            Assert.True(await shortHarness.Controller.PressAsync(InputLanguage.Russian));
            await shortHarness.Controller.ReleaseAsync();

            await TestWait.UntilAsync(
                () => shortHarness.Controller.State == VoiceInputState.Idle && shortHarness.Injector.Calls == 1,
                description: "короткий текст вставлен без ИИ");

            Assert.Equal("привет мир ", Assert.Single(shortHarness.Injector.Injections).Text);
            Assert.Equal(0, shortHarness.TextPostProcessor.EnsureCalls);
            Assert.Equal(0, shortHarness.TextPostProcessor.CorrectCalls);
            Assert.DoesNotContain(VoiceInputState.Polishing, shortHarness.States);
        }

        await using (var cpuHarness = new Harness(new AppSettings
        {
            MinRecordingDurationMs = 100,
            SilenceRmsThreshold = 0.001,
            ThreadCount = 2,
            UseTextPostProcessing = true,
            UseGpu = false,
        }))
        {
            cpuHarness.Recognizer.ResultFactory = (_, _) => "программа работает быстро и стабильно но иногда путает слова";
            cpuHarness.TextPostProcessor.Candidate = "Программа работает быстро и стабильно, но иногда путает слова.";

            await cpuHarness.Controller.InitializeAsync();
            Assert.True(await cpuHarness.Controller.PressAsync(InputLanguage.Russian));
            await cpuHarness.Controller.ReleaseAsync();

            await TestWait.UntilAsync(
                () => cpuHarness.Controller.State == VoiceInputState.Idle && cpuHarness.Injector.Calls == 1,
                description: "на CPU текст вставлен без ИИ");

            Assert.Equal(
                "программа работает быстро и стабильно но иногда путает слова ",
                Assert.Single(cpuHarness.Injector.Injections).Text);
            Assert.Equal(0, cpuHarness.TextPostProcessor.EnsureCalls);
            Assert.Equal(0, cpuHarness.TextPostProcessor.CorrectCalls);
        }
    }

    [Fact]
    public async Task PressRelease_WhenFinalPassIsEmptyButPreviewHasText_InjectsPreviewWord()
    {
        await using var harness = new Harness(new AppSettings
        {
            MinRecordingDurationMs = 100,
            SilenceRmsThreshold = 0.001,
            ThreadCount = 2,
            AppendTrailingSpace = true,
            UseTextPostProcessing = false
        });
        var session = new FakeStreamingSpeechSession(InputLanguage.Russian);
        harness.Recognizer.StreamingSessionFactory = _ => session;
        harness.Recognizer.ResultFactory = (_, _) => string.Empty;

        await harness.Controller.InitializeAsync();
        Assert.True(await harness.Controller.PressAsync(InputLanguage.Russian));
        session.RaisePreview("Ханчжоу");
        await harness.Controller.ReleaseAsync();

        await TestWait.UntilAsync(
            () => harness.Controller.State == VoiceInputState.Idle && harness.Injector.Calls == 1,
            description: "слово из предпросмотра вставлено, состояние Idle");

        Assert.Equal("Ханчжоу ", Assert.Single(harness.Injector.Injections).Text);
        Assert.DoesNotContain(
            harness.Notifier.Messages,
            message => message.Message.Contains("Речь не распознана", StringComparison.Ordinal));
        Assert.Contains(
            harness.Logger.Entries,
            entry => entry.Contains("живого предпросмотра", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task PressRelease_PreviewTextDoesNotLeakIntoNextSession()
    {
        await using var harness = new Harness(new AppSettings
        {
            MinRecordingDurationMs = 100,
            SilenceRmsThreshold = 0.001,
            ThreadCount = 2,
            UseTextPostProcessing = false
        });
        var firstSession = new FakeStreamingSpeechSession(InputLanguage.Russian);
        var secondSession = new FakeStreamingSpeechSession(InputLanguage.Russian);
        int call = 0;
        harness.Recognizer.StreamingSessionFactory = _ => call++ == 0 ? firstSession : secondSession;
        harness.Recognizer.ResultFactory = (_, _) => string.Empty;

        await harness.Controller.InitializeAsync();
        Assert.True(await harness.Controller.PressAsync(InputLanguage.Russian));
        firstSession.RaisePreview("Ханчжоу");
        await harness.Controller.ReleaseAsync();
        await TestWait.UntilAsync(
            () => harness.Controller.State == VoiceInputState.Idle && harness.Injector.Calls == 1,
            description: "первое слово вставлено");

        Assert.True(await harness.Controller.PressAsync(InputLanguage.Russian));
        await harness.Controller.ReleaseAsync();
        await TestWait.UntilAsync(
            () => harness.Controller.State == VoiceInputState.Idle
                  && harness.Notifier.HasMessage(NotificationSeverity.Warning, "Речь не распознана"),
            description: "вторая пустая сессия не использует старый предпросмотр");

        Assert.Equal("Ханчжоу ", Assert.Single(harness.Injector.Injections).Text);
    }

    [Fact]
    public async Task PressRelease_WithParagraphBreaks_InjectsSingleLineWithoutEnter()
    {
        await using var harness = new Harness(new AppSettings
        {
            MinRecordingDurationMs = 100,
            SilenceRmsThreshold = 0.001,
            ThreadCount = 2,
            AppendTrailingSpace = true,
            UseTextPostProcessing = false,
            PressEnterAfterInsert = false
        });
        harness.Recognizer.ResultFactory = (_, _) => "Первое предложение.\n\nВторое предложение.\nТретье предложение.";

        await harness.Controller.InitializeAsync();
        Assert.True(await harness.Controller.PressAsync(InputLanguage.Russian));
        await harness.Controller.ReleaseAsync();

        await TestWait.UntilAsync(
            () => harness.Controller.State == VoiceInputState.Idle && harness.Injector.Calls == 1,
            description: "длинный текст вставлен одной строкой");

        string injected = Assert.Single(harness.Injector.Injections).Text;
        Assert.Equal("Первое предложение. Второе предложение. Третье предложение. ", injected);
        Assert.DoesNotContain('\n', injected);
        Assert.DoesNotContain('\r', injected);
        Assert.Equal(0, harness.Injector.PressEnterCalls);
    }

    [Fact]
    public async Task PressRelease_WithPressEnterOption_PressesEnterAfterInjection()
    {
        await using var harness = new Harness(new AppSettings
        {
            MinRecordingDurationMs = 100,
            SilenceRmsThreshold = 0.001,
            ThreadCount = 2,
            AppendTrailingSpace = true,
            UseTextPostProcessing = false,
            PressEnterAfterInsert = true
        });

        await harness.Controller.InitializeAsync();
        Assert.True(await harness.Controller.PressAsync(InputLanguage.Russian));
        await harness.Controller.ReleaseAsync();

        await TestWait.UntilAsync(
            () => harness.Controller.State == VoiceInputState.Idle && harness.Injector.PressEnterCalls == 1,
            description: "текст вставлен, Enter нажат, состояние Idle");

        Assert.Equal("привет мир ", Assert.Single(harness.Injector.Injections).Text);
        Assert.Equal(new[] { "inject", "enter" }, harness.Injector.Events.ToArray());
    }

    [Fact]
    public async Task PressRelease_WithoutPressEnterOption_DoesNotPressEnter()
    {
        await using var harness = new Harness(new AppSettings
        {
            MinRecordingDurationMs = 100,
            SilenceRmsThreshold = 0.001,
            ThreadCount = 2,
            UseTextPostProcessing = false
        });

        await harness.Controller.InitializeAsync();
        Assert.True(await harness.Controller.PressAsync(InputLanguage.Russian));
        await harness.Controller.ReleaseAsync();

        await TestWait.UntilAsync(
            () => harness.Controller.State == VoiceInputState.Idle && harness.Injector.Calls == 1,
            description: "текст вставлен, состояние Idle");

        Assert.Equal(0, harness.Injector.PressEnterCalls);
        Assert.Equal(new[] { "inject" }, harness.Injector.Events.ToArray());
    }

    [Fact]
    public async Task PressRelease_WhenEnterFails_StillInsertsAndNotifies()
    {
        await using var harness = new Harness(new AppSettings
        {
            MinRecordingDurationMs = 100,
            SilenceRmsThreshold = 0.001,
            ThreadCount = 2,
            UseTextPostProcessing = false,
            PressEnterAfterInsert = true
        });
        harness.Injector.EnterExceptionToThrow = new InvalidOperationException("не удалось нажать Enter");

        await harness.Controller.InitializeAsync();
        Assert.True(await harness.Controller.PressAsync(InputLanguage.Russian));
        await harness.Controller.ReleaseAsync();

        await TestWait.UntilAsync(
            () => harness.Controller.State == VoiceInputState.Idle
                  && harness.Notifier.HasMessage(NotificationSeverity.Warning, "Текст вставлен, но Enter"),
            description: "текст вставлен, показано предупреждение о Enter");

        Assert.Equal("привет мир ", Assert.Single(harness.Injector.Injections).Text);
        Assert.Equal(1, harness.Injector.PressEnterCalls);
    }

    [Fact]
    public async Task ReleaseWithCtrlHeld_SkipsAiPolishing_AndInjectsRawText()
    {
        await using var harness = new Harness(new AppSettings
        {
            MinRecordingDurationMs = 100,
            SilenceRmsThreshold = 0.001,
            ThreadCount = 2,
            AppendTrailingSpace = true,
            UseTextPostProcessing = true,
            UseGpu = true
        });
        harness.Recognizer.ResultFactory = (_, _) => "программа работает быстро и стабильно но иногда путает слова";
        harness.TextPostProcessor.Candidate = "Программа работает быстро и стабильно, но иногда путает слова.";

        await harness.Controller.InitializeAsync();
        Assert.True(await harness.Controller.PressAsync(InputLanguage.Russian));
        await harness.Controller.ReleaseAsync(skipTextPostProcessing: true);

        await TestWait.UntilAsync(
            () => harness.Controller.State == VoiceInputState.Idle && harness.Injector.Calls == 1,
            description: "исходный текст вставлен без ИИ, состояние Idle");

        Assert.Equal(
            "программа работает быстро и стабильно но иногда путает слова ",
            Assert.Single(harness.Injector.Injections).Text);
        Assert.Equal(0, harness.TextPostProcessor.EnsureCalls);
        Assert.Equal(0, harness.TextPostProcessor.CorrectCalls);
        Assert.DoesNotContain(VoiceInputState.Polishing, harness.States);
        Assert.Contains(
            harness.Logger.Entries,
            entry => entry.Contains("Ctrl", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task PressRelease_WithStreamingSession_ShowsPreviewAndInjectsFinishedText()
    {
        await using var harness = new Harness(new AppSettings
        {
            MinRecordingDurationMs = 100,
            SilenceRmsThreshold = 0.001,
            ThreadCount = 2,
            UseTextPostProcessing = false
        });
        var session = new FakeStreamingSpeechSession(InputLanguage.Russian);
        harness.Recognizer.StreamingSessionFactory = _ => session;
        harness.Recognizer.ResultFactory = (_, _) => "Привет, это проверка голосового ввода.";
        var previews = new List<string>();
        harness.Controller.PreviewChanged += (_, e) =>
        {
            lock (previews)
            {
                previews.Add(e.Text);
            }
        };

        await harness.Controller.InitializeAsync();
        Assert.True(await harness.Controller.PressAsync(InputLanguage.Russian));

        float[] chunk = { 0.1f, 0.2f, 0.1f };
        harness.Recorder.RaiseAudio(chunk);
        session.RaisePreview("Привет, это");
        session.RaisePreview("Привет, это проверка");

        await harness.Controller.ReleaseAsync();
        await TestWait.UntilAsync(
            () => harness.Controller.State == VoiceInputState.Idle && harness.Injector.Calls == 1,
            description: "потоковый текст вставлен, состояние Idle");

        Assert.Equal("Привет, это проверка голосового ввода. ", Assert.Single(harness.Injector.Injections).Text);
        Assert.Equal(1, harness.Recognizer.StartStreamingCalls);
        Assert.Equal(InputLanguage.Russian, harness.Recognizer.LastStreamingLanguage);
        Assert.Equal(1, session.PushCalls);
        Assert.Equal(0, session.FinishCalls);
        Assert.True(session.Disposed);
        Assert.Equal(1, harness.Recognizer.RecognizeCalls);
        Assert.Equal(new[] { "Привет, это", "Привет, это проверка" }, previews);
    }

    [Fact]
    public async Task PressRelease_WithoutStreamingSession_StillInjectsFileRecognition()
    {
        await using var harness = new Harness(new AppSettings
        {
            MinRecordingDurationMs = 100,
            SilenceRmsThreshold = 0.001,
            ThreadCount = 2,
            UseTextPostProcessing = false
        });
        harness.Recognizer.ResultFactory = (_, _) => "резервный текст";

        await harness.Controller.InitializeAsync();
        Assert.True(await harness.Controller.PressAsync(InputLanguage.Russian));
        await harness.Controller.ReleaseAsync();

        await TestWait.UntilAsync(
            () => harness.Controller.State == VoiceInputState.Idle && harness.Injector.Calls == 1,
            description: "резервный текст вставлен, состояние Idle");

        Assert.Equal("резервный текст ", Assert.Single(harness.Injector.Injections).Text);
        Assert.Equal(1, harness.Recognizer.StartStreamingCalls);
        Assert.Equal(1, harness.Recognizer.RecognizeCalls);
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
            TextPostProcessor = new FakeTextPostProcessor();
            Notifier = new FakeNotifier();
            Logger = new FakeLogger();

            Controller = new VoiceInputController(
                Recorder,
                Recognizer,
                Injector,
                TextPostProcessor,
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

        public FakeTextPostProcessor TextPostProcessor { get; }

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
