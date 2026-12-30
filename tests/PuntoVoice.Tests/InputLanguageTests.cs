using PuntoVoice.Core;

namespace PuntoVoice.Tests;

public sealed class InputLanguageTests
{
    [Theory]
    [InlineData(0x0419, true, InputLanguage.Russian)]
    [InlineData(0x0409, true, InputLanguage.English)]
    [InlineData(0x0407, false, InputLanguage.English)]
    [InlineData(0x0000, false, InputLanguage.English)]
    public void TryFromLangId_ResolvesPrimaryLanguage(int langId, bool expectedResult, InputLanguage expectedLanguage)
    {
        bool result = InputLanguageExtensions.TryFromLangId(langId, out InputLanguage language);

        Assert.Equal(expectedResult, result);
        Assert.Equal(expectedLanguage, language);
    }

    [Fact]
    public void Metadata_MapsToRecognitionCodesAndLabels()
    {
        Assert.Equal("ru", InputLanguage.Russian.ToRecognitionCode());
        Assert.Equal("en", InputLanguage.English.ToRecognitionCode());
        Assert.Equal("RU", InputLanguage.Russian.ToShortLabel());
        Assert.Equal("EN", InputLanguage.English.ToShortLabel());
        Assert.Equal("Русский", InputLanguage.Russian.ToDisplayName());
        Assert.Equal("English", InputLanguage.English.ToDisplayName());
    }
}
