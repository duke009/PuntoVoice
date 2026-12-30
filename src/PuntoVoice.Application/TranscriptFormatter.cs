using System.Text.RegularExpressions;

namespace PuntoVoice.Application;

public static partial class TranscriptFormatter
{
    private static readonly Regex NonSpeechOnlyRegex = new(
        @"^(?:\[[^\]]{1,64}\]|\([^)]{1,64}\)|[♪\s]+)$",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Regex MultiSpaceRegex = new(@"[ \t]{2,}", RegexOptions.Compiled);

    public static string Format(string? rawText, bool appendTrailingSpace = true)
    {
        if (string.IsNullOrWhiteSpace(rawText))
        {
            return string.Empty;
        }

        string text = rawText.Trim();

        if (NonSpeechOnlyRegex.IsMatch(text))
        {
            return string.Empty;
        }

        // Диктовка всегда вставляется одной строкой: переносы абзацев TinyASR
        // превращались бы в Enter и отправляли сообщение в мессенджерах раньше времени.
        text = text
            .Replace("\r\n", " ", StringComparison.Ordinal)
            .Replace('\r', ' ')
            .Replace('\n', ' ')
            .Replace('\t', ' ');
        text = MultiSpaceRegex.Replace(text, " ").Trim();

        if (text.Length == 0)
        {
            return string.Empty;
        }

        if (appendTrailingSpace && !char.IsWhiteSpace(text[^1]))
        {
            text += " ";
        }

        return text;
    }
}
