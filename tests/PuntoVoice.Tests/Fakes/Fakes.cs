using System.Collections.Concurrent;
using System.Diagnostics;
using PuntoVoice.Application.Abstractions;
using PuntoVoice.Core;

namespace PuntoVoice.Tests.Fakes;

internal sealed class FakeAudioRecorder : IAudioRecorder
{
    private int _startCalls;
    private int _stopCalls;

    public bool IsRecording { get; private set; }

    public event EventHandler<float>? LevelChanged;

    public event EventHandler<AudioDataEventArgs>? AudioDataAvailable;

    public AudioClip ClipToReturn { get; set; } = TestAudio.CreateTone(1_000, 0.2f);

    public Exception? StartException { get; set; }

    public int LastDeviceNumber { get; private set; } = int.MinValue;

    public int StartCalls => Volatile.Read(ref _startCalls);

    public int StopCalls => Volatile.Read(ref _stopCalls);

    public bool Disposed { get; private set; }

    public Task StartAsync(int deviceNumber, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        Interlocked.Increment(ref _startCalls);
        LastDeviceNumber = deviceNumber;

        if (StartException is not null)
        {
            throw StartException;
        }

        IsRecording = true;
        return Task.CompletedTask;
    }

    public Task<AudioClip> StopAsync(CancellationToken cancellationToken = default)
    {
        Interlocked.Increment(ref _stopCalls);
        IsRecording = false;
        return Task.FromResult(ClipToReturn);
    }

    public ValueTask DisposeAsync()
    {
        Disposed = true;
        IsRecording = false;
        return ValueTask.CompletedTask;
    }

    public void RaiseLevel(float level) => LevelChanged?.Invoke(this, level);

    public void RaiseAudio(float[] samples) => AudioDataAvailable?.Invoke(this, new AudioDataEventArgs(samples));
}

internal sealed class FakeSpeechRecognizer : ISpeechRecognizer
{
    private int _ready = 1;
    private int _initializeCalls;
    private int _recognizeCalls;

    public bool IsReady
    {
        get => Volatile.Read(ref _ready) == 1;
        set => Volatile.Write(ref _ready, value ? 1 : 0);
    }

    public string RuntimeDescription { get; set; } = "TinyASR (CPU)";

    public int InitializeCalls => Volatile.Read(ref _initializeCalls);

    public int RecognizeCalls => Volatile.Read(ref _recognizeCalls);

    public int StartStreamingCalls => Volatile.Read(ref _startStreamingCalls);

    private int _startStreamingCalls;

    public int LastThreadCount { get; private set; }

    public Func<InputLanguage, IStreamingSpeechSession?>? StreamingSessionFactory { get; set; }

    public InputLanguage? LastStreamingLanguage { get; private set; }

    public InputLanguage? LastLanguage { get; private set; }

    public AudioClip? LastAudio { get; private set; }

    public Exception? InitializeException { get; set; }

    public Exception? RecognizeException { get; set; }

    public bool BlockRecognition { get; set; }

    public TaskCompletionSource? RecognitionGate { get; set; }

    public TaskCompletionSource RecognitionStarted { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public Func<AudioClip, InputLanguage, string> ResultFactory { get; set; } = (_, _) => "привет мир";

    public bool Disposed { get; private set; }

    public Task InitializeAsync(
        int threadCount,
        IProgress<ModelProgress>? progress,
        CancellationToken cancellationToken = default)
    {
        Interlocked.Increment(ref _initializeCalls);
        LastThreadCount = threadCount;
        progress?.Report(new ModelProgress("tinyasr", ModelProgressStage.Downloading, 50, 100));

        if (InitializeException is not null)
        {
            IsReady = false;
            throw InitializeException;
        }

        IsReady = true;
        progress?.Report(new ModelProgress("tinyasr", ModelProgressStage.Loading, 100, 100));
        return Task.CompletedTask;
    }

    public Task<IStreamingSpeechSession?> StartStreamingAsync(
        InputLanguage language,
        CancellationToken cancellationToken = default)
    {
        Interlocked.Increment(ref _startStreamingCalls);
        LastStreamingLanguage = language;
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult(StreamingSessionFactory?.Invoke(language));
    }

    public async Task<Transcript> RecognizeAsync(
        AudioClip audio,
        InputLanguage language,
        CancellationToken cancellationToken = default)
    {
        Interlocked.Increment(ref _recognizeCalls);
        LastAudio = audio;
        LastLanguage = language;
        RecognitionStarted.TrySetResult();

        if (BlockRecognition)
        {
            await Task.Delay(Timeout.Infinite, cancellationToken).ConfigureAwait(false);
        }
        else if (RecognitionGate is not null)
        {
            await RecognitionGate.Task.WaitAsync(cancellationToken).ConfigureAwait(false);
        }

        cancellationToken.ThrowIfCancellationRequested();

        if (RecognizeException is not null)
        {
            throw RecognizeException;
        }

        return new Transcript(ResultFactory(audio, language), language);
    }

    public ValueTask DisposeAsync()
    {
        Disposed = true;
        IsReady = false;
        return ValueTask.CompletedTask;
    }
}

internal sealed class FakeStreamingSpeechSession : IStreamingSpeechSession
{
    private int _pushCalls;
    private int _finishCalls;

