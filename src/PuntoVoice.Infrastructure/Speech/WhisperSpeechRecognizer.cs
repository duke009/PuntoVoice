using System.Diagnostics;
using System.Text;
using PuntoVoice.Application.Abstractions;
using PuntoVoice.Core;
using Whisper.net;
using Whisper.net.LibraryLoader;
using InputLanguage = PuntoVoice.Core.InputLanguage;

namespace PuntoVoice.Infrastructure.Speech;

public sealed class WhisperSpeechRecognizer : ISpeechRecognizer
{
    private readonly WhisperModelManager _modelManager;
    private readonly IAppLogger _logger;
    private readonly SemaphoreSlim _gate = new(1, 1);

    private WhisperFactory? _factory;
    private int _threads = 4;
    private string _runtimeDescription = "CPU";
    private int _disposed;

    public WhisperSpeechRecognizer(WhisperModelManager modelManager, IAppLogger logger)
    {
        _modelManager = modelManager ?? throw new ArgumentNullException(nameof(modelManager));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    public bool IsReady => Volatile.Read(ref _factory) is not null;

    public string RuntimeDescription => Volatile.Read(ref _runtimeDescription);

    public async Task InitializeAsync(
        string modelId,
        int threadCount,
        bool useGpu,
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

            // Сначала освобождаем старую фабрику: два одновременно живых контекста whisper.cpp
            // на одном рантайме могут приводить к повреждению памяти при перезагрузке модели.
            WhisperFactory? oldFactory = Interlocked.Exchange(ref _factory, null);
            oldFactory?.Dispose();

            (WhisperFactory Factory, string Description, bool GpuActive, bool VulkanAvailable) loaded;
            try
            {
                loaded = await Task
                    .Run(() => CreateFactory(modelPath, useGpu), cancellationToken)
                    .ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                throw new ModelProvisioningException(
                    "Не удалось загрузить модель Whisper. Файл модели может быть повреждён — удалите его и попробуйте скачать заново.",
                    ex);
            }

            Volatile.Write(ref _factory, loaded.Factory);
            _threads = Math.Max(1, threadCount);
            Volatile.Write(ref _runtimeDescription, loaded.Description);

            if (useGpu && !loaded.GpuActive)
            {
                _logger.Warn(loaded.VulkanAvailable
                    ? "GPU-ускорение выключено в настройках — распознавание идёт на CPU."
                    : "GPU-ускорение запрошено, но Vulkan-совместимая видеокарта или драйвер не найдены — используется CPU.");
            }

            _logger.Info($"Whisper-модель '{modelId}' загружена в память, устройство: {loaded.Description}, потоков CPU: {_threads}.");

            // Первый инференс на Vulkan дольше следующих: прогреваем пайплайн на тишине,
            // чтобы первая реальная диктовка не ждала инициализацию GPU.
            if (loaded.GpuActive)
            {
                await WarmUpGpuAsync(loaded.Factory, _threads, cancellationToken).ConfigureAwait(false);
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task WarmUpGpuAsync(WhisperFactory factory, int threads, CancellationToken cancellationToken)
    {
        var stopwatch = Stopwatch.StartNew();
        try
        {
            using WhisperProcessor processor = factory.CreateBuilder()
                .WithLanguage("en")
                .WithThreads(threads)
                .WithNoContext()
                .Build();

            var silence = new float[AudioClip.WhisperSampleRate / 2];
            await foreach (SegmentData _ in processor.ProcessAsync(silence, cancellationToken).ConfigureAwait(false))
            {
            }

            _logger.Info($"GPU-пайплайн прогрет за {stopwatch.ElapsedMilliseconds} мс.");
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.Warn("Не удалось прогреть GPU-пайплайн; первый запрос может быть медленнее.", ex);
        }
    }

    private static (WhisperFactory Factory, string Description, bool GpuActive, bool VulkanAvailable) CreateFactory(
        string modelPath,
        bool useGpu)
    {
        // При включённом GPU сначала пробуем Vulkan; при отсутствии GPU/драйвера Whisper.net сам откатится на CPU.
        RuntimeOptions.LibraryPath = null;
        RuntimeOptions.RuntimeLibraryOrder = useGpu
            ? new List<RuntimeLibrary> { RuntimeLibrary.Vulkan, RuntimeLibrary.Cpu }
            : new List<RuntimeLibrary> { RuntimeLibrary.Cpu };

        // Принудительно инициализируем нативный рантайм один раз, чтобы узнать, что реально загрузилось.
        if (RuntimeOptions.LoadedLibrary is null)
        {
            _ = WhisperFactory.GetRuntimeInfo();
        }

        bool vulkanAvailable = RuntimeOptions.LoadedLibrary == RuntimeLibrary.Vulkan;
        bool gpuActive = useGpu && vulkanAvailable;
        string description = gpuActive ? "GPU (Vulkan)" : "CPU";

        WhisperFactory factory = WhisperFactory.FromPath(
            modelPath,
            new WhisperFactoryOptions { UseGpu = gpuActive });

        return (factory, description, gpuActive, vulkanAvailable);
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
