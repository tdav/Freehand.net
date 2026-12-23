using System.Text;
using System.Text.RegularExpressions;

namespace Supertonic.Tts.Inference;

/// <summary>
/// Text normalization ported verbatim (logic-wise) from the official Supertonic
/// C# example. Produces the language-tagged string mapped to ids by <see cref="UnicodeProcessor"/>.
/// </summary>
public static class TextNormalizer
{
    private static readonly Dictionary<string, string> Replacements = new()
    {
        { "–", "-" }, { "‑", "-" }, { "—", "-" }, { "_", " " },
        { "“", "\"" }, { "”", "\"" }, { "‘", "'" }, { "’", "'" },
        { "´", "'" }, { "`", "'" }, { "[", " " }, { "]", " " }, { "|", " " },
        { "/", " " }, { "#", " " }, { "→", " " }, { "←", " " }
    };

    private static readonly Dictionary<string, string> ExpressionReplacements = new()
    {
        { "@", " at " }, { "e.g.,", "for example, " }, { "i.e.,", "that is, " }
    };

    public static string Normalize(string text, string lang)
    {
        if (!SupportedLanguages.IsSupported(lang))
        {
            throw new ArgumentException(
                $"Invalid language: {lang}. Available: {string.Join(", ", SupportedLanguages.All)}");
        }

        text = text.Normalize(NormalizationForm.FormKD);
        text = RemoveEmojis(text);

        foreach (var kvp in Replacements)
        {
            text = text.Replace(kvp.Key, kvp.Value);
        }

        text = Regex.Replace(text, @"[♥☆♡©\\]", "");

        foreach (var kvp in ExpressionReplacements)
        {
            text = text.Replace(kvp.Key, kvp.Value);
        }

        text = Regex.Replace(text, @" ,", ",");
        text = Regex.Replace(text, @" \.", ".");
        text = Regex.Replace(text, @" !", "!");
        text = Regex.Replace(text, @" \?", "?");
        text = Regex.Replace(text, @" ;", ";");
        text = Regex.Replace(text, @" :", ":");
        text = Regex.Replace(text, @" '", "'");

        while (text.Contains("\"\"")) text = text.Replace("\"\"", "\"");
        while (text.Contains("''")) text = text.Replace("''", "'");
        while (text.Contains("``")) text = text.Replace("``", "`");

        text = Regex.Replace(text, @"\s+", " ").Trim();

        if (!Regex.IsMatch(text, @"[.!?;:,'""""'')\]}…。」』】〉》›»]$"))
        {
            text += ".";
        }

        return $"<{lang}>" + text + $"</{lang}>";
    }

    private static string RemoveEmojis(string text)
    {
        var result = new StringBuilder();
        for (int i = 0; i < text.Length; i++)
        {
            int codePoint;
            if (char.IsHighSurrogate(text[i]) && i + 1 < text.Length && char.IsLowSurrogate(text[i + 1]))
            {
                codePoint = char.ConvertToUtf32(text[i], text[i + 1]);
                i++;
            }
            else
            {
                codePoint = text[i];
            }

            bool isEmoji =
                (codePoint >= 0x1F600 && codePoint <= 0x1F64F) ||
                (codePoint >= 0x1F300 && codePoint <= 0x1F5FF) ||
                (codePoint >= 0x1F680 && codePoint <= 0x1F6FF) ||
                (codePoint >= 0x1F700 && codePoint <= 0x1F77F) ||
                (codePoint >= 0x1F780 && codePoint <= 0x1F7FF) ||
                (codePoint >= 0x1F800 && codePoint <= 0x1F8FF) ||
                (codePoint >= 0x1F900 && codePoint <= 0x1F9FF) ||
                (codePoint >= 0x1FA00 && codePoint <= 0x1FA6F) ||
                (codePoint >= 0x1FA70 && codePoint <= 0x1FAFF) ||
                (codePoint >= 0x2600 && codePoint <= 0x26FF) ||
                (codePoint >= 0x2700 && codePoint <= 0x27BF) ||
                (codePoint >= 0x1F1E6 && codePoint <= 0x1F1FF);

            if (!isEmoji)
            {
                if (codePoint > 0xFFFF) result.Append(char.ConvertFromUtf32(codePoint));
                else result.Append((char)codePoint);
            }
        }
        return result.ToString();
    }
}
