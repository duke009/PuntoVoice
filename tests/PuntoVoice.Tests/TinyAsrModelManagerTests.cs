using System.IO.Compression;
using System.Net;
using System.Text;
using PuntoVoice.Core;
using PuntoVoice.Infrastructure.Speech;
using PuntoVoice.Tests.Fakes;

namespace PuntoVoice.Tests;

public sealed class TinyAsrModelManagerTests : IDisposable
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
    public async Task EnsureModelAsync_DownloadsDecompressesAllFiles_AndReusesCache()
    {
        TestCatalog testCatalog = CreateTestCatalog();
        var handler = new StubHttpHandler(testCatalog.CompressedByUrl);
        var catalog = new TinyAsrModelCatalog(testCatalog.Files);
        using var manager = new TinyAsrModelManager(_directory, catalog, new FakeLogger(), handler);
        var progress = new List<ModelProgress>();
        var reporter = new SynchronousProgress<ModelProgress>(progress.Add);

        TinyAsrModelPaths paths = await manager.EnsureModelAsync(TinyAsrModelCatalog.DefaultModelId, reporter);

        Assert.Equal(3, handler.Calls);
        Assert.Equal(testCatalog.RawByFileName[TinyAsrModelCatalog.AsrFileName], await File.ReadAllBytesAsync(paths.AsrPath));
        Assert.Equal(testCatalog.RawByFileName[TinyAsrModelCatalog.VadFileName], await File.ReadAllBytesAsync(paths.VadPath));
        Assert.Equal(testCatalog.RawByFileName[TinyAsrModelCatalog.ParaFileName], await File.ReadAllBytesAsync(paths.ParaPath));
        Assert.Contains(progress, item => item.Stage == ModelProgressStage.Downloading && item.Fraction == 1d);
        Assert.All(progress, item => Assert.Equal(TinyAsrModelCatalog.DefaultModelId, item.ModelId));
        Assert.Empty(Directory.GetFiles(Path.GetDirectoryName(paths.AsrPath)!, "*.part"));
        Assert.Empty(Directory.GetFiles(Path.GetDirectoryName(paths.AsrPath)!, "*.gz"));

        TinyAsrModelPaths second = await manager.EnsureModelAsync(TinyAsrModelCatalog.DefaultModelId, reporter);

        Assert.Equal(paths, second);
        Assert.Equal(3, handler.Calls);
    }

    [Fact]
    public async Task EnsureModelAsync_HttpError_ThrowsFriendlyProvisioningException()
    {
        TestCatalog testCatalog = CreateTestCatalog();
        var handler = new StubHttpHandler(testCatalog.CompressedByUrl, HttpStatusCode.NotFound);
        var catalog = new TinyAsrModelCatalog(testCatalog.Files);
        using var manager = new TinyAsrModelManager(_directory, catalog, new FakeLogger(), handler);

        ModelProvisioningException exception = await Assert.ThrowsAsync<ModelProvisioningException>(
            () => manager.EnsureModelAsync(TinyAsrModelCatalog.DefaultModelId, null));

        Assert.Contains("404", exception.Message, StringComparison.Ordinal);
        string modelDirectory = Path.Combine(_directory, TinyAsrModelCatalog.DefaultModelId);
        Assert.False(File.Exists(Path.Combine(modelDirectory, TinyAsrModelCatalog.AsrFileName)));
        Assert.Empty(Directory.Exists(modelDirectory) ? Directory.GetFiles(modelDirectory, "*.part") : Array.Empty<string>());
    }

    [Fact]
    public async Task EnsureModelAsync_CorruptedGzip_ThrowsAndCleansPartials()
    {
        TestCatalog testCatalog = CreateTestCatalog();
        string asrUrl = testCatalog.Files[0].DownloadUrl;
        testCatalog.CompressedByUrl[asrUrl] = Encoding.UTF8.GetBytes("not a gzip stream");
        var handler = new StubHttpHandler(testCatalog.CompressedByUrl);
        var catalog = new TinyAsrModelCatalog(testCatalog.Files);
        using var manager = new TinyAsrModelManager(_directory, catalog, new FakeLogger(), handler);

        await Assert.ThrowsAsync<ModelProvisioningException>(
            () => manager.EnsureModelAsync(TinyAsrModelCatalog.DefaultModelId, null));

        string modelDirectory = Path.Combine(_directory, TinyAsrModelCatalog.DefaultModelId);
        Assert.Empty(Directory.GetFiles(modelDirectory, "*.part"));
    }

    [Fact]
    public async Task EnsureModelAsync_UnknownModel_ThrowsWithoutHttp()
    {
        TestCatalog testCatalog = CreateTestCatalog();
        var handler = new StubHttpHandler(testCatalog.CompressedByUrl);
        var catalog = new TinyAsrModelCatalog(testCatalog.Files);
        using var manager = new TinyAsrModelManager(_directory, catalog, new FakeLogger(), handler);

        await Assert.ThrowsAsync<ModelProvisioningException>(() => manager.EnsureModelAsync("unknown", null));
        Assert.Equal(0, handler.Calls);
    }

    private static TestCatalog CreateTestCatalog()
    {
        var rawByFileName = new Dictionary<string, byte[]>
        {
            [TinyAsrModelCatalog.AsrFileName] = Encoding.UTF8.GetBytes(new string('A', 4096)),
            [TinyAsrModelCatalog.VadFileName] = Encoding.UTF8.GetBytes(new string('V', 2048)),
            [TinyAsrModelCatalog.ParaFileName] = Encoding.UTF8.GetBytes(new string('P', 1024))
        };
        var files = new List<TinyAsrModelFile>();
        var compressedByUrl = new Dictionary<string, byte[]>();
        foreach ((string fileName, byte[] raw) in rawByFileName)
        {
            byte[] compressed = Gzip(raw);
            string url = $"https://example.test/{fileName}.gz";
            compressedByUrl[url] = compressed;
            files.Add(new TinyAsrModelFile(fileName, url, compressed.Length, raw.Length));
        }

        return new TestCatalog(files, compressedByUrl, rawByFileName);
    }

    private static byte[] Gzip(byte[] data)
    {
        using var output = new MemoryStream();
        using (var gzip = new GZipStream(output, CompressionLevel.SmallestSize, leaveOpen: true))
        {
            gzip.Write(data);
        }

        return output.ToArray();
    }

    private sealed record TestCatalog(
        IReadOnlyList<TinyAsrModelFile> Files,
        Dictionary<string, byte[]> CompressedByUrl,
        Dictionary<string, byte[]> RawByFileName);

    private sealed class StubHttpHandler : HttpMessageHandler
    {
        private readonly Dictionary<string, byte[]> _payloads;
        private readonly HttpStatusCode _statusCode;
        private int _calls;

        public StubHttpHandler(Dictionary<string, byte[]> payloads, HttpStatusCode statusCode = HttpStatusCode.OK)
        {
            _payloads = payloads;
            _statusCode = statusCode;
        }

        public int Calls => Volatile.Read(ref _calls);

        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref _calls);
            string url = request.RequestUri?.ToString() ?? string.Empty;
            byte[] payload = _payloads.TryGetValue(url, out byte[]? found) ? found : Array.Empty<byte>();
            var response = new HttpResponseMessage(_statusCode)
            {
                Content = new ByteArrayContent(payload)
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
