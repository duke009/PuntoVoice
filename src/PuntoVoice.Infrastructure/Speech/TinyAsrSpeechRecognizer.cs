using System.Runtime.InteropServices;
using System.Text.Json;
using PuntoVoice.Application.Abstractions;
using PuntoVoice.Core;
using InputLanguage = PuntoVoice.Core.InputLanguage;

namespace PuntoVoice.Infrastructure.Speech;

public sealed class TinyAsrSpeechRecognizer : ISpeechRecognizer
{
    private readonly TinyAsrModelCatalog _catalog;
    private readonly TinyAsrModelManager _modelManager;
    private readonly IAppLogger _logger;
    private readonly SemaphoreSlim _lifecycleGate = new(1, 1);

    private IntPtr _models;
    private int _threads = 4;
    private int _disposed;

    public TinyAsrSpeechRecognizer(
        TinyAsrModelCatalog catalog,
        TinyAsrModelManager modelManager,
        IAppLogger logger)
    {
        _catalog = catalog ?? throw new ArgumentNullException(nameof(catalog));
        _modelManager = modelManager ?? throw new ArgumentNullException(nameof(modelManager));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    public bool IsReady => Volatile.Read(ref _models) != IntPtr.Zero;

    public string RuntimeDescription => "TinyASR (CPU)";

    public async Task InitializeAsync(
        int threadCount,
        IProgress<ModelProgress>? progress,
        CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);

        await _lifecycleGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            TinyAsrModelSet modelSet = _catalog.Get(TinyAsrModelCatalog.DefaultModelId);
            TinyAsrModelPaths paths = await _modelManager
                .EnsureModelAsync(modelSet.Id, progress, cancellationToken)
                .ConfigureAwait(false);

            long totalRawBytes = modelSet.Files.Sum(file => file.RawSizeBytes);
            progress?.Report(new ModelProgress(
                modelSet.Id,
                ModelProgressStage.Loading,
                totalRawBytes,
                totalRawBytes));

            cancellationToken.ThrowIfCancellationRequested();

            FreeModels();
            (IntPtr Models, int Threads) loaded = await Task
                .Run(() => LoadNative(paths, threadCount, modelSet), cancellationToken)
                .ConfigureAwait(false);

            Volatile.Write(ref _models, loaded.Models);
            _threads = loaded.Threads;

            _logger.Info(
                $"Модель TinyASR ({modelSet.DisplayName}) загружена: " +
                $"языки {FormatLanguages(loaded.Models)}, потоков CPU: {_threads}, устройство: CPU.");
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (ModelProvisioningException)
        {
            throw;
        }
        catch (Exception ex)
        {
            throw new ModelProvisioningException(
                "Не удалось инициализировать распознавание TinyASR. " +
                "Проверьте файлы модели в папке models\\tinyasr или удалите их и скачайте заново.",
                ex);
        }
        finally
        {
            _lifecycleGate.Release();
        }
    }

    public Task<IStreamingSpeechSession?> StartStreamingAsync(
        InputLanguage language,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);

        IntPtr models = Volatile.Read(ref _models);
        if (models == IntPtr.Zero)
        {
            throw new InvalidOperationException("Модель распознавания TinyASR ещё не загружена.");
        }

