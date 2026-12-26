using System.Diagnostics;
using System.Net.Http.Headers;
using PuntoVoice.Application.Abstractions;
using PuntoVoice.Core;

namespace PuntoVoice.Infrastructure.Speech;

public sealed class WhisperModelManager : IDisposable
{
    private const int MinPlausibleModelBytes = 10_000_000;
    private const int CopyBufferSize = 81_920;

    private readonly string _modelsDirectory;
    private readonly WhisperModelCatalog _catalog;
    private readonly IAppLogger _logger;
    private readonly HttpClient _httpClient;
    private readonly SemaphoreSlim _downloadGate = new(1, 1);
    private int _disposed;

    public WhisperModelManager(
        string modelsDirectory,
        WhisperModelCatalog catalog,
        IAppLogger logger,
        HttpMessageHandler? httpMessageHandler = null)
    {
        _modelsDirectory = modelsDirectory ?? throw new ArgumentNullException(nameof(modelsDirectory));
        _catalog = catalog ?? throw new ArgumentNullException(nameof(catalog));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));

        _httpClient = httpMessageHandler is null ? new HttpClient() : new HttpClient(httpMessageHandler);
        _httpClient.Timeout = TimeSpan.FromMinutes(30);
        _httpClient.DefaultRequestHeaders.UserAgent.ParseAdd("PuntoVoice/1.0");
        _httpClient.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("*/*"));
    }

    public async Task<string> EnsureModelAsync(
        string modelId,
        IProgress<ModelProgress>? progress,
        CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);

        WhisperModelDescriptor descriptor = _catalog.Get(modelId);
        Directory.CreateDirectory(_modelsDirectory);
        string modelPath = Path.Combine(_modelsDirectory, descriptor.FileName);
        long minimumExpectedBytes = GetMinimumExpectedBytes(descriptor);

        if (IsPlausibleModelFile(modelPath, minimumExpectedBytes))
        {
            return modelPath;
        }

        await _downloadGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (IsPlausibleModelFile(modelPath, minimumExpectedBytes))
            {
                return modelPath;
            }

            string partPath = modelPath + ".part";
            _logger.Info($"Скачивание модели '{descriptor.Id}' ({descriptor.ApproximateSize}) из {descriptor.DownloadUrl}");
            progress?.Report(new ModelProgress(descriptor.Id, ModelProgressStage.Downloading, 0, descriptor.SizeBytes));

            try
            {
                using HttpResponseMessage response = await _httpClient
                    .GetAsync(descriptor.DownloadUrl, HttpCompletionOption.ResponseHeadersRead, cancellationToken)
                    .ConfigureAwait(false);

                if (!response.IsSuccessStatusCode)
                {
                    throw new ModelProvisioningException(
                        $"Сервер загрузки модели вернул ошибку {(int)response.StatusCode} ({response.ReasonPhrase}).");
                }

                long? totalBytes = response.Content.Headers.ContentLength ?? descriptor.SizeBytes;

                await using (Stream source = await response.Content
                                 .ReadAsStreamAsync(cancellationToken)
                                 .ConfigureAwait(false))
                await using (var destination = new FileStream(
                                 partPath,
                                 FileMode.Create,
                                 FileAccess.Write,
                                 FileShare.None,
                                 CopyBufferSize,
                                 FileOptions.Asynchronous | FileOptions.SequentialScan))
                {
                    byte[] buffer = new byte[CopyBufferSize];
                    long totalRead = 0;
                    long lastReported = 0;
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

                        if (reportTimer.ElapsedMilliseconds >= 150 || lastReported == 0)
                        {
                            progress?.Report(new ModelProgress(
                                descriptor.Id,
                                ModelProgressStage.Downloading,
                                totalRead,
                                totalBytes));
                            lastReported = totalRead;
                            reportTimer.Restart();
                        }
                    }

                    await destination.FlushAsync(cancellationToken).ConfigureAwait(false);

                    if (totalRead < minimumExpectedBytes)
                    {
                        throw new ModelProvisioningException(
                            $"Загруженный файл модели повреждён или неполон (получено {totalRead} байт, ожидалось не менее {minimumExpectedBytes}).");
                    }

                    progress?.Report(new ModelProgress(
                        descriptor.Id,
                        ModelProgressStage.Downloading,
                        totalRead,
                        totalBytes));
                }

                File.Move(partPath, modelPath, overwrite: true);
                _logger.Info($"Модель '{descriptor.Id}' загружена: {modelPath}");
                return modelPath;
            }
            catch (ModelProvisioningException)
            {
                TryDelete(partPath);
                throw;
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                TryDelete(partPath);
                throw;
            }
            catch (HttpRequestException ex)
            {
                TryDelete(partPath);
                throw new ModelProvisioningException(
                    $"Не удалось скачать модель '{descriptor.Id}'. Проверьте подключение к интернету или положите файл {descriptor.FileName} вручную в папку {_modelsDirectory}.",
                    ex);
            }
            catch (OperationCanceledException ex)
            {
                TryDelete(partPath);
                throw new ModelProvisioningException(
                    $"Истекло время ожидания загрузки модели '{descriptor.Id}'. Попробуйте ещё раз.",
                    ex);
            }
            catch (IOException ex)
            {
                TryDelete(partPath);
                throw new ModelProvisioningException(
                    $"Не удалось сохранить модель '{descriptor.Id}' в {_modelsDirectory}: {ex.Message}",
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

    private static long GetMinimumExpectedBytes(WhisperModelDescriptor descriptor) =>
        Math.Max(MinPlausibleModelBytes, (long)(descriptor.SizeBytes * 0.95d));

    private static bool IsPlausibleModelFile(string path, long minimumExpectedBytes)
    {
        try
        {
            var info = new FileInfo(path);
            return info.Exists && info.Length >= minimumExpectedBytes;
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