    public FakeStreamingSpeechSession(InputLanguage language)
    {
        Language = language;
        FinishResult = new Transcript(string.Empty, language);
    }

    public InputLanguage Language { get; }

    public event EventHandler<SpeechPreviewEventArgs>? PreviewChanged;

    public int PushCalls => Volatile.Read(ref _pushCalls);

    public int FinishCalls => Volatile.Read(ref _finishCalls);

    public ConcurrentQueue<float[]> Pushes { get; } = new();

    public Transcript FinishResult { get; set; }

    public Exception? FinishException { get; set; }

    public TaskCompletionSource? FinishGate { get; set; }

    public bool Disposed { get; private set; }

    public void Push(float[] samples)
    {
        Interlocked.Increment(ref _pushCalls);
        Pushes.Enqueue(samples);
    }

    public async Task<Transcript> FinishAsync(CancellationToken cancellationToken = default)
    {
        Interlocked.Increment(ref _finishCalls);
        cancellationToken.ThrowIfCancellationRequested();
        if (FinishGate is not null)
        {
            await FinishGate.Task.WaitAsync(cancellationToken).ConfigureAwait(false);
        }

        if (FinishException is not null)
        {
            throw FinishException;
        }

        return FinishResult;
    }

    public void RaisePreview(string text) =>
        PreviewChanged?.Invoke(this, new SpeechPreviewEventArgs(text));

    public ValueTask DisposeAsync()
    {
        Disposed = true;
        return ValueTask.CompletedTask;
    }
}

internal sealed class FakeTextInjector : ITextInjector
{
    private int _calls;
    private int _pressEnterCalls;

    public int Calls => Volatile.Read(ref _calls);

    public int PressEnterCalls => Volatile.Read(ref _pressEnterCalls);

    public ConcurrentQueue<(string Text, InjectionMode Mode)> Injections { get; } = new();

    public ConcurrentQueue<string> Events { get; } = new();

    public Exception? ExceptionToThrow { get; set; }

    public Exception? EnterExceptionToThrow { get; set; }

    public Task InjectAsync(string text, InjectionMode mode, CancellationToken cancellationToken = default)
    {
        Interlocked.Increment(ref _calls);
        cancellationToken.ThrowIfCancellationRequested();

        if (ExceptionToThrow is not null)
        {
            throw ExceptionToThrow;
        }

        Injections.Enqueue((text, mode));
        Events.Enqueue("inject");
        return Task.CompletedTask;
    }

    public Task PressEnterAsync(CancellationToken cancellationToken = default)
    {
        Interlocked.Increment(ref _pressEnterCalls);
        cancellationToken.ThrowIfCancellationRequested();

        if (EnterExceptionToThrow is not null)
        {
            throw EnterExceptionToThrow;
        }

        Events.Enqueue("enter");
        return Task.CompletedTask;
    }
}

internal sealed class FakeTextPostProcessor : ITextPostProcessor
{
    private int _ensureCalls;
    private int _correctCalls;

    public bool IsAvailable { get; set; } = true;

    public int EnsureCalls => Volatile.Read(ref _ensureCalls);

    public int CorrectCalls => Volatile.Read(ref _correctCalls);

    public string Candidate { get; set; } = string.Empty;

    public Exception? EnsureExceptionToThrow { get; set; }

    public Exception? CorrectExceptionToThrow { get; set; }

    public TaskCompletionSource? CorrectGate { get; set; }

