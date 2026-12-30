namespace PuntoVoice.Infrastructure.Speech;

public sealed record TinyAsrModelFile(
    string FileName,
    string DownloadUrl,
    long CompressedSizeBytes,
    long RawSizeBytes);

public sealed record TinyAsrModelSet(
    string Id,
    string DisplayName,
    string ApproximateSize,
    IReadOnlyList<TinyAsrModelFile> Files);

public sealed record TinyAsrModelPaths(string AsrPath, string VadPath, string ParaPath);

public sealed class TinyAsrModelCatalog
{
    public const string DefaultModelId = "tinyasr";
    public const string AsrFileName = "en-ru-uk.tzf";
    public const string VadFileName = "silero_vad.onnx";
    public const string ParaFileName = "tinypar.tpar";

    private const string BaseDownloadUrl = "https://huggingface.co/TelegramMessenger/TinyASR/resolve/main/models/";

    private readonly TinyAsrModelSet _modelSet;

    public TinyAsrModelCatalog()
        : this(CreateDefaultFiles())
    {
    }

    public TinyAsrModelCatalog(IReadOnlyList<TinyAsrModelFile> files)
    {
        if (files is null || files.Count == 0)
        {
            throw new ArgumentException("Список файлов модели TinyASR не может быть пустым.", nameof(files));
        }

        _modelSet = new TinyAsrModelSet(
            DefaultModelId,
            "TinyASR (RU/EN, Zapformer INT4)",
            "≈38 МБ",
            files);
    }

    public TinyAsrModelSet ModelSet => _modelSet;

    public IReadOnlyList<TinyAsrModelSet> All => new[] { _modelSet };

    public TinyAsrModelSet Get(string? modelId)
    {
        if (string.IsNullOrWhiteSpace(modelId)
            || string.Equals(modelId.Trim(), _modelSet.Id, StringComparison.OrdinalIgnoreCase))
        {
            return _modelSet;
        }

        throw new ModelProvisioningException(
            $"Неизвестный набор моделей распознавания '{modelId}'. Доступен только '{_modelSet.Id}'.");
    }

    public string GetModelDirectory(string modelsDirectory, string? modelId = null) =>
        Path.Combine(modelsDirectory, Get(modelId).Id);

    private static IReadOnlyList<TinyAsrModelFile> CreateDefaultFiles() => new[]
    {
        new TinyAsrModelFile(
            AsrFileName,
            BaseDownloadUrl + AsrFileName + ".gz",
            33_400_935,
            38_257_705),
        new TinyAsrModelFile(
            VadFileName,
            BaseDownloadUrl + VadFileName + ".gz",
            1_936_861,
            2_204_103),
        new TinyAsrModelFile(
            ParaFileName,
            BaseDownloadUrl + ParaFileName + ".gz",
            714_826,
            809_036)
    };
}
