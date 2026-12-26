using System.Text;
using PuntoVoice.Application.Abstractions;
using PuntoVoice.Core;
using Whisper.net;
using InputLanguage = PuntoVoice.Core.InputLanguage;

namespace PuntoVoice.Infrastructure.Speech;

public sealed class WhisperSpeechRecognizer : ISpeechRecognizer
{
    private readonly WhisperModelManager _modelManager;
    private readonly IAppLogger _logger;
    private readonly SemaphoreSlim _gate = new(1, 1);

    private WhisperFactory? _factory;
    private int _threads = 4;
    private int _disposed;

    public WhisperSpeechRecognizer(WhisperModelManager modelManager, IAppLogger logger)
    {
        _modelManager = modelManager ?? throw new ArgumentNullException(nameof(modelManager));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    public bool IsReady => Volatile.Read(ref _factory) is not null;

    public async Task InitializeAsync(
        string modelId,
        int threadCount,
        IProgress<ModelProgress>? progress,
        CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);

        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            string modelPath = await _modelManager
                .EnsureModelAsync(modelId, progress, cancellationToken)
                .ConfigureAwait(false);

            long modelBytes = new FileInfo(modelPath).Length;
            progress?.Report(new ModelProgress(
                modelId,
                ModelProgressStage.Loading,
                modelBytes,
                modelBytes));

            cancellationToken.ThrowIfCancellationRequested();

            WhisperFactory newFactory;
            try
            {
                newFactory = await Task
                    .Run(() => WhisperFactory.FromPath(modelPath), cancellationToken)
                    .ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                throw new ModelProvisioningException(
                    "Не удалось загрузить модель Whisper. Файл модели может быть повреждён — удалите его и попробуйте скачать заново.",
                    ex);
            }

            WhisperFactory? oldFactory = Interlocked.Exchange(ref _factory, newFactory);
            _threads = Math.Max(1, threadCount);
            oldFactory?.Dispose();
            _logger.Info($"Whisper-модель '{modelId}' загружена в память, потоков CPU: {_threads}.");
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<Transcript> RecognizeAsync(
        AudioClip audio,
        InputLanguage language,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(audio);
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);

        if (audio.SampleRate != AudioClip.WhisperSampleRate)
        {
            throw new InvalidOperationException(
                $"Whisper ожидает аудио с частотой {AudioClip.WhisperSampleRate} Гц, получено {audio.SampleRate} Гц.");
        }

        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            WhisperFactory factory = Volatile.Read(ref _factory)
                ?? throw new InvalidOperationException("Модель распознавания ещё не загружена.");

            int threads = _threads;
            var textBuilder = new StringBuilder(capacity: 256);

            using WhisperProcessor processor = factory.CreateBuilder()
                .WithLanguage(language.ToWhisperCode())
                .WithThreads(threads)
                .WithNoContext()
                .Build();

            await foreach (SegmentData segment in processor
                               .ProcessAsync(audio.Samples, cancellationToken)
                               .ConfigureAwait(false))
            {
                if (!string.IsNullOrEmpty(segment.Text))
                {
                    textBuilder.Append(segment.Text);
                }
            }

            return new Transcript(textBuilder.ToString(), language);
        }
        finally
        {
            _gate.Release();
        }
    }

    public ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return ValueTask.CompletedTask;
        }

        WhisperFactory? factory = Interlocked.Exchange(ref _factory, null);
        factory?.Dispose();
        _gate.Dispose();
        return ValueTask.CompletedTask;
    }
}
