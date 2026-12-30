using System.Runtime.InteropServices;
using System.Threading.Channels;
using PuntoVoice.Application.Abstractions;
using PuntoVoice.Core;
using InputLanguage = PuntoVoice.Core.InputLanguage;

namespace PuntoVoice.Infrastructure.Speech;

public sealed class TinyAsrStreamingSession : IStreamingSpeechSession
{
    private const int SampleRate = 16_000;

    private readonly IntPtr _session;
    private readonly InputLanguage _language;
    private readonly IAppLogger _logger;
    private readonly Channel<float[]> _audio;
    private readonly CancellationTokenSource _cts = new();
    private readonly TaskCompletionSource<Transcript> _result =
        new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly Task _worker;
    private readonly int _chunkSamples;
    private readonly List<string> _committed = new();
    private readonly List<string> _partial = new();
    private string _lastPreview = string.Empty;
    private int _disposed;
    private volatile bool _finishRequested;

    public TinyAsrStreamingSession(IntPtr models, InputLanguage language, IAppLogger logger)
    {
        _language = language;
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _audio = Channel.CreateUnbounded<float[]>(new UnboundedChannelOptions
        {
            SingleReader = true,
            SingleWriter = false,
            AllowSynchronousContinuations = false
        });

        int chunkMs = (int)TinyAsrNative.tinyasr_chunk_ms(models);
        if (chunkMs <= 0)
        {
            chunkMs = 320;
        }

        _chunkSamples = Math.Max(1, SampleRate * chunkMs / 1000);
        string langCode = language == InputLanguage.Russian ? "ru" : "en";

        IntPtr error = TinyAsrNative.AllocateErrorBuffer();
        try
        {
            _session = TinyAsrNative.tinyasr_session_new(models, langCode, IntPtr.Zero, 4, 0, error, TinyAsrNative.ErrSize);
            if (_session == IntPtr.Zero)
            {
                string message = TinyAsrNative.ReadError(error);
                throw new ModelProvisioningException(
                    string.IsNullOrWhiteSpace(message)
                        ? $"TinyASR не смог создать сессию для языка '{langCode}'."
                        : $"TinyASR не смог создать сессию для языка '{langCode}': {message}");
            }
        }
        finally
        {
            Marshal.FreeHGlobal(error);
        }

        _worker = Task.Run(WorkerAsync);
    }

    public event EventHandler<SpeechPreviewEventArgs>? PreviewChanged;

    public void Push(float[] samples)
    {
        if (samples is null || samples.Length == 0 || Volatile.Read(ref _disposed) != 0 || _finishRequested)
        {
            return;
        }

        try
        {
            _audio.Writer.TryWrite(samples);
        }
        catch (Exception ex)
        {
            _logger.Warn("Не удалось поставить аудиочанк в очередь TinyASR.", ex);
        }
    }

    public async Task<Transcript> FinishAsync(CancellationToken cancellationToken = default)
    {
        if (!_finishRequested)
        {
            _finishRequested = true;
            _audio.Writer.TryComplete();
        }

        return await _result.Task.WaitAsync(cancellationToken).ConfigureAwait(false);
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        _finishRequested = true;
        _audio.Writer.TryComplete();
        try
        {
            _cts.Cancel();
        }
        catch (ObjectDisposedException)
        {
        }

        try
        {
            await _worker.WaitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is TimeoutException or OperationCanceledException)
        {
            _logger.Warn("Поток TinyASR не завершился вовремя при освобождении сессии.");
        }
        catch (Exception ex)
        {
            _logger.Warn("Ошибка освобождения потоковой сессии TinyASR.", ex);
        }

        _cts.Dispose();
    }

    private async Task WorkerAsync()
    {
        try
        {
            var pending = new List<float>(_chunkSamples * 2);
            CancellationToken token = _cts.Token;

            await foreach (float[] samples in _audio.Reader.ReadAllAsync(token).ConfigureAwait(false))
            {
                pending.AddRange(samples);
                while (pending.Count >= _chunkSamples)
                {
                    float[] chunk = new float[_chunkSamples];
                    pending.CopyTo(0, chunk, 0, _chunkSamples);
                    pending.RemoveRange(0, _chunkSamples);
                    PushChunk(chunk);
                }
            }

            if (pending.Count > 0)
            {
                PushChunk(pending.ToArray());
                pending.Clear();
            }

            token.ThrowIfCancellationRequested();
            IntPtr finishJson = TinyAsrNative.tinyasr_session_finish(_session);
            ProcessEvents(finishJson, isFinal: true);

            string finalText = BuildFinalText();
            _result.TrySetResult(new Transcript(finalText, _language));
        }
        catch (OperationCanceledException)
        {
            _result.TrySetCanceled();
        }
        catch (Exception ex)
        {
            _logger.Error("Ошибка потокового распознавания TinyASR.", ex);
            _result.TrySetException(ex);
        }
        finally
        {
            TinyAsrNative.tinyasr_session_free(_session);
        }
    }

    private void PushChunk(float[] chunk)
    {
        IntPtr json = TinyAsrNative.tinyasr_session_push(_session, chunk, (nuint)chunk.Length);
        ProcessEvents(json, isFinal: false);
    }

    private void ProcessEvents(IntPtr jsonPtr, bool isFinal)
    {
        if (jsonPtr == IntPtr.Zero)
        {
            return;
        }

        string? json = Marshal.PtrToStringUTF8(jsonPtr);
        if (string.IsNullOrWhiteSpace(json))
        {
            return;
        }

        if (!TinyAsrJson.ApplySessionEvents(json, _committed, _partial, out bool changed) || !changed)
        {
            return;
        }

        if (isFinal)
        {
            return;
        }

        string preview = BuildPreviewText();
        if (preview.Length == 0 || string.Equals(preview, _lastPreview, StringComparison.Ordinal))
        {
            return;
        }

        _lastPreview = preview;
        EventHandler<SpeechPreviewEventArgs>? handler = PreviewChanged;
        if (handler is null)
        {
            return;
        }

        var args = new SpeechPreviewEventArgs(preview);
        foreach (Delegate subscriber in handler.GetInvocationList())
        {
            try
            {
                ((EventHandler<SpeechPreviewEventArgs>)subscriber)(this, args);
            }
            catch (Exception ex)
            {
                _logger.Warn("Обработчик предпросмотра текста завершился с ошибкой.", ex);
            }
        }
    }

    private string BuildPreviewText()
    {
        var words = new List<string>(_committed.Count + _partial.Count);
        words.AddRange(_committed);
        words.AddRange(_partial);
        return TinyAsrJson.JoinWords(words);
    }

    private string BuildFinalText()
    {
        string text = TinyAsrJson.JoinWords(_committed);
        if (text.Length == 0 && _partial.Count > 0)
        {
            text = TinyAsrJson.JoinWords(_partial);
        }

        return text;
    }
}
