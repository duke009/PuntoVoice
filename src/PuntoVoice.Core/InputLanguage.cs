namespace PuntoVoice.Core;

public enum InputLanguage
{
    English = 0,
    Russian = 1
}

public static class InputLanguageExtensions
{
    private const int PrimaryLanguageEnglish = 0x09;
    private const int PrimaryLanguageRussian = 0x19;
    private const int PrimaryLanguageMask = 0x03FF;

    public static string ToRecognitionCode(this InputLanguage language) =>
        language == InputLanguage.Russian ? "ru" : "en";

    public static string ToShortLabel(this InputLanguage language) =>
        language == InputLanguage.Russian ? "RU" : "EN";

    public static string ToDisplayName(this InputLanguage language) =>
        language == InputLanguage.Russian ? "Русский" : "English";

    public static bool TryFromLangId(int langId, out InputLanguage language)
    {
        switch (langId & PrimaryLanguageMask)
        {
            case PrimaryLanguageRussian:
                language = InputLanguage.Russian;
                return true;
            case PrimaryLanguageEnglish:
                language = InputLanguage.English;
                return true;
            default:
                language = InputLanguage.English;
                return false;
        }
    }
}
