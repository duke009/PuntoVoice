using PuntoVoice.Infrastructure.Speech;

namespace PuntoVoice.Tests;

public sealed class WhisperModelCatalogTests
{
    [Fact]
    public void DefaultCatalog_ContainsExpectedModels()
    {
        var catalog = new WhisperModelCatalog();

        Assert.Equal(new[] { "tiny", "base", "small" }, catalog.All.Select(model => model.Id).ToArray());
        Assert.All(catalog.All, model =>
        {
            Assert.StartsWith("https://", model.DownloadUrl, StringComparison.Ordinal);
            Assert.EndsWith(".bin", model.FileName, StringComparison.Ordinal);
            Assert.True(model.SizeBytes > 10_000_000);
        });
    }

    [Theory]
    [InlineData("base", "base")]
    [InlineData("BASE", "base")]
    [InlineData(" small ", "small")]
    public void Get_IsCaseInsensitiveAndTrims(string input, string expectedId)
    {
        var catalog = new WhisperModelCatalog();

        WhisperModelDescriptor descriptor = catalog.Get(input);

        Assert.Equal(expectedId, descriptor.Id);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("large-v3")]
    public void Get_UnknownModel_ThrowsProvisioningException(string? input)
    {
        var catalog = new WhisperModelCatalog();

        Assert.Throws<ModelProvisioningException>(() => catalog.Get(input));
    }

    [Fact]
    public void GetModelPath_UsesCatalogFileName()
    {
        var catalog = new WhisperModelCatalog();

        string path = catalog.GetModelPath(@"C:\models", "small");

        Assert.Equal(Path.Combine(@"C:\models", "ggml-small.bin"), path);
    }
}
