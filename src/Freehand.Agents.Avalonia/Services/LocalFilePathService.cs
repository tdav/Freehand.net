using System.Diagnostics;
using System.Text.RegularExpressions;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Media;

namespace Freehand.Agents.Avalonia.Services;

/// <summary>Фрагмент текста: обычный текст или распознанный полный локальный путь к файлу/папке.</summary>
public sealed record LocalPathSegment(string Text, string? FullPath);

/// <summary>Диапазон распознанного полного пути внутри текстового контрола <see cref="SelectableTextBlock"/>.</summary>
public sealed record LocalPathSpan(int StartIndex, int Length, string FullPath, bool IsLink = false);

/// <summary>
/// Распознавание полных локальных и сетевых (UNC) путей Windows в тексте сообщений,
/// оформление их без сдвига базовой линии и контекстное меню «Открыть с помощью проводника» / «Копировать путь» / «Копировать».
/// </summary>
public static partial class LocalFilePathService
{
    private static readonly char[] InvalidPathExtraChars = ['<', '>', '|', '"', '*', '?'];

    private static readonly AttachedProperty<PathContextState?> PathContextStateProperty =
        AvaloniaProperty.RegisterAttached<SelectableTextBlock, SelectableTextBlock, PathContextState?>("PathContextState");

    /// <summary>Список распознанных полных путей внутри <see cref="SelectableTextBlock"/> (для хит-теста и автотестов).</summary>
    public static readonly AttachedProperty<IReadOnlyList<LocalPathSpan>> DetectedPathsProperty =
        AvaloniaProperty.RegisterAttached<SelectableTextBlock, SelectableTextBlock, IReadOnlyList<LocalPathSpan>>(
            "DetectedPaths",
            []);

    /// <summary>Подменяемый обработчик открытия в проводнике (удобно для автотестов без запуска explorer.exe).</summary>
    public static Action<string>? OpenInExplorerOverride { get; set; }

    /// <summary>Подменяемый обработчик копирования в буфер обмена (удобно для автотестов в headless-среде).</summary>
    public static Action<string>? CopyToClipboardOverride { get; set; }

    /// <summary>Возвращает распознанные полные пути, привязанные к указанному <see cref="SelectableTextBlock"/>.</summary>
    public static IReadOnlyList<LocalPathSpan> GetDetectedPaths(SelectableTextBlock control) =>
        control.GetValue(DetectedPathsProperty);

    /// <summary>Нормализует путь каталога: приводит к абсолютному виду и убирает хвостовой разделитель (кроме корня диска <c>C:\</c>).</summary>
    public static string NormalizeDisplayDirectoryPath(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return string.Empty;
        }

