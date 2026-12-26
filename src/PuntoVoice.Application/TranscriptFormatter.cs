using System.Text.RegularExpressions;

namespace PuntoVoice.Application;

public static partial class TranscriptFormatter
{
    private static readonly Regex NonSpeechOnlyRegex = new(
        @"^(?:\[[^\]]{1,64}\]|\([^)]{1,64}\)|[♪\s]+)$",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Regex MultiSpaceRegex = new(@"[ \t]{2,}", RegexOptions.Compiled);
    private static readonly Regex SpaceBeforeNewlineRegex = new(@"[ \t]+\n", RegexOptions.Compiled);
    private static readonly Regex SpaceAfterNewlineRegex = new(@"\n[ \t]+", RegexOptions.Compiled);
    private static readonly Regex MultiNewlineRegex = new(@"\n{3,}", RegexOptions.Compiled);

    public static string Format(string? rawText, bool appendTrailingSpace = true)
    {
        if (string.IsNullOrWhiteSpace(rawText))
        {
            return string.Empty;
        }

        string text = rawText
            .Replace("\r\n", "\n", StringComparison.Ordinal)
            .Replace('\r', '\n')
            .Trim();

        if (NonSpeechOnlyRegex.IsMatch(text))
        {
            return string.Empty;
        }

        text = text.Replace('\t', ' ');
        text = MultiSpaceRegex.Replace(text, " ");
        text = SpaceBeforeNewlineRegex.Replace(text, "\n");
        text = SpaceAfterNewlineRegex.Replace(text, "\n");
        text = MultiNewlineRegex.Replace(text, "\n\n").Trim();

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
