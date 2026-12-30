using System.Diagnostics;
using System.IO.Compression;
using System.Net;
using System.Net.Http.Headers;
using Microsoft.Win32.SafeHandles;
using PuntoVoice.Application.Abstractions;
using PuntoVoice.Core;

namespace PuntoVoice.Infrastructure.Speech;

public sealed class TinyAsrModelManager : IDisposable
{
    private const int CopyBufferSize = 81_920;

    private readonly string _modelsDirectory;
    private readonly TinyAsrModelCatalog _catalog;
    private readonly IAppLogger _logger;
    private readonly HttpClient _httpClient;
    private readonly SemaphoreSlim _downloadGate = new(1, 1);
    private int _disposed;

    public TinyAsrModelManager(
        string modelsDirectory,
        TinyAsrModelCatalog catalog,
        IAppLogger logger,
        HttpMessageHandler? httpMessageHandler = null)
    {
        _modelsDirectory = modelsDirectory ?? throw new ArgumentNullException(nameof(modelsDirectory));
        _catalog = catalog ?? throw new ArgumentNullException(nameof(catalog));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));

        _httpClient = httpMessageHandler is null ? new HttpClient() : new HttpClient(httpMessageHandler);
        _httpClient.Timeout = TimeSpan.FromMinutes(10);
        _httpClient.DefaultRequestHeaders.UserAgent.ParseAdd("PuntoVoice/1.1");
        _httpClient.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("*/*"));
    }

    public async Task<TinyAsrModelPaths> EnsureModelAsync(
        string? modelId,
        IProgress<ModelProgress>? progress,
        CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);

        TinyAsrModelSet modelSet = _catalog.Get(modelId);
        string directory = Path.Combine(_modelsDirectory, modelSet.Id);
        Directory.CreateDirectory(directory);
        long totalCompressedBytes = modelSet.Files.Sum(file => file.CompressedSizeBytes);
        long completedBytes = 0;

        await _downloadGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            foreach (TinyAsrModelFile file in modelSet.Files)
            {
                cancellationToken.ThrowIfCancellationRequested();

                string rawPath = Path.Combine(directory, file.FileName);
                long minimumRawBytes = GetMinimumBytes(file.RawSizeBytes);

                if (IsPlausibleFile(rawPath, minimumRawBytes))
                {
                    completedBytes += file.CompressedSizeBytes;
                    continue;
                }

                TryDelete(rawPath);
                string gzPath = rawPath + ".gz";
                string gzPartPath = gzPath + ".part";
                string rawPartPath = rawPath + ".part";
                TryDelete(gzPartPath);
                TryDelete(rawPartPath);

                _logger.Info($"Скачивание файла TinyASR '{file.FileName}' ({FormatMegabytes(file.CompressedSizeBytes)}).");
                try
                {
                    await DownloadCompressedFileAsync(
                            file,
                            gzPartPath,
                            completedBytes,
                            totalCompressedBytes,
                            modelSet.Id,
                            progress,
                            cancellationToken)
                        .ConfigureAwait(false);

                    Decompress(gzPartPath, rawPath, rawPartPath, minimumRawBytes, file, cancellationToken);
                    TryDelete(gzPartPath);
                    completedBytes += file.CompressedSizeBytes;
                    progress?.Report(new ModelProgress(
                        modelSet.Id,
                        ModelProgressStage.Downloading,
                        Math.Min(completedBytes, totalCompressedBytes),
                        totalCompressedBytes));
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    TryDelete(gzPartPath);
                    TryDelete(rawPartPath);
                    throw;
                }
                catch (ModelProvisioningException)
                {
                    TryDelete(gzPartPath);
                    TryDelete(rawPartPath);
                    throw;
                }
                catch (Exception ex)
                {
                    TryDelete(gzPartPath);
                    TryDelete(rawPartPath);
                    throw new ModelProvisioningException(
                        $"Не удалось подготовить файл модели TinyASR '{file.FileName}': {ex.Message}",
                        ex);
                }
            }
        }
        finally
        {
            _downloadGate.Release();
        }

        _logger.Info($"Модель распознавания TinyASR готова: {directory}");
        return new TinyAsrModelPaths(
            Path.Combine(directory, TinyAsrModelCatalog.AsrFileName),
            Path.Combine(directory, TinyAsrModelCatalog.VadFileName),
            Path.Combine(directory, TinyAsrModelCatalog.ParaFileName));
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

    private async Task DownloadCompressedFileAsync(
        TinyAsrModelFile file,
        string destinationPath,
        long completedBefore,
        long totalCompressedBytes,
        string modelId,
        IProgress<ModelProgress>? progress,
        CancellationToken cancellationToken)
    {
        const long parallelThresholdBytes = 4L * 1024 * 1024;
        if (file.CompressedSizeBytes >= parallelThresholdBytes)
        {
            try
            {
                await DownloadParallelAsync(
                        file,
                        destinationPath,
                        completedBefore,
                        totalCompressedBytes,
                        modelId,
                        progress,
                        cancellationToken)
                    .ConfigureAwait(false);
                return;
            }
            catch (RangeNotSupportedException)
            {
                TryDelete(destinationPath);
            }
        }

        await DownloadSingleStreamAsync(
                file,
                destinationPath,
                completedBefore,
                totalCompressedBytes,
                modelId,
                progress,
                cancellationToken)
            .ConfigureAwait(false);
    }

    private async Task DownloadParallelAsync(
        TinyAsrModelFile file,
        string destinationPath,
        long completedBefore,
        long totalCompressedBytes,
        string modelId,
        IProgress<ModelProgress>? progress,
        CancellationToken cancellationToken)
    {
        const int chunkBytes = 2 * 1024 * 1024;
        const int maxParallelRequests = 8;
        const int maxAttempts = 4;

        long totalBytes = file.CompressedSizeBytes;
        int totalChunks = (int)((totalBytes + chunkBytes - 1) / chunkBytes);
        using SafeFileHandle handle = File.OpenHandle(
            destinationPath,
            FileMode.Create,
            FileAccess.Write,
            FileShare.None,
            FileOptions.Asynchronous | FileOptions.RandomAccess);
        RandomAccess.SetLength(handle, totalBytes);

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
                long done = Interlocked.Read(ref downloadedBytes);
                progress.Report(new ModelProgress(
                    modelId,
                    ModelProgressStage.Downloading,
                    Math.Min(completedBefore + done, totalCompressedBytes),
                    totalCompressedBytes));
            }
        }

        ReportProgress(force: true);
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

                long start = (long)chunkIndex * chunkBytes;
                long endExclusive = Math.Min(totalBytes, start + chunkBytes);
                long expectedBytes = endExclusive - start;
                Exception? lastError = null;

                for (int attempt = 1; attempt <= maxAttempts; attempt++)
                {
                    try
                    {
                        byte[] buffer = new byte[expectedBytes];
                        using var request = new HttpRequestMessage(HttpMethod.Get, file.DownloadUrl);
                        request.Headers.Range = new RangeHeaderValue(start, endExclusive - 1);
                        using HttpResponseMessage response = await _httpClient
                            .SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken)
                            .ConfigureAwait(false);

                        if (response.StatusCode == HttpStatusCode.OK)
                        {
                            throw new RangeNotSupportedException();
                        }

                        if (response.StatusCode != HttpStatusCode.PartialContent)
                        {
                            throw new ModelProvisioningException(
                                $"Сервер загрузки вернул HTTP {(int)response.StatusCode} для части {chunkIndex + 1}/{totalChunks}.");
                        }

                        await using (Stream stream = await response.Content
                                         .ReadAsStreamAsync(cancellationToken)
                                         .ConfigureAwait(false))
                        {
                            long written = 0;
                            while (written < expectedBytes)
                            {
                                int read = await stream
                                    .ReadAsync(
                                        buffer.AsMemory((int)written, (int)(expectedBytes - written)),
                                        cancellationToken)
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
                                    $"Часть {chunkIndex + 1}/{totalChunks} получена неполностью: {written} из {expectedBytes} байт.");
                            }
                        }

                        await RandomAccess.WriteAsync(handle, buffer, start, cancellationToken).ConfigureAwait(false);
                        Interlocked.Add(ref downloadedBytes, expectedBytes);
                        ReportProgress(force: false);
                        lastError = null;
                        break;
                    }
                    catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                    {
                        throw;
                    }
                    catch (RangeNotSupportedException)
                    {
                        throw;
                    }
                    catch (Exception ex)
                    {
                        lastError = ex;
                        _logger.Warn(
                            $"Часть {chunkIndex + 1}/{totalChunks} модели TinyASR не скачалась " +
                            $"(попытка {attempt}/{maxAttempts}): {ex.Message}");
                        await Task.Delay(TimeSpan.FromSeconds(Math.Min(4, attempt)), cancellationToken)
                            .ConfigureAwait(false);
                    }
                }

                if (lastError is not null)
                {
                    throw new ModelProvisioningException(
                        $"Не удалось скачать часть {chunkIndex + 1}/{totalChunks} модели '{file.FileName}': {lastError.Message}",
                        lastError);
                }
            }
        }

        int workerCount = Math.Min(maxParallelRequests, Math.Max(1, totalChunks));
        Task[] workers = Enumerable.Range(0, workerCount).Select(_ => WorkerAsync()).ToArray();
        await Task.WhenAll(workers).ConfigureAwait(false);
        ReportProgress(force: true);

        if (Interlocked.Read(ref downloadedBytes) != totalBytes)
        {
            throw new ModelProvisioningException(
                $"Размер загруженного файла '{file.FileName}' не совпал: получено {Interlocked.Read(ref downloadedBytes)} из {totalBytes} байт.");
        }
    }

    private async Task DownloadSingleStreamAsync(
        TinyAsrModelFile file,
        string destinationPath,
        long completedBefore,
        long totalCompressedBytes,
        string modelId,
        IProgress<ModelProgress>? progress,
        CancellationToken cancellationToken)
    {
        using HttpResponseMessage response = await _httpClient
            .GetAsync(file.DownloadUrl, HttpCompletionOption.ResponseHeadersRead, cancellationToken)
            .ConfigureAwait(false);

        if (!response.IsSuccessStatusCode)
        {
            throw new ModelProvisioningException(
                $"Сервер загрузки модели вернул ошибку {(int)response.StatusCode} ({response.ReasonPhrase}).");
        }

        long expectedBytes = response.Content.Headers.ContentLength ?? file.CompressedSizeBytes;
        long minimumCompressedBytes = Math.Min(expectedBytes, GetMinimumBytes(file.CompressedSizeBytes));

        progress?.Report(new ModelProgress(
            modelId,
            ModelProgressStage.Downloading,
            completedBefore,
            totalCompressedBytes));

        await using (Stream source = await response.Content
                         .ReadAsStreamAsync(cancellationToken)
                         .ConfigureAwait(false))
        await using (var destination = new FileStream(
                         destinationPath,
                         FileMode.Create,
                         FileAccess.Write,
                         FileShare.None,
                         CopyBufferSize,
                         FileOptions.Asynchronous | FileOptions.SequentialScan))
        {
            byte[] buffer = new byte[CopyBufferSize];
            long totalRead = 0;
            long lastReported = -1;
            var reportTimer = Stopwatch.StartNew();

            int read;
            while ((read = await source
                       .ReadAsync(buffer.AsMemory(0, buffer.Length), cancellationToken)
                       .ConfigureAwait(false)) > 0)
            {
                await destination
                    .WriteAsync(buffer.AsMemory(0, read), cancellationToken)
                    .ConfigureAwait(false);
                totalRead += read;

                if (reportTimer.ElapsedMilliseconds >= 150 || lastReported < 0)
                {
                    progress?.Report(new ModelProgress(
                        modelId,
                        ModelProgressStage.Downloading,
                        Math.Min(completedBefore + totalRead, totalCompressedBytes),
                        totalCompressedBytes));
                    lastReported = totalRead;
                    reportTimer.Restart();
                }
            }

            await destination.FlushAsync(cancellationToken).ConfigureAwait(false);

            if (totalRead < minimumCompressedBytes)
            {
                throw new ModelProvisioningException(
                    $"Файл '{file.FileName}' загружен не полностью ({totalRead} байт, ожидалось не менее {minimumCompressedBytes}).");
            }

            progress?.Report(new ModelProgress(
                modelId,
                ModelProgressStage.Downloading,
                Math.Min(completedBefore + totalRead, totalCompressedBytes),
                totalCompressedBytes));
        }
    }

    private void Decompress(
        string gzPath,
        string rawPath,
        string rawPartPath,
        long minimumRawBytes,
        TinyAsrModelFile file,
        CancellationToken cancellationToken)
    {
        try
        {
            using FileStream input = File.OpenRead(gzPath);
            using var gzip = new GZipStream(input, CompressionMode.Decompress);
            using FileStream output = File.Open(rawPartPath, FileMode.Create, FileAccess.Write, FileShare.None);
            byte[] buffer = new byte[CopyBufferSize];
            long totalWritten = 0;
            int read;
            while ((read = gzip.Read(buffer, 0, buffer.Length)) > 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
                output.Write(buffer, 0, read);
                totalWritten += read;
            }

            output.Flush(flushToDisk: true);
            if (totalWritten < minimumRawBytes)
            {
                throw new ModelProvisioningException(
                    $"Распакованный файл '{file.FileName}' меньше ожидаемого ({totalWritten} байт, ожидалось не менее {minimumRawBytes}).");
            }
        }
        catch (InvalidDataException ex)
        {
            throw new ModelProvisioningException(
                $"Скачанный файл '{file.FileName}' повреждён (ошибка gzip): {ex.Message}",
                ex);
        }

        File.Move(rawPartPath, rawPath, overwrite: true);
    }

    private static long GetMinimumBytes(long sizeBytes) =>
        Math.Max(1L, (long)(sizeBytes * 0.98d));

    private static bool IsPlausibleFile(string path, long minimumBytes)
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

    private static string FormatMegabytes(long bytes) =>
        bytes >= 1024 * 1024
            ? $"{bytes / (1024d * 1024d):F1} МБ"
            : $"{Math.Max(1, bytes / 1024)} КБ";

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

    private sealed class RangeNotSupportedException : Exception
    {
    }
}
