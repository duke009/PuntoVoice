using System.Text;
using System.Text.Json;

namespace PuntoVoice.Infrastructure.Speech;

internal static class TinyAsrJson
{
    public static bool ApplySessionEvents(
        string? json,
        List<string> committed,
        List<string> partial,
        out bool changed)
    {
        changed = false;
        if (string.IsNullOrWhiteSpace(json))
        {
            return false;
        }

        try
        {
            using JsonDocument doc = JsonDocument.Parse(json);
            if (doc.RootElement.ValueKind != JsonValueKind.Array)
            {
                return false;
            }

            foreach (JsonElement ev in doc.RootElement.EnumerateArray())
            {
                if (!ev.TryGetProperty("type", out JsonElement typeElement))
                {
                    continue;
                }

                string type = typeElement.GetString() ?? string.Empty;
                switch (type)
                {
                    case "commit":
                    {
                        List<string> words = ReadWords(ev, "words");
                        if (words.Count > 0)
                        {
                            committed.AddRange(words);
                            changed = true;
                        }

                        if (partial.Count > 0)
                        {
                            partial.Clear();
                            changed = true;
                        }

                        break;
                    }
                    case "replace":
                    {
                        List<string> words = ReadWords(ev, "words");
                        committed.Clear();
                        committed.AddRange(words);
                        partial.Clear();
                        changed = true;
                        break;
                    }
                    case "partial":
                    {
                        List<string> words = ReadWords(ev, "open");
                        words.AddRange(ReadWords(ev, "tail"));
                        if (!words.SequenceEqual(partial, StringComparer.Ordinal))
                        {
                            partial.Clear();
                            partial.AddRange(words);
                            changed = true;
                        }

                        break;
                    }
                    case "eou":
                        break;
                }
            }
        }
        catch (JsonException)
        {
            return false;
        }

        return changed;
    }

    public static List<string> ReadWords(JsonElement ev, string property)
    {
        var result = new List<string>();
        if (ev.TryGetProperty(property, out JsonElement array) && array.ValueKind == JsonValueKind.Array)
        {
            foreach (JsonElement word in array.EnumerateArray())
            {
                if (word.TryGetProperty("text", out JsonElement textElement))
                {
                    string? text = textElement.GetString();
                    if (!string.IsNullOrEmpty(text))
                    {
                        result.Add(text);
                    }
                }
            }
        }

        return result;
    }

    public static string JoinWords(IEnumerable<string> words)
    {
        var builder = new StringBuilder();
        foreach (string word in words)
        {
            if (string.IsNullOrEmpty(word))
            {
                continue;
            }

            bool needsSpace = builder.Length > 0
                && !char.IsWhiteSpace(builder[^1])
                && !char.IsWhiteSpace(word[0])
                && word[0] is not ('.' or ',' or '!' or '?' or ':' or ';' or ')' or ']' or '}' or '…' or '»' or '”');

            if (needsSpace)
            {
                builder.Append(' ');
            }

            builder.Append(word);
        }

        return builder.ToString().Trim();
    }
}
