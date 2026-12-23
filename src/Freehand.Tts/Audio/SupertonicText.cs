using System.Text;
using System.Text.RegularExpressions;

namespace Freehand.Tts.Audio;

internal static class SupertonicText
{
    private const RegexOptions Linear = RegexOptions.NonBacktracking;
    private static readonly Regex Link = new(@"!?\[([^\]]+)\]\([^)]*\)", Linear);
    private static readonly Regex Url = new(@"(?:https?://|www\.)[^\s<>]+", Linear | RegexOptions.IgnoreCase);
    private static readonly Regex Inline = new(@"`[^`]*`|<[^>]+>", Linear);
    private static readonly Regex Metadata = new(@"^\[[\w.-]+\]\s*|[\p{Cc}\p{Cf}]", Linear);
    private static readonly Regex Formatting = new(@"^\s*[#>*+\-]+\s+|[*_~]+", Linear);
    private static readonly Regex Spaces = new(@"\s+", Linear);
    private static readonly Regex TableDivider = new(@"^\|?\s*:?-+:?\s*\|\s*[:|\s-]+$", Linear);

    internal static string Prepare(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var result = new StringBuilder();
        string? fence = null;
        var lines = text.ReplaceLineEndings("\n").Split('\n', StringSplitOptions.TrimEntries);
        for (int i = 0; i < lines.Length; i++)
        {
            var line = lines[i];
            if (fence != null)
            {
                if (line.StartsWith(fence, StringComparison.Ordinal)) fence = null;
                continue;
            }
            if (line.StartsWith("```") || line.StartsWith("~~~"))
            {
                fence = line[..3];
                continue;
            }
            if (line.Contains('|') && i + 1 < lines.Length && TableDivider.IsMatch(lines[i + 1]))
            {
                while (i + 1 < lines.Length && lines[i + 1].Contains('|')) i++;
                continue;
            }
            if (line.StartsWith('|') || line.Length == 0) continue;
            line = Inline.Replace(line, "");
            line = Link.Replace(line, "$1");
            line = Url.Replace(line, "");
            line = Metadata.Replace(line, " ");
            line = Formatting.Replace(line, "");
            line = Spaces.Replace(line, " ").Trim();
            if (!line.Any(char.IsLetterOrDigit)) continue;
            if (result.Length > 0) result.Append('\n');
            result.Append(line);
        }
        return result.ToString();
    }
}
