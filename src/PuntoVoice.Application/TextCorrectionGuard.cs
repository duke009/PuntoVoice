using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using PuntoVoice.Core;

namespace PuntoVoice.Application;

public sealed record CorrectionDecision(bool Accepted, string Text, string Reason);

/// <summary>
/// Проверяет ответ языковой модели перед вставкой: не даёт заменить текст пояснением,
/// стихом, переводом или ответом на вопрос. При отклонении используется исходный текст распознавания.
/// </summary>
public static class TextCorrectionGuard
{
    private const double MinSimilarity = 0.35d;
    private const int MinWordsForSimilarity = 1;

    private static readonly string[] ExplanationPrefixes =
    {
        "вот ", "конечно", "исправленный", "готовый текст", "here is", "here's", "sure", "certainly",
        "corrected text", "corrected english", "as an ai"
    };

    public static CorrectionDecision Validate(string original, string? modelOutput, InputLanguage language)
    {
        string source = original.Trim();
        string output = CleanOutput(modelOutput);

        if (output.Length == 0)
        {
            return new CorrectionDecision(false, source, "empty output");
        }

        if (output.Contains("<transcript", StringComparison.OrdinalIgnoreCase)
            || output.Contains("```", StringComparison.Ordinal)
            || output.Contains("<|", StringComparison.Ordinal))
        {
            return new CorrectionDecision(false, source, "markup/format garbage");
        }

        if (!source.Contains('\n') && output.Contains('\n'))
        {
            return new CorrectionDecision(false, source, "unexpected multi-line answer");
        }

        if (ExplanationPrefixes.Any(prefix => output.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)))
        {
            return new CorrectionDecision(false, source, "looks like an explanation, not a correction");
        }

        int rawWords = CountWords(source);
        int outputWords = CountWords(output);
        double wordRatio = rawWords == 0 ? 1d : (double)outputWords / rawWords;
        double minRatio = rawWords <= 3 ? 0.3d : 0.5d;
        double maxRatio = rawWords <= 3 ? 2.5d : 1.7d;
        if (wordRatio < minRatio || wordRatio > maxRatio)
        {
            return new CorrectionDecision(false, source, $"word ratio {wordRatio:F2} outside {minRatio:F1}..{maxRatio:F1}");
        }

        if (!SameMultiset(ExtractNumbers(source), ExtractNumbers(output)))
        {
            return new CorrectionDecision(false, source, "numbers changed");
        }

        if (!SameMultiset(ExtractLinks(source), ExtractLinks(output)))
        {
            return new CorrectionDecision(false, source, "links/emails changed");
        }

        double rawCyrillicShare = CyrillicShare(source);
        double outputCyrillicShare = CyrillicShare(output);
        if (language == InputLanguage.Russian)
        {
            // Допускаем латинские бренды (Google Chrome, YouTube), но не полный перевод на английский.
            if (rawCyrillicShare >= 0.5d && outputCyrillicShare < 0.25d)
            {
                return new CorrectionDecision(
                    false,
                    source,
                    $"language/script drift (cyr {rawCyrillicShare:F2}->{outputCyrillicShare:F2})");
            }
        }
        else
        {
            double rawLatinShare = 1d - rawCyrillicShare;
            double outputLatinShare = 1d - outputCyrillicShare;
            if (rawLatinShare >= 0.8d && outputLatinShare < 0.6d)
            {
                return new CorrectionDecision(
                    false,
                    source,
                    $"language/script drift (latin {rawLatinShare:F2}->{outputLatinShare:F2})");
            }
        }

        if (CountWords(source) >= MinWordsForSimilarity)
        {
            double similarity = Similarity(source, output);
            if (similarity < MinSimilarity)
            {
                return new CorrectionDecision(false, source, $"too far from source (sim {similarity:F2})");
            }
        }

