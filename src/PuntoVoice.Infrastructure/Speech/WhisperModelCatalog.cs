namespace PuntoVoice.Infrastructure.Speech;

public sealed record WhisperModelDescriptor(
    string Id,
    string DisplayName,
    string FileName,
    string DownloadUrl,
    long SizeBytes,
    string ApproximateSize);

public sealed class WhisperModelCatalog
{
    private const string BaseDownloadUrl = "https://huggingface.co/ggerganov/whisper.cpp/resolve/main/";

    private static readonly IReadOnlyList<WhisperModelDescriptor> Models = new[]
    {
        new WhisperModelDescriptor(
            "tiny",
            "Tiny — самый быстрый, базовое качество",
            "ggml-tiny.bin",
            BaseDownloadUrl + "ggml-tiny.bin",
            77_691_713,
            "≈74 МБ"),
        new WhisperModelDescriptor(
            "base",
            "Base — оптимальный баланс скорости и качества",
            "ggml-base.bin",
            BaseDownloadUrl + "ggml-base.bin",
            147_951_465,
            "≈141 МБ"),
        new WhisperModelDescriptor(
            "small",
            "Small — лучшее качество для русского, медленнее",
            "ggml-small.bin",
            BaseDownloadUrl + "ggml-small.bin",
            487_601_967,
            "≈465 МБ")
    };

    public IReadOnlyList<WhisperModelDescriptor> All => Models;

    public bool TryGet(string? modelId, out WhisperModelDescriptor descriptor)
    {
        if (!string.IsNullOrWhiteSpace(modelId))
        {
            string normalized = modelId.Trim();
            foreach (WhisperModelDescriptor candidate in Models)
            {
                if (string.Equals(candidate.Id, normalized, StringComparison.OrdinalIgnoreCase))
                {
                    descriptor = candidate;
                    return true;
                }
            }
        }

        descriptor = null!;
        return false;
    }

    public WhisperModelDescriptor Get(string? modelId)
    {
        if (TryGet(modelId, out WhisperModelDescriptor descriptor))
        {
            return descriptor;
        }

        throw new ModelProvisioningException(
            $"Неизвестная модель распознавания '{modelId}'. Доступны: {string.Join(", ", Models.Select(model => model.Id))}.");
    }

    public string GetModelPath(string modelsDirectory, string? modelId)
    {
        WhisperModelDescriptor descriptor = Get(modelId);
        return Path.Combine(modelsDirectory, descriptor.FileName);
    }
}
