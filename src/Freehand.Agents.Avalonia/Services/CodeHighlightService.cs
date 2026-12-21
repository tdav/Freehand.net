using System.Net;
using Avalonia.Media;
using Meziantou.Framework.SyntaxHighlighting;

namespace Freehand.Agents.Avalonia.Services;

/// <summary>Сегмент подсвеченного кода с CSS-классом токена highlight.js.</summary>
public readonly record struct HighlightedCodeSpan(string Text, string? TokenClass);

/// <summary>
/// Подсветка синтаксиса блоков кода на базе <c>Meziantou.Framework.SyntaxHighlighting</c>
/// с сопоставлением классов токенов палитре Swiss Blue (Светлая / Тёмная).
/// </summary>
public static class CodeHighlightService
{
    private static readonly HighlightOptions DefaultOptions = new()
    {
        ClassPrefix = "hljs-",
        IgnoreIllegals = true,
        MatchTimeout = TimeSpan.FromSeconds(1),
    };

    /// <summary>Разбивает код на подсвеченные сегменты для указанного языка.</summary>
    public static IReadOnlyList<HighlightedCodeSpan> Tokenize(string code, string? language)
    {
        if (string.IsNullOrEmpty(code))
        {
            return [];
        }

        var normalized = NormalizeLanguage(language);
        if (string.IsNullOrWhiteSpace(normalized)
            || !SyntaxHighlighter.IsSupported(normalized)
            || !SyntaxHighlighter.TryHighlight(code, normalized, out var html, DefaultOptions)
            || string.IsNullOrEmpty(html))
        {
            return [new HighlightedCodeSpan(code, null)];
        }

        return ParseHighlightedHtml(html);
    }

    /// <summary>Возвращает кисть для токена с учётом светлой или тёмной темы Swiss Blue.</summary>
    public static IBrush? ResolveBrush(string? tokenClass, bool isDarkTheme)
    {
        if (string.IsNullOrWhiteSpace(tokenClass))
        {
            return null;
        }

        // Извлекаем основной класс токена (убираем префикс hljs- и берём первый сегмент до пробела/подчёркивания).
        var primary = tokenClass.Split(' ', StringSplitOptions.RemoveEmptyEntries)[0];
        if (primary.StartsWith("hljs-", StringComparison.Ordinal))
        {
            primary = primary["hljs-".Length..];
        }

        var hex = primary switch
        {
            "comment" or "quote" or "doctag" => isDarkTheme ? "#8B98A8" : "#6A737D",
            "keyword" or "selector-tag" or "meta-keyword" or "template-tag" => isDarkTheme ? "#6CB6FF" : "#005CC5",
            "string" or "regexp" or "addition" or "template-variable" => isDarkTheme ? "#8DDB8C" : "#22863A",
            "number" or "literal" or "symbol" or "bullet" => isDarkTheme ? "#F0B866" : "#B35900",
            "title" or "section" or "selector-id" or "selector-class" => isDarkTheme ? "#D2A8FF" : "#6F42C1",
            "type" or "built_in" or "class" or "params" => isDarkTheme ? "#79C0FF" : "#0065CE",
            "attr" or "attribute" or "variable" or "property" => isDarkTheme ? "#A5D6FF" : "#005CC5",
            "name" or "tag" => isDarkTheme ? "#7EE787" : "#22863A",
            "deletion" or "meta" => isDarkTheme ? "#FF9492" : "#B22238",
            _ => null,
        };

        return hex is null ? null : new SolidColorBrush(Color.Parse(hex));
    }

    private static string NormalizeLanguage(string? language)
    {
        var lang = (language ?? string.Empty).Trim().ToLowerInvariant();
        return lang switch
        {
            "c#" or "cs" => "csharp",
            "pwsh" or "ps1" => "powershell",
            "sh" or "shell" or "zsh" => "bash",
            "yml" => "yaml",
            "js" => "javascript",
            "ts" => "typescript",
            "py" => "python",
            "axaml" or "xaml" => "xml",
            _ => lang,
        };
    }

    private static List<HighlightedCodeSpan> ParseHighlightedHtml(string html)
    {
        var result = new List<HighlightedCodeSpan>();
        var stack = new Stack<string?>();
        var index = 0;

        while (index < html.Length)
        {
            var tagStart = html.IndexOf('<', index);
            if (tagStart < 0)
            {
                AppendText(result, html[index..], stack.Count > 0 ? stack.Peek() : null);
                break;
            }

            if (tagStart > index)
            {
                AppendText(result, html[index..tagStart], stack.Count > 0 ? stack.Peek() : null);
            }

            var tagEnd = html.IndexOf('>', tagStart + 1);
            if (tagEnd < 0)
            {
                AppendText(result, html[tagStart..], stack.Count > 0 ? stack.Peek() : null);
                break;
            }

            var tag = html[(tagStart + 1)..tagEnd];
            if (tag.StartsWith("/span", StringComparison.OrdinalIgnoreCase))
            {
                if (stack.Count > 0)
                {
                    stack.Pop();
                }
            }
            else if (tag.StartsWith("span", StringComparison.OrdinalIgnoreCase))
            {
                var className = ExtractClassAttribute(tag);
                stack.Push(className ?? (stack.Count > 0 ? stack.Peek() : null));
            }

            index = tagEnd + 1;
        }

        return result;
    }

    private static void AppendText(List<HighlightedCodeSpan> result, string rawText, string? tokenClass)
    {
        var decoded = WebUtility.HtmlDecode(rawText);
        if (decoded.Length == 0)
        {
            return;
        }

        if (result.Count > 0 && result[^1].TokenClass == tokenClass)
        {
            result[^1] = new HighlightedCodeSpan(result[^1].Text + decoded, tokenClass);
        }
        else
        {
            result.Add(new HighlightedCodeSpan(decoded, tokenClass));
        }
    }

    private static string? ExtractClassAttribute(string tag)
    {
        var marker = "class=\"";
        var start = tag.IndexOf(marker, StringComparison.OrdinalIgnoreCase);
        if (start < 0)
        {
            return null;
        }

        start += marker.Length;
        var end = tag.IndexOf('"', start);
        return end > start ? tag[start..end] : null;
    }
}