        return Path.TrimEndingDirectorySeparator(Path.GetFullPath(path.Trim()));
    }

    /// <summary>
    /// Проверяет, является ли <paramref name="candidate"/> полным (абсолютным) локальным или UNC-путём,
    /// и возвращает очищенный путь к файлу/папке (без суффиксов номера строки вроде <c>:42</c> или <c>(42,10)</c>).
    /// </summary>
    public static bool TryExtractFullPath(string? candidate, out string fullPath)
    {
        fullPath = string.Empty;
        if (string.IsNullOrWhiteSpace(candidate))
        {
            return false;
        }

        var raw = candidate.Trim();
        if (raw.Length >= 2 && ((raw[0] == '"' && raw[^1] == '"') || (raw[0] == '\'' && raw[^1] == '\'')))
        {
            raw = raw[1..^1].Trim();
        }

        if (raw.Length == 0)
        {
            return false;
        }

        // Поддержка file:///C:/... (включая ссылки с якорем #L10-L20).
        if (raw.StartsWith("file://", StringComparison.OrdinalIgnoreCase))
        {
            var hashIndex = raw.IndexOf('#');
            var uriPart = hashIndex >= 0 ? raw[..hashIndex] : raw;
            if (!Uri.TryCreate(uriPart, UriKind.Absolute, out var fileUri) || !fileUri.IsFile)
            {
                return false;
            }

            raw = fileUri.LocalPath;
        }

        // Отсекаем веб-ссылки и иные схемы вроде https://, mailto:, ftp://.
        if (raw.Contains("://", StringComparison.Ordinal))
        {
            return false;
        }

        var cleaned = StripLocationSuffix(raw).Trim();
        // Не принимаем команды чата (/help, /status) за пути.
        if (!IsAbsoluteWindowsOrUncPath(cleaned) && !IsUnixPath(cleaned))
        {
            return false;
        }

        if (cleaned.IndexOfAny(InvalidPathExtraChars) >= 0)
        {
            return false;
        }

        foreach (var ch in cleaned)
        {
            if (char.IsControl(ch))
            {
                return false;
            }
        }

        // Проверяем, что после префикса диска (C:) нет посторонних двоеточий.
        if (cleaned.Length > 2 && cleaned[1] == ':' && cleaned.IndexOf(':', 2) >= 0)
        {
            return false;
        }

        fullPath = NormalizePathSeparators(cleaned);
        return fullPath.Length > 0;
    }

    /// <summary>Разбивает произвольный текст на чередующиеся сегменты обычного текста и полных путей к файлам/папкам.</summary>
    public static IReadOnlyList<LocalPathSegment> SplitTextWithFullPaths(string text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return [];
        }

        var matches = PathCandidateRegex().Matches(text);
        if (matches.Count == 0)
        {
            return [new LocalPathSegment(text, null)];
        }

        var segments = new List<LocalPathSegment>(matches.Count * 2 + 1);
        var cursor = 0;

        foreach (Match match in matches)
        {
            var start = match.Index;
            if (start < cursor)
            {
                continue;
            }

            var isQuoted = match.Groups["quoted"].Success;
            string token;
            int tokenStart;
            int tokenLength;

            if (isQuoted)
            {
                var inner = match.Groups["quoted"];
                token = inner.Value;
                tokenStart = inner.Index;
                tokenLength = inner.Length;
            }
            else
            {
                token = TrimTrailingPunctuation(match.Value);
                tokenStart = start;
                tokenLength = token.Length;
            }

            if (tokenLength == 0 || !TryExtractFullPath(token, out var fullPath))
            {
                continue;
            }

            if (tokenStart > cursor)
            {
                segments.Add(new LocalPathSegment(text[cursor..tokenStart], null));
            }

            segments.Add(new LocalPathSegment(text.Substring(tokenStart, tokenLength), fullPath));
            cursor = tokenStart + tokenLength;
        }

        if (segments.Count == 0)
        {
            return [new LocalPathSegment(text, null)];
        }

        if (cursor < text.Length)
        {
            segments.Add(new LocalPathSegment(text[cursor..], null));
        }

        return segments;
    }

    /// <summary>Формирует параметры запуска Windows Explorer для указанного полного пути к файлу или папке.</summary>
    public static ProcessStartInfo BuildExplorerStartInfo(string fullPath)
    {
        var normalized = NormalizePathSeparators(fullPath.Trim());
        if (File.Exists(normalized))
        {
            return new ProcessStartInfo("explorer.exe", $"/select,\"{normalized}\"")
            {
                UseShellExecute = true,
            };
        }

        if (Directory.Exists(normalized))
        {
            return new ProcessStartInfo("explorer.exe", $"\"{normalized}\"")
            {
                UseShellExecute = true,
            };
        }

        // Если файл ещё не создан или был перемещён — открываем ближайшую существующую родительскую папку.
        var current = Path.GetDirectoryName(normalized);
        while (!string.IsNullOrEmpty(current))
        {
            if (Directory.Exists(current))
            {
                return new ProcessStartInfo("explorer.exe", $"\"{current}\"")
                {
                    UseShellExecute = true,
                };
            }

            var next = Path.GetDirectoryName(current);
            if (string.Equals(next, current, StringComparison.OrdinalIgnoreCase))
            {
                break;
            }

            current = next;
        }

        return new ProcessStartInfo("explorer.exe", $"/select,\"{normalized}\"")
        {
            UseShellExecute = true,
        };
    }

    /// <summary>Открывает указанный файл или каталог в проводнике Windows.</summary>
    public static void OpenInExplorer(string fullPath)
    {
        if (string.IsNullOrWhiteSpace(fullPath))
        {
            return;
        }

        if (OpenInExplorerOverride is { } testOverride)
        {
            testOverride(fullPath);
            return;
        }

        try
        {
            if (OperatingSystem.IsWindows())
            {
                Process.Start(BuildExplorerStartInfo(fullPath));
            }
            else if (OperatingSystem.IsMacOS() && IsUnixPath(fullPath))
            {
                var info = new ProcessStartInfo("/usr/bin/open");
                if (File.Exists(fullPath)) info.ArgumentList.Add("-R");
                info.ArgumentList.Add(fullPath);
                Process.Start(info);
            }
            else if (IsUnixPath(fullPath))
            {
                var target = File.Exists(fullPath) ? Path.GetDirectoryName(fullPath) ?? fullPath : fullPath;
                Process.Start(new ProcessStartInfo(target) { UseShellExecute = true });
            }
        }
        catch
        {
            // Ошибка запуска системного проводника не должна ронять GUI.
        }
    }

    /// <summary>Копирует указанный текст в системный буфер обмена.</summary>
    public static async Task CopyToClipboardAsync(Control owner, string text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return;
        }

        if (CopyToClipboardOverride is { } testOverride)
        {
            testOverride(text);
            return;
        }

        var clipboard = TopLevel.GetTopLevel(owner)?.Clipboard;
        if (clipboard is null)
        {
            return;
        }

        try
        {
            await clipboard.SetTextAsync(text);
        }
        catch
        {
            // Буфер обмена может быть недоступен в headless-среде.
        }
    }

    /// <summary>
    /// Создаёт чистый текстовый <see cref="Run"/> для распознанного полного пути без <see cref="InlineUIContainer"/>,
    /// чтобы строка сохраняла точную базовую линию, высоту строки и стандартное выделение текста.
    /// </summary>
    public static Run CreatePathRun(
        Control resourceHost,
        string displayText,
        bool isCodeSpan = false,
        bool isBold = false,
        bool isItalic = false,
        bool isStrike = false)
    {
        var text = isCodeSpan ? $" {displayText} " : displayText;
        var run = new Run(text)
        {
            FontWeight = isBold ? FontWeight.SemiBold : FontWeight.Normal,
            FontStyle = isItalic ? FontStyle.Italic : FontStyle.Normal,
            TextDecorations = isStrike
                ? [.. TextDecorations.Underline, .. TextDecorations.Strikethrough]
                : TextDecorations.Underline,
        };

        if (isCodeSpan)
        {
            run[!Run.FontFamilyProperty] = resourceHost.GetResourceObservable("Swiss.FontFamily.Mono").ToBinding();
            run[!Run.ForegroundProperty] = resourceHost.GetResourceObservable("Swiss.Code").ToBinding();
            run[!Run.BackgroundProperty] = resourceHost.GetResourceObservable("Swiss.Field").ToBinding();
        }
        else
        {
            run[!Run.ForegroundProperty] = resourceHost.GetResourceObservable("Swiss.Link").ToBinding();
        }

        return run;
    }

    /// <summary>
    /// Привязывает к <see cref="SelectableTextBlock"/> список распознанных полных путей и единое контекстное меню
    /// («Открыть с помощью проводника», «Копировать путь», «Копировать»), полностью заменяя встроенный ContextFlyout.
    /// </summary>
    public static void UpdatePathContext(
        SelectableTextBlock textBlock,
        IReadOnlyList<LocalPathSpan> spans,
        string fullPlainText)
    {
        textBlock.SetValue(DetectedPathsProperty, spans);

        var state = textBlock.GetValue(PathContextStateProperty);
        if (state is null)
        {
            state = new PathContextState();
            textBlock.SetValue(PathContextStateProperty, state);

            // Убираем встроенный ContextFlyout SelectableTextBlock (где есть только «Копировать»,
            // не работающее без ручного выделения текста), и ставим полноценное ContextMenu.
            textBlock.ContextFlyout = null;

            var menu = new ContextMenu();
            textBlock.ContextMenu = menu;

            textBlock.AddHandler(
                InputElement.PointerPressedEvent,
                (_, e) =>
                {
                    var current = e.GetCurrentPoint(textBlock);
                    var pos = current.Position;
                    if (current.Properties.IsRightButtonPressed)
                    {
                        state.LastRightClickPoint = pos;
                    }
                    else if (current.Properties.IsLeftButtonPressed && state.Spans.Count > 0)
                    {
                        var hitLink = FindSpanAtPoint(textBlock, state.Spans, pos);
                        if (hitLink is { IsLink: true })
                        {
                            OpenInExplorer(hitLink.FullPath);
                            e.Handled = true;
                        }
                    }
                },
                RoutingStrategies.Tunnel);

            textBlock.ContextRequested += (_, e) =>
            {
                if (e.TryGetPosition(textBlock, out var pos))
                {
                    state.LastRightClickPoint = pos;
                }
            };

            menu.Opening += (_, _) => PopulateContextMenu(menu, textBlock, state);
        }

        state.Spans = spans;
        state.FullPlainText = fullPlainText;

        if (textBlock.ContextMenu is { } existingMenu)
        {
            PopulateContextMenu(existingMenu, textBlock, state);
        }
    }

    private static void PopulateContextMenu(ContextMenu menu, SelectableTextBlock textBlock, PathContextState state)
    {
        menu.Items.Clear();

        string? hitPath = null;
        if (state.LastRightClickPoint is { } clickPoint && state.Spans.Count > 0)
        {
            hitPath = FindSpanAtPoint(textBlock, state.Spans, clickPoint)?.FullPath;
        }

        if (hitPath is null && !string.IsNullOrWhiteSpace(textBlock.SelectedText)
            && TryExtractFullPath(textBlock.SelectedText, out var selectedPath))
        {
            hitPath = selectedPath;
        }

        var distinctPaths = state.Spans
            .Select(s => s.FullPath)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        if (hitPath is null && distinctPaths.Count == 1)
        {
            hitPath = distinctPaths[0];
        }

        if (hitPath is not null)
        {
            var pathCopy = hitPath;
            var openItem = new MenuItem { Header = "Открыть с помощью проводника" };
            openItem.Click += (_, _) => OpenInExplorer(pathCopy);
            menu.Items.Add(openItem);

            var copyPathItem = new MenuItem { Header = "Копировать путь" };
            copyPathItem.Click += async (_, _) => await CopyToClipboardAsync(textBlock, pathCopy);
            menu.Items.Add(copyPathItem);

            menu.Items.Add(new Separator());
        }
        else if (distinctPaths.Count > 1)
        {
            foreach (var path in distinctPaths.Take(6))
            {
                var pathCopy = path;
                var shortName = Path.GetFileName(Path.TrimEndingDirectorySeparator(pathCopy));
                if (string.IsNullOrEmpty(shortName))
                {
                    shortName = pathCopy;
                }

                var openItem = new MenuItem { Header = $"Открыть с помощью проводника: {shortName}" };
                openItem.Click += (_, _) => OpenInExplorer(pathCopy);
                menu.Items.Add(openItem);
            }

            menu.Items.Add(new Separator());
        }

        var copyItem = new MenuItem { Header = "Копировать" };
        copyItem.Click += async (_, _) =>
        {
            var selected = textBlock.SelectedText;
            var toCopy = !string.IsNullOrEmpty(selected)
                ? selected
                : !string.IsNullOrEmpty(state.FullPlainText)
                    ? state.FullPlainText
                    : textBlock.Text ?? string.Empty;
            await CopyToClipboardAsync(textBlock, toCopy);
        };
        menu.Items.Add(copyItem);
    }

    private static LocalPathSpan? FindSpanAtPoint(SelectableTextBlock textBlock, IReadOnlyList<LocalPathSpan> spans, Point point)
    {
        if (spans.Count == 0)
        {
            return null;
        }

        try
        {
            var padding = textBlock.Padding;
            var layoutPoint = new Point(point.X - padding.Left, point.Y - padding.Top);
            var hit = textBlock.TextLayout.HitTestPoint(layoutPoint);
            var pos = hit.TextPosition;
            foreach (var span in spans)
            {
                if (pos >= span.StartIndex - 1 && pos <= span.StartIndex + span.Length + 1)
                {
                    return span;
                }
            }
        }
        catch
        {
            // В headless-режиме до раскладки TextLayout может быть недоступен.
        }

        return null;
    }

    private static bool IsAbsoluteWindowsOrUncPath(string path)
    {
        if (path.Length >= 3
            && char.IsAsciiLetter(path[0])
            && path[1] == ':'
            && path[2] is '\\' or '/')
        {
            return true;
        }

        // UNC-путь вида \\server\share или \\server\share\file
        if (path.StartsWith(@"\\", StringComparison.Ordinal) && path.Length >= 5)
        {
            var rest = path[2..];
            var sep = rest.IndexOfAny(['\\', '/']);
            return sep > 0 && sep < rest.Length - 1;
        }

        return false;
    }

    private static string StripLocationSuffix(string path)
    {
        // Снимаем суффикс вида :42 или :42:10 в конце пути (например, C:\app\File.cs:42:10).
        var colonMatch = LineColumnColonSuffixRegex().Match(path);
        if (colonMatch.Success && colonMatch.Index > 2)
        {
            return path[..colonMatch.Index];
        }

        // Снимаем суффикс вида (42) или (42,10) в конце пути (формат MSBuild/Visual Studio).
        var parenMatch = LineColumnParenSuffixRegex().Match(path);
        if (parenMatch.Success && parenMatch.Index > 2)
        {
            return path[..parenMatch.Index];
        }

        return path;
    }

    private static string TrimTrailingPunctuation(string candidate)
    {
        var text = candidate;
        while (text.Length > 3)
        {
            var last = text[^1];
            if (last is '.' or ',' or ';' or '!' or '?' or '»' or '\'' or '"' or ':')
            {
                text = text[..^1];
                continue;
            }

            if (last == ')' && text.Count(c => c == ')') > text.Count(c => c == '('))
            {
                text = text[..^1];
                continue;
            }

            if (last == ']' && text.Count(c => c == ']') > text.Count(c => c == '['))
            {
                text = text[..^1];
                continue;
            }

            if (last == '}' && text.Count(c => c == '}') > text.Count(c => c == '{'))
            {
                text = text[..^1];
                continue;
            }

            break;
        }

        return text;
    }

    private static bool IsUnixPath(string path) =>
        !OperatingSystem.IsWindows() && path.StartsWith('/') && !path.StartsWith("//", StringComparison.Ordinal)
        && path.IndexOf('/', 1) > 1;

    private static string NormalizePathSeparators(string path)
    {
        if (IsUnixPath(path)) return Path.TrimEndingDirectorySeparator(path);
        var normalized = path.Replace('/', '\\');
        // Убираем хвостовой разделитель, кроме корня диска (C:\).
        while (normalized.Length > 3 && normalized.EndsWith('\\'))
        {
            normalized = normalized[..^1];
        }

        return normalized;
    }

    private sealed class PathContextState
    {
        public IReadOnlyList<LocalPathSpan> Spans { get; set; } = [];
        public string FullPlainText { get; set; } = string.Empty;
        public Point? LastRightClickPoint { get; set; }
    }

    [GeneratedRegex(
        """(?:"(?<quoted>(?:[A-Za-z]:[\\/]|\\\\[^\\/\r\n"]+[\\/][^\\/\r\n"]+|file:///|/[^/"]+/)[^\r\n"<>*?|]+)")|(?<![A-Za-z0-9_:/\\])(?:/[^/\s<>"'`|*?]+/[^\s<>"'`|*?]+|file:///[^\s<>"'`|*?]+|[A-Za-z]:[\\/][^\s<>"'`|*?]*|\\\\[^\\/\s<>"'`|*?]+[\\/][^\s<>"'`|*?]+)""",
        RegexOptions.Compiled | RegexOptions.IgnoreCase)]
    private static partial Regex PathCandidateRegex();

    [GeneratedRegex(@":\d+(?::\d+)?$", RegexOptions.Compiled)]
    private static partial Regex LineColumnColonSuffixRegex();

    [GeneratedRegex(@"\(\d+(?:,\d+)?\)$", RegexOptions.Compiled)]
    private static partial Regex LineColumnParenSuffixRegex();
}
