using PuntoVoice.Infrastructure.Speech;

namespace PuntoVoice.Tests;

public sealed class TinyAsrModelCatalogTests
{
    [Fact]
    public void DefaultCatalog_ContainsSingleMultilingualModelSet()
    {
        var catalog = new TinyAsrModelCatalog();

        TinyAsrModelSet set = Assert.Single(catalog.All);
        Assert.Equal(TinyAsrModelCatalog.DefaultModelId, set.Id);
        Assert.Equal(3, set.Files.Count);
        Assert.Contains(set.Files, file => file.FileName == TinyAsrModelCatalog.AsrFileName);
        Assert.Contains(set.Files, file => file.FileName == TinyAsrModelCatalog.VadFileName);
        Assert.Contains(set.Files, file => file.FileName == TinyAsrModelCatalog.ParaFileName);
        Assert.All(set.Files, file =>
        {
            Assert.StartsWith("https://", file.DownloadUrl, StringComparison.Ordinal);
            Assert.EndsWith(".gz", file.DownloadUrl, StringComparison.Ordinal);
            Assert.True(file.RawSizeBytes > 100_000);
            Assert.True(file.CompressedSizeBytes > 100_000);
        });
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("tinyasr")]
    [InlineData("TINYASR")]
    public void Get_DefaultAndCaseInsensitiveIds_ReturnModelSet(string? input)
    {
        var catalog = new TinyAsrModelCatalog();

        Assert.Equal(TinyAsrModelCatalog.DefaultModelId, catalog.Get(input).Id);
    }

    [Fact]
    public void Get_UnknownModel_ThrowsProvisioningException()
    {
        var catalog = new TinyAsrModelCatalog();

        Assert.Throws<ModelProvisioningException>(() => catalog.Get("whisper-small"));
    }

    [Fact]
    public void GetModelDirectory_UsesModelIdSubfolder()
    {
        var catalog = new TinyAsrModelCatalog();

        Assert.Equal(
            Path.Combine(@"C:\models", TinyAsrModelCatalog.DefaultModelId),
            catalog.GetModelDirectory(@"C:\models"));
    }
}