        return new CorrectionDecision(true, output, "ok");
    }

    public static string CleanOutput(string? output)
    {
        if (string.IsNullOrWhiteSpace(output))
        {
            return string.Empty;
        }

        string text = output
            .Replace("<|im_end|>", string.Empty, StringComparison.Ordinal)
            .Replace("<|endoftext|>", string.Empty, StringComparison.Ordinal)
            .Replace("</s>", string.Empty, StringComparison.Ordinal)
            .Trim();

        if (text.Length >= 2
            && ((text[0] == '"' && text[^1] == '"')
                || (text[0] == '«' && text[^1] == '»')
                || (text[0] == '“' && text[^1] == '”')))
        {
            text = text[1..^1].Trim();
        }

        return text;
    }

    public static int CountWords(string text) =>
        Regex.Matches(text, @"[\p{L}\p{N}]+(?:[-'’][\p{L}\p{N}]+)*").Count;

    public static double Similarity(string first, string second)
    {
        string a = NormalizeForSimilarity(first);
        string b = NormalizeForSimilarity(second);
        if (a.Length == 0 && b.Length == 0)
        {
            return 1d;
        }

        int max = Math.Max(a.Length, b.Length);
        if (max == 0)
        {
            return 1d;
        }

        return 1d - (double)Levenshtein(a, b) / max;
    }

    private static List<string> ExtractNumbers(string text) =>
        Regex.Matches(text, @"\d+(?:[.,]\d+)?")
            .Select(match => match.Value)
            .OrderBy(value => value, StringComparer.Ordinal)
            .ToList();

    private static List<string> ExtractLinks(string text) =>
        Regex.Matches(text, @"https?://\S+|\b[\w.+-]+@[\w-]+(?:\.[\w-]+)+\b")
            .Select(match => match.Value.TrimEnd('.', ',', ')', ']', '>'))
            .OrderBy(value => value, StringComparer.Ordinal)
            .ToList();

    private static bool SameMultiset(List<string> left, List<string> right) =>
        left.Count == right.Count && left.SequenceEqual(right, StringComparer.Ordinal);

    private static double CyrillicShare(string text)
    {
        int cyrillic = 0;
        int latin = 0;
        foreach (char character in text)
        {
            if (character is >= 'А' and <= 'я' or 'Ё' or 'ё')
            {
                cyrillic++;
            }
            else if (character is >= 'A' and <= 'Z' or >= 'a' and <= 'z')
            {
                latin++;
            }
        }

        int total = cyrillic + latin;
        return total == 0 ? 0d : (double)cyrillic / total;
    }

    private static string NormalizeForSimilarity(string text)
    {
        string lower = text.ToLower(CultureInfo.InvariantCulture).Replace('ё', 'е');
        var builder = new StringBuilder(lower.Length);
        bool lastSpace = true;
        foreach (char character in lower)
        {
            if (char.IsLetterOrDigit(character))
            {
                builder.Append(character);
                lastSpace = false;
            }
            else if (char.IsWhiteSpace(character) && !lastSpace)
            {
                builder.Append(' ');
                lastSpace = true;
            }
        }

        return builder.ToString().Trim();
    }

    private static int Levenshtein(string a, string b)
    {
        if (a.Length == 0)
        {
            return b.Length;
        }

        if (b.Length == 0)
        {
            return a.Length;
        }

        var previous = new int[b.Length + 1];
        var current = new int[b.Length + 1];
        for (int j = 0; j <= b.Length; j++)
        {
            previous[j] = j;
        }

        for (int i = 1; i <= a.Length; i++)
        {
            current[0] = i;
            for (int j = 1; j <= b.Length; j++)
            {
                int cost = a[i - 1] == b[j - 1] ? 0 : 1;
                current[j] = Math.Min(
                    Math.Min(current[j - 1] + 1, previous[j] + 1),
                    previous[j - 1] + cost);
            }

            (previous, current) = (current, previous);
        }

        return previous[b.Length];
    }
}