        IStreamingSpeechSession session = new TinyAsrStreamingSession(models, language, _logger);
        return Task.FromResult<IStreamingSpeechSession?>(session);
    }

    public async Task<Transcript> RecognizeAsync(
        AudioClip audio,
        InputLanguage language,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(audio);
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);

        if (audio.SampleRate != AudioClip.DefaultSampleRate)
        {
            throw new InvalidOperationException(
                $"TinyASR ожидает аудио с частотой {AudioClip.DefaultSampleRate} Гц, получено {audio.SampleRate} Гц.");
        }

        IntPtr models = Volatile.Read(ref _models);
        if (models == IntPtr.Zero)
        {
            throw new InvalidOperationException("Модель распознавания TinyASR ещё не загружена.");
        }

        cancellationToken.ThrowIfCancellationRequested();
        string langCode = language == InputLanguage.Russian ? "ru" : "en";
        IntPtr file = IntPtr.Zero;
        IntPtr error = TinyAsrNative.AllocateErrorBuffer();
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            file = TinyAsrNative.tinyasr_file_new(models, langCode, 4, error, TinyAsrNative.ErrSize);
            if (file == IntPtr.Zero)
            {
                string message = TinyAsrNative.ReadError(error);
                throw new InvalidOperationException(
                    string.IsNullOrWhiteSpace(message)
                        ? $"TinyASR не смог создать файловую сессию для языка '{langCode}'."
                        : $"TinyASR не смог создать файловую сессию для языка '{langCode}': {message}");
            }

            float[] samples = audio.Samples.ToArray();
            var pieces = new List<string>();
            const int chunkSamples = 8_000;
            for (int offset = 0; offset < samples.Length; offset += chunkSamples)
            {
                cancellationToken.ThrowIfCancellationRequested();
                int count = Math.Min(chunkSamples, samples.Length - offset);
                float[] chunk = new float[count];
                Array.Copy(samples, offset, chunk, 0, count);
                TinyAsrNative.tinyasr_file_push(file, chunk, (nuint)count);
                DrainFile(file, pieces);
            }

            cancellationToken.ThrowIfCancellationRequested();
            TinyAsrNative.tinyasr_file_finish(file);
            DrainFile(file, pieces);
            return new Transcript(TinyAsrJson.JoinWords(pieces), language);
        }
        finally
        {
            if (file != IntPtr.Zero)
            {
                TinyAsrNative.tinyasr_file_free(file);
            }

            Marshal.FreeHGlobal(error);
        }
    }

    private static void DrainFile(IntPtr file, List<string> pieces)
    {
        while (true)
        {
            IntPtr ptr = TinyAsrNative.tinyasr_file_next(file);
            if (ptr == IntPtr.Zero)
            {
                break;
            }

            string? json = Marshal.PtrToStringUTF8(ptr);
            if (string.IsNullOrWhiteSpace(json))
            {
                continue;
            }

            try
            {
                using JsonDocument doc = JsonDocument.Parse(json);
                if (doc.RootElement.ValueKind != JsonValueKind.Array)
                {
                    continue;
                }

                foreach (JsonElement item in doc.RootElement.EnumerateArray())
                {
                    if (item.TryGetProperty("text", out JsonElement textElement))
                    {
                        string? text = textElement.GetString();
                        if (!string.IsNullOrEmpty(text))
                        {
                            pieces.Add(text);
                        }
                    }
                }
            }
            catch (JsonException)
            {
            }
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        await _lifecycleGate.WaitAsync().ConfigureAwait(false);
        try
        {
            FreeModels();
        }
        finally
        {
            _lifecycleGate.Release();
            _lifecycleGate.Dispose();
        }
    }

    private (IntPtr Models, int Threads) LoadNative(
        TinyAsrModelPaths paths,
        int requestedThreadCount,
        TinyAsrModelSet modelSet)
    {
        IntPtr error = TinyAsrNative.AllocateErrorBuffer();
        IntPtr models = IntPtr.Zero;
        try
        {
            models = TinyAsrNative.tinyasr_load_file(paths.AsrPath, paths.VadPath, error, TinyAsrNative.ErrSize);
            if (models == IntPtr.Zero)
            {
                string message = TinyAsrNative.ReadError(error);
                throw new ModelProvisioningException(
                    string.IsNullOrWhiteSpace(message)
                        ? "TinyASR не смог загрузить модель распознавания."
                        : $"TinyASR не смог загрузить модель: {message}");
            }

            Marshal.WriteByte(error, 0, 0);
            if (TinyAsrNative.tinyasr_set_para_file(models, paths.ParaPath, error, TinyAsrNative.ErrSize) != 1)
            {
                _logger.Warn(
                    "Не удалось загрузить модель абзацев TinyASR; текст будет без разбиения на абзацы. " +
                    TinyAsrNative.ReadError(error));
            }

            int threads = requestedThreadCount > 0
                ? Math.Clamp(requestedThreadCount, 1, 64)
                : Math.Clamp(Environment.ProcessorCount / 2, 2, 8);
            TinyAsrNative.tinyasr_set_threads(models, (uint)threads);
            _logger.Info($"tinyasr.dll: версия API {TinyAsrNative.tinyasr_version()}, набор '{modelSet.DisplayName}'.");
            return (models, threads);
        }
        catch
        {
            if (models != IntPtr.Zero)
            {
                TinyAsrNative.tinyasr_free(models);
            }

            throw;
        }
        finally
        {
            Marshal.FreeHGlobal(error);
        }
    }

    private void FreeModels()
    {
        IntPtr models = Interlocked.Exchange(ref _models, IntPtr.Zero);
        if (models != IntPtr.Zero)
        {
            try
            {
                TinyAsrNative.tinyasr_free(models);
            }
            catch (Exception ex)
            {
                _logger.Warn("Ошибка освобождения модели TinyASR.", ex);
            }
        }
    }

    private static string FormatLanguages(IntPtr models)
    {
        uint count = TinyAsrNative.tinyasr_lang_count(models);
        var languages = new List<string>();
        for (uint i = 0; i < count; i++)
        {
            string? lang = Marshal.PtrToStringUTF8(TinyAsrNative.tinyasr_lang(models, i));
            if (!string.IsNullOrEmpty(lang))
            {
                languages.Add(lang);
            }
        }

        return string.Join(", ", languages);
    }
}
