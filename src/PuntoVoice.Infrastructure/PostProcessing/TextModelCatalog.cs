using PuntoVoice.Core;
using PuntoVoice.Infrastructure.Speech;
using InputLanguage = PuntoVoice.Core.InputLanguage;

namespace PuntoVoice.Infrastructure.PostProcessing;

public sealed record TextModelDescriptor(
    InputLanguage Language,
    string LanguageId,
    string ProgressId,
    string DisplayName,
    string FileName,
    string DownloadUrl,
    long SizeBytes,
    string ApproximateSize,
    string LicenseNote);

public sealed class TextModelCatalog
{
    private const string ModelScopeRuUrl =
        "https://www.modelscope.cn/api/v1/models/Vikhrmodels/Vikhr-Qwen-2.5-1.5B-Instruct-GGUF/repo?Revision=master&FilePath=Vikhr-Qwen-2.5-1.5b-Instruct-Q4_K_M.gguf";

    private const string ModelScopeEnUrl =
        "https://www.modelscope.cn/api/v1/models/Qwen/Qwen2.5-1.5B-Instruct-GGUF/repo?Revision=master&FilePath=qwen2.5-1.5b-instruct-q4_k_m.gguf";

    private static readonly IReadOnlyList<TextModelDescriptor> Models = new[]
    {
        new TextModelDescriptor(
            InputLanguage.Russian,
            "ru",
            "text-ru",
            "Vikhr-Qwen-2.5-1.5B (RU)",
            "Vikhr-Qwen-2.5-1.5b-Instruct-Q4_K_M.gguf",
            ModelScopeRuUrl,
            985_700_992,
            "≈940 МБ",
            "Проверить лицензию Vikhr/Qwen перед публикацией"),
        new TextModelDescriptor(
            InputLanguage.English,
            "en",
            "text-en",
            "Qwen2.5-1.5B (EN)",
            "qwen2.5-1.5b-instruct-q4_k_m.gguf",
            ModelScopeEnUrl,
            1_117_320_736,
            "≈1,07 ГБ",
            "Apache-2.0 (Qwen2.5-1.5B)")
    };

    public IReadOnlyList<TextModelDescriptor> All => Models;

    public TextModelDescriptor Get(InputLanguage language)
    {
        foreach (TextModelDescriptor descriptor in Models)
        {
            if (descriptor.Language == language)
            {
                return descriptor;
            }
        }

        throw new ModelProvisioningException($"Нет текстовой ИИ-модели для языка {language}.");
    }

    public string GetModelPath(string modelsDirectory, InputLanguage language) =>
        Path.Combine(modelsDirectory, Get(language).FileName);
}