    public InputLanguage? LastLanguage { get; private set; }

    public string? LastText { get; private set; }

    public Task EnsureReadyAsync(
        InputLanguage language,
        IProgress<ModelProgress>? progress,
        CancellationToken cancellationToken = default)
    {
        Interlocked.Increment(ref _ensureCalls);
        LastLanguage = language;
        cancellationToken.ThrowIfCancellationRequested();

        if (EnsureExceptionToThrow is not null)
        {
            throw EnsureExceptionToThrow;
        }

        progress?.Report(new ModelProgress(
            language == InputLanguage.Russian ? "text-ru" : "text-en",
            ModelProgressStage.Loading,
            100,
            100));
        return Task.CompletedTask;
    }

    public async Task<string> CorrectAsync(
        string text,
        InputLanguage language,
        CancellationToken cancellationToken = default)
    {
        Interlocked.Increment(ref _correctCalls);
        LastLanguage = language;
        LastText = text;
        cancellationToken.ThrowIfCancellationRequested();

        if (CorrectExceptionToThrow is not null)
        {
            throw CorrectExceptionToThrow;
        }

        if (CorrectGate is not null)
        {
            await CorrectGate.Task.WaitAsync(cancellationToken).ConfigureAwait(false);
        }

        return Candidate;
    }

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;
}

internal sealed class FakeSettingsStore : ISettingsStore
{
    private int _saveCalls;

    public AppSettings Settings { get; set; } = new AppSettings().Normalize();

    public AppSettings? Saved { get; private set; }

    public int SaveCalls => Volatile.Read(ref _saveCalls);

    public Exception? LoadException { get; set; }

    public Exception? SaveException { get; set; }

    public Task<AppSettings> LoadAsync(CancellationToken cancellationToken = default)
    {
        if (LoadException is not null)
        {
            throw LoadException;
        }

        return Task.FromResult(Settings);
    }

    public Task SaveAsync(AppSettings settings, CancellationToken cancellationToken = default)
    {
        Interlocked.Increment(ref _saveCalls);
        if (SaveException is not null)
        {
            throw SaveException;
        }

        Saved = settings.Normalize();
        Settings = Saved;
        return Task.CompletedTask;
    }
}

internal sealed class FakeNotifier : IUserNotifier
{
    public ConcurrentQueue<UserNotification> Messages { get; } = new();

    public void Notify(UserNotification notification) => Messages.Enqueue(notification);

    public bool HasMessage(NotificationSeverity severity, string fragment) =>
        Messages.Any(message => message.Severity == severity && message.Message.Contains(fragment, StringComparison.OrdinalIgnoreCase));
}

internal sealed class FakeLogger : IAppLogger
{
    public ConcurrentQueue<string> Entries { get; } = new();

    public void Info(string message) => Entries.Enqueue("INFO " + message);

    public void Warn(string message, Exception? exception = null) =>
        Entries.Enqueue("WARN " + message + (exception is null ? string.Empty : " | " + exception.Message));

    public void Error(string message, Exception? exception = null) =>
        Entries.Enqueue("ERROR " + message + (exception is null ? string.Empty : " | " + exception.Message));
}

internal static class TestAudio
{
    public static AudioClip CreateTone(int milliseconds, float amplitude = 0.2f, int sampleRate = AudioClip.DefaultSampleRate)
    {
        int sampleCount = (int)(sampleRate * (milliseconds / 1000d));
        var samples = new float[sampleCount];
        Array.Fill(samples, amplitude);
        return new AudioClip(samples, sampleRate);
    }

    public static AudioClip CreateSilence(int milliseconds, int sampleRate = AudioClip.DefaultSampleRate)
    {
        int sampleCount = (int)(sampleRate * (milliseconds / 1000d));
        return new AudioClip(new float[sampleCount], sampleRate);
    }
}

internal static class TestWait
{
    public static async Task UntilAsync(
        Func<bool> condition,
        int timeoutMilliseconds = 4_000,
        string description = "condition")
    {
        var stopwatch = Stopwatch.StartNew();
        while (!condition())
        {
            if (stopwatch.ElapsedMilliseconds > timeoutMilliseconds)
            {
                throw new TimeoutException($"Не дождались: {description} (за {timeoutMilliseconds} мс).");
            }

            await Task.Delay(10).ConfigureAwait(false);
        }
    }
}
