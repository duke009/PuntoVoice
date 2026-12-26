using System.Net;
using PuntoVoice.Core;
using PuntoVoice.Infrastructure.Speech;
using PuntoVoice.Tests.Fakes;

namespace PuntoVoice.Tests;

public sealed class WhisperModelManagerTests : IDisposable
{
    private readonly string _directory = Path.Combine(
        Path.GetTempPath(),
        "PuntoVoiceTests",
        Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_directory))
            {
                Directory.Delete(_directory, recursive: true);
            }
        }
        catch
        {
        }
    }

    [Fact]
    public async Task EnsureModelAsync_DownloadsOnce_AndReusesFile()
    {
        byte[] payload = new byte[77_691_713];
        var handler = new StubHttpHandler(payload);
        using var manager = new WhisperModelManager(
            _directory,
            new WhisperModelCatalog(),
            new FakeLogger(),
            handler);
        var progress = new List<ModelProgress>();
        var progressReporter = new SynchronousProgress<ModelProgress>(progress.Add);

        string path = await manager.EnsureModelAsync("tiny", progressReporter);

        Assert.Equal(Path.Combine(_directory, "ggml-tiny.bin"), path);
        Assert.True(File.Exists(path));
        Assert.Equal(payload.Length, new FileInfo(path).Length);
        Assert.Equal(1, handler.Calls);
        Assert.Contains(progress, item => item.Stage == ModelProgressStage.Downloading && item.BytesReceived == payload.Length);
        Assert.All(progress, item => Assert.Equal("tiny", item.ModelId));
        Assert.False(File.Exists(path + ".part"));

        string secondPath = await manager.EnsureModelAsync("tiny", progressReporter);

        Assert.Equal(path, secondPath);
        Assert.Equal(1, handler.Calls);
    }

    [Fact]
    public async Task EnsureModelAsync_UnknownModel_ThrowsWithoutHttp()
    {
        var handler = new StubHttpHandler(Array.Empty<byte>());
        using var manager = new WhisperModelManager(
            _directory,
            new WhisperModelCatalog(),
            new FakeLogger(),
            handler);

        await Assert.ThrowsAsync<ModelProvisioningException>(() => manager.EnsureModelAsync("unknown", null));
        Assert.Equal(0, handler.Calls);
    }

    [Fact]
    public async Task EnsureModelAsync_HttpError_ThrowsFriendlyProvisioningException()
    {
        var handler = new StubHttpHandler(Array.Empty<byte>(), HttpStatusCode.NotFound);
        using var manager = new WhisperModelManager(
            _directory,
            new WhisperModelCatalog(),
            new FakeLogger(),
            handler);

        ModelProvisioningException exception = await Assert.ThrowsAsync<ModelProvisioningException>(
            () => manager.EnsureModelAsync("tiny", null));

        Assert.Contains("404", exception.Message, StringComparison.Ordinal);
        Assert.False(File.Exists(Path.Combine(_directory, "ggml-tiny.bin")));
        Assert.False(File.Exists(Path.Combine(_directory, "ggml-tiny.bin.part")));
    }

    private sealed class StubHttpHandler : HttpMessageHandler
    {
        private readonly byte[] _payload;
        private readonly HttpStatusCode _statusCode;
        private int _calls;

        public StubHttpHandler(byte[] payload, HttpStatusCode statusCode = HttpStatusCode.OK)
        {
            _payload = payload;
            _statusCode = statusCode;
        }

        public int Calls => Volatile.Read(ref _calls);

        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref _calls);
            var content = new ByteArrayContent(_payload);
            content.Headers.ContentLength = _payload.Length;
            var response = new HttpResponseMessage(_statusCode)
            {
                Content = content
            };
            return Task.FromResult(response);
        }
    }

    private sealed class SynchronousProgress<T> : IProgress<T>
    {
        private readonly Action<T> _handler;

        public SynchronousProgress(Action<T> handler)
        {
            _handler = handler;
        }

        public void Report(T value) => _handler(value);
    }
}
