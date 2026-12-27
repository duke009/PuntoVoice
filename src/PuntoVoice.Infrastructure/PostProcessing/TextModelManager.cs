using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using Microsoft.Win32.SafeHandles;
using PuntoVoice.Application.Abstractions;
using PuntoVoice.Core;
using PuntoVoice.Infrastructure.Speech;
using InputLanguage = PuntoVoice.Core.InputLanguage;

namespace PuntoVoice.Infrastructure.PostProcessing;

public sealed class TextModelManager : IDisposable
{
    private const int ChunkBytes = 8 * 1024 * 1024;
    private const int MaxParallelRequests = 12;
    private const int MaxAttemptsPerChunk = 4;
    private const int CopyBufferSize = 64 * 1024;

    private readonly string _modelsDirectory;
    private readonly TextModelCatalog _catalog;
    private readonly IAppLogger _logger;
    private readonly HttpClient _httpClient;
    private readonly SemaphoreSlim _downloadGate = new(1, 1);
    private int _disposed;

    public TextModelManager(
        string modelsDirectory,
        TextModelCatalog catalog,
        IAppLogger logger,
        HttpMessageHandler? httpMessageHandler = null)
    {
        _modelsDirectory = modelsDirectory ?? throw new ArgumentNullException(nameof(modelsDirectory));
        _catalog = catalog ?? throw new ArgumentNullException(nameof(catalog));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));

        _httpClient = httpMessageHandler is null ? new HttpClient() : new HttpClient(httpMessageHandler);
        _httpClient.Timeout = TimeSpan.FromMinutes(10);
        _httpClient.DefaultRequestHeaders.UserAgent.ParseAdd("PuntoVoice/1.0");
        _httpClient.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("*/*"));
    }

    public async Task<string> EnsureModelAsync(
        InputLanguage language,
        IProgress<ModelProgress>? progress,
        CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);

        TextModelDescriptor descriptor = _catalog.Get(language);
        Directory.CreateDirectory(_modelsDirectory);
        string modelPath = Path.Combine(_modelsDirectory, descriptor.FileName);
        long minimumBytes = (long)(descriptor.SizeBytes * 0.98d);

        if (IsPlausibleModelFile(modelPath, minimumBytes))
        {
            return modelPath;
        }

        await _downloadGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (IsPlausibleModelFile(modelPath, minimumBytes))
            {
                return modelPath;
            }

            string partPath = modelPath + ".part";
            TryDelete(partPath);

            _logger.Info(
                $"Скачивание текстовой ИИ-модели '{descriptor.DisplayName}' ({descriptor.ApproximateSize}) из {descriptor.DownloadUrl}");
            progress?.Report(new ModelProgress(
                descriptor.ProgressId,
                ModelProgressStage.Downloading,
                0,
                descriptor.SizeBytes));

            try
            {
                await DownloadParallelAsync(descriptor, partPath, progress, cancellationToken).ConfigureAwait(false);

                long downloadedBytes = new FileInfo(partPath).Length;
                if (downloadedBytes < minimumBytes)
                {
                    throw new ModelProvisioningException(
                        $"Загруженный файл текстовой модели повреждён или неполон ({downloadedBytes} из {descriptor.SizeBytes} байт).");
                }

                File.Move(partPath, modelPath, overwrite: true);
                progress?.Report(new ModelProgress(
                    descriptor.ProgressId,
                    ModelProgressStage.Downloading,
                    downloadedBytes,
                    descriptor.SizeBytes));
                _logger.Info($"Текстовая ИИ-модель '{descriptor.DisplayName}' загружена: {modelPath}");
                return modelPath;
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                TryDelete(partPath);
                throw;
            }
            catch (ModelProvisioningException)
            {
                TryDelete(partPath);
                throw;
            }
            catch (Exception ex)
            {
                TryDelete(partPath);
                throw new ModelProvisioningException(
                    $"Не удалось скачать текстовую ИИ-модель '{descriptor.DisplayName}': {ex.Message}. " +
                    $"Можно положить файл {descriptor.FileName} вручную в папку {_modelsDirectory}.",
                    ex);
            }
        }
        finally
        {
            _downloadGate.Release();
        }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        _httpClient.Dispose();
        _downloadGate.Dispose();
    }

    private async Task DownloadParallelAsync(
        TextModelDescriptor descriptor,
        string partPath,
        IProgress<ModelProgress>? progress,
        CancellationToken cancellationToken)
    {
        int totalChunks = (int)((descriptor.SizeBytes + ChunkBytes - 1) / ChunkBytes);
        using SafeFileHandle handle = File.OpenHandle(
            partPath,
            FileMode.Create,
            FileAccess.Write,
            FileShare.None,
            FileOptions.Asynchronous | FileOptions.RandomAccess);
        RandomAccess.SetLength(handle, descriptor.SizeBytes);

        long downloadedBytes = 0;
        long lastReportedAt = Stopwatch.GetTimestamp();
        object progressLock = new();

        void ReportProgress(bool force)
        {
            if (progress is null)
            {
                return;
            }

            lock (progressLock)
            {
                long now = Stopwatch.GetTimestamp();
                if (!force && Stopwatch.GetElapsedTime(lastReportedAt, now).TotalMilliseconds < 200)
                {
                    return;
                }

                lastReportedAt = now;
                progress.Report(new ModelProgress(
                    descriptor.ProgressId,
                    ModelProgressStage.Downloading,
                    Interlocked.Read(ref downloadedBytes),
                    descriptor.SizeBytes));
            }
        }

        int nextChunkIndex = -1;

        async Task WorkerAsync()
        {
            while (true)
            {
                cancellationToken.ThrowIfCancellationRequested();
                int chunkIndex = Interlocked.Increment(ref nextChunkIndex);
                if (chunkIndex >= totalChunks)
                {
                    break;
                }

                long start = (long)chunkIndex * ChunkBytes;
                long endExclusive = Math.Min(descriptor.SizeBytes, start + ChunkBytes);
                Exception? lastError = null;

                for (int attempt = 1; attempt <= MaxAttemptsPerChunk; attempt++)
                {
                    try
                    {
                        await DownloadChunkAsync(
                                descriptor.DownloadUrl,
                                handle,
                                start,
                                endExclusive - 1,
                                onBytes: bytes =>
                                {
                                    Interlocked.Add(ref downloadedBytes, bytes);
                                    ReportProgress(force: false);
                                },
                                cancellationToken)
                            .ConfigureAwait(false);

                        lastError = null;
                        break;
                    }
                    catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                    {
                        throw;
                    }
                    catch (Exception ex)
                    {
                        lastError = ex;
                        _logger.Warn(
                            $"Чанк {chunkIndex + 1}/{totalChunks} текстовой модели не скачался " +
                            $"(попытка {attempt}/{MaxAttemptsPerChunk}): {ex.Message}");
                        await Task.Delay(TimeSpan.FromSeconds(Math.Min(5, attempt)), cancellationToken).ConfigureAwait(false);
                    }
                }

                if (lastError is not null)
                {
                    throw new ModelProvisioningException(
                        $"Не удалось скачать часть {chunkIndex + 1}/{totalChunks} текстовой модели '{descriptor.DisplayName}': {lastError.Message}",
                        lastError);
                }
            }
        }

        int workerCount = Math.Min(MaxParallelRequests, Math.Max(1, totalChunks));
        Task[] workers = Enumerable.Range(0, workerCount).Select(_ => WorkerAsync()).ToArray();
        await Task.WhenAll(workers).ConfigureAwait(false);
        ReportProgress(force: true);

        long totalDownloaded = Interlocked.Read(ref downloadedBytes);
        if (totalDownloaded != descriptor.SizeBytes)
        {
            throw new ModelProvisioningException(
                $"Размер загруженной текстовой модели не совпал: получено {totalDownloaded} из {descriptor.SizeBytes} байт.");
        }
    }

    private async Task DownloadChunkAsync(
        string url,
        SafeFileHandle handle,
        long startInclusive,
        long endInclusive,
        Action<long> onBytes,
        CancellationToken cancellationToken)
    {
        long expectedBytes = endInclusive - startInclusive + 1;
        byte[] chunkBuffer = new byte[expectedBytes];

        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.Range = new RangeHeaderValue(startInclusive, endInclusive);

        using HttpResponseMessage response = await _httpClient
            .SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken)
            .ConfigureAwait(false);

        if (response.StatusCode != HttpStatusCode.PartialContent)
        {
            throw new ModelProvisioningException(
                $"Сервер не поддерживает загрузку по частям (HTTP {(int)response.StatusCode}).");
        }

        await using Stream stream = await response.Content
            .ReadAsStreamAsync(cancellationToken)
            .ConfigureAwait(false);

        long written = 0;
        while (written < expectedBytes)
        {
            int read = await stream
                .ReadAsync(chunkBuffer.AsMemory((int)written, (int)(expectedBytes - written)), cancellationToken)
                .ConfigureAwait(false);
            if (read == 0)
            {
                break;
            }

            written += read;
        }

        if (written != expectedBytes)
        {
            throw new ModelProvisioningException(
                $"Чанк {startInclusive}-{endInclusive} получен неполностью: {written} из {expectedBytes} байт.");
        }

        await RandomAccess.WriteAsync(handle, chunkBuffer, startInclusive, cancellationToken).ConfigureAwait(false);
        onBytes(expectedBytes);
    }

    private static bool IsPlausibleModelFile(string path, long minimumBytes)
    {
        try
        {
            var info = new FileInfo(path);
            return info.Exists && info.Length >= minimumBytes;
        }
        catch
        {
            return false;
        }
    }

    private static void TryDelete(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch
        {
        }
    }
}
