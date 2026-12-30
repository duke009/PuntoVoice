using System.Runtime.InteropServices;
using NAudio.Wave;
using PuntoVoice.Application.Abstractions;
using PuntoVoice.Core;

namespace PuntoVoice.Infrastructure.Audio;

public sealed class WaveInAudioRecorder : IAudioRecorder
{
    private const int SampleRate = AudioClip.DefaultSampleRate;
    private const int BitsPerSample = 16;
    private const int Channels = 1;
    private const int BufferMilliseconds = 50;
    private const int BufferCount = 4;

    private readonly IAppLogger _logger;
    private readonly object _sync = new();

    private WaveInEvent? _waveIn;
    private MemoryStream? _buffer;
    private TaskCompletionSource? _stoppedTcs;
    private volatile bool _recording;
    private int _disposed;

    public WaveInAudioRecorder(IAppLogger logger)
    {
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    public bool IsRecording => _recording;

    public event EventHandler<float>? LevelChanged;

    public event EventHandler<AudioDataEventArgs>? AudioDataAvailable;

    public Task StartAsync(int deviceNumber, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);

        lock (_sync)
        {
            if (_recording)
            {
                throw new InvalidOperationException("Запись уже идёт.");
            }

            int deviceCount = WaveIn.DeviceCount;
            if (deviceCount <= 0)
            {
                throw new AudioCaptureException("В системе не найден ни один микрофон.");
            }

            int resolvedDevice = deviceNumber >= 0 && deviceNumber < deviceCount ? deviceNumber : 0;

            var waveIn = new WaveInEvent
            {
                DeviceNumber = resolvedDevice,
                WaveFormat = new WaveFormat(SampleRate, BitsPerSample, Channels),
                BufferMilliseconds = BufferMilliseconds,
                NumberOfBuffers = BufferCount
            };

            var buffer = new MemoryStream(capacity: SampleRate * sizeof(short) * 8);
            waveIn.DataAvailable += OnDataAvailable;
            waveIn.RecordingStopped += OnRecordingStopped;

            _waveIn = waveIn;
            _buffer = buffer;
            _stoppedTcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            _recording = true;

            try
            {
                waveIn.StartRecording();
            }
            catch (Exception ex)
            {
                _recording = false;
                waveIn.DataAvailable -= OnDataAvailable;
                waveIn.RecordingStopped -= OnRecordingStopped;
                waveIn.Dispose();
                _waveIn = null;
                _buffer = null;
                _stoppedTcs = null;
                throw new AudioCaptureException("Не удалось начать запись с микрофона: " + ex.Message, ex);
            }
        }

        return Task.CompletedTask;
    }

    public async Task<AudioClip> StopAsync(CancellationToken cancellationToken = default)
    {
        WaveInEvent? waveIn;
        MemoryStream? buffer;
        TaskCompletionSource? stopped;

        lock (_sync)
        {
            if (!_recording || _waveIn is null)
            {
                return AudioClip.Empty;
            }

            _recording = false;
            waveIn = _waveIn;
            buffer = _buffer;
            stopped = _stoppedTcs;
        }

        waveIn.DataAvailable -= OnDataAvailable;

        try
        {
            waveIn.StopRecording();

            if (stopped is not null)
            {
                Task finished = await Task.WhenAny(
                        stopped.Task,
                        Task.Delay(TimeSpan.FromSeconds(2), cancellationToken))
                    .ConfigureAwait(false);

                if (finished != stopped.Task)
                {
                    _logger.Warn("Остановка WaveIn заняла слишком много времени.");
                }
            }
        }
        catch (Exception ex)
        {
            _logger.Warn("Ошибка при остановке WaveIn.", ex);
        }
        finally
        {
            waveIn.RecordingStopped -= OnRecordingStopped;
            waveIn.Dispose();

            lock (_sync)
            {
                _waveIn = null;
                _buffer = null;
                _stoppedTcs = null;
            }
        }

        byte[] bytes = buffer is null ? Array.Empty<byte>() : buffer.ToArray();
        return CreateClip(bytes);
    }

    private static AudioClip CreateClip(byte[] bytes)
    {
        int sampleCount = bytes.Length / sizeof(short);
        if (sampleCount == 0)
        {
            return AudioClip.Empty;
        }

        ReadOnlySpan<short> pcm = MemoryMarshal.Cast<byte, short>(bytes.AsSpan(0, sampleCount * sizeof(short)));
        var samples = new float[sampleCount];
        for (int index = 0; index < sampleCount; index++)
        {
            samples[index] = pcm[index] / 32768f;
        }

        return new AudioClip(samples, SampleRate);
    }

    public ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return ValueTask.CompletedTask;
        }

        WaveInEvent? waveIn;
        lock (_sync)
        {
            _recording = false;
            waveIn = _waveIn;
            _waveIn = null;
            _buffer = null;
            _stoppedTcs = null;
        }

        if (waveIn is not null)
        {
            waveIn.DataAvailable -= OnDataAvailable;
            waveIn.RecordingStopped -= OnRecordingStopped;
            try
            {
                waveIn.StopRecording();
            }
            catch
            {
            }

            waveIn.Dispose();
        }

        return ValueTask.CompletedTask;
    }

    private void OnDataAvailable(object? sender, WaveInEventArgs e)
    {
        int usableBytes = e.BytesRecorded & ~1;
        if (usableBytes <= 0)
        {
            return;
        }

        lock (_sync)
        {
            if (!_recording || _buffer is null)
            {
                return;
            }

            _buffer.Write(e.Buffer, 0, usableBytes);
        }

        ReadOnlySpan<short> pcm = MemoryMarshal.Cast<byte, short>(e.Buffer.AsSpan(0, usableBytes));
        int peak = 0;
        float[]? streamedSamples = null;
        EventHandler<AudioDataEventArgs>? streamHandler = AudioDataAvailable;
        if (streamHandler is not null)
        {
            streamedSamples = new float[pcm.Length];
        }

        for (int index = 0; index < pcm.Length; index++)
        {
            short sample = pcm[index];
            int absolute = Math.Abs((int)sample);
            if (absolute > peak)
            {
                peak = absolute;
            }

            if (streamedSamples is not null)
            {
                streamedSamples[index] = sample / 32768f;
            }
        }

        if (streamHandler is not null && streamedSamples is not null)
        {
            try
            {
                streamHandler(this, new AudioDataEventArgs(streamedSamples));
            }
            catch
            {
            }
        }

        EventHandler<float>? handler = LevelChanged;
        if (handler is not null && peak > 0)
        {
            float level = Math.Clamp(peak / 32768f, 0f, 1f);
            try
            {
                handler(this, level);
            }
            catch
            {
            }
        }
    }

    private void OnRecordingStopped(object? sender, StoppedEventArgs e)
    {
        if (e.Exception is not null)
        {
            _logger.Warn("WaveIn сообщил об ошибке записи.", e.Exception);
        }

        TaskCompletionSource? stopped;
        lock (_sync)
        {
            stopped = _stoppedTcs;
        }

        stopped?.TrySetResult();
    }
}
