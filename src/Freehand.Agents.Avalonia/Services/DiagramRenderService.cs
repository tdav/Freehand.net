using System.Text;
using Meziantou.Framework.Diagrams;
using Meziantou.Framework.Graphviz;
using Meziantou.Framework.Imaging;
using Meziantou.Framework.Imaging.Formats;
using Meziantou.Framework.Imaging.Typography;
using Meziantou.Framework.Imaging.VectorGraphics;
using Meziantou.Framework.Mermaid;
using Meziantou.Framework.VectorGraphics;
using Microsoft.Extensions.Caching.Memory;

namespace Freehand.Agents.Avalonia.Services;

/// <summary>Тип поддерживаемого текстового описания диаграммы.</summary>
public enum DiagramSourceKind
{
    /// <summary>Диаграмма или график в формате Mermaid.</summary>
    Mermaid,

    /// <summary>Граф в формате Graphviz DOT.</summary>
    Graphviz,
}

/// <summary>Результат рендеринга диаграммы в растровое изображение и SVG.</summary>
public sealed record DiagramRenderResult(
    bool Success,
    string DiagramLabel,
    byte[]? PngBytes,
    string? Svg,
    int PixelWidth,
    int PixelHeight,
    double Scale,
    string? ErrorMessage);

/// <summary>
/// Сервис рендеринга диаграмм Mermaid и Graphviz DOT в PNG и SVG на базе
/// <c>Meziantou.Framework.Mermaid</c>, <c>Meziantou.Framework.Graphviz</c> и <c>Meziantou.Framework.Imaging.VectorGraphics</c>.
/// </summary>
public static class DiagramRenderService
{
    private const double DefaultScale = 2.0;
    private const int MaxCacheEntries = 128;

    private static readonly IMemoryCache Cache = new MemoryCache(new MemoryCacheOptions
    {
        SizeLimit = MaxCacheEntries,
    });

    private static readonly Lazy<SceneFontSet> CyrillicFonts = new(LoadUnicodeFontSet);

    /// <summary>Определяет, является ли язык fenced-блока диаграммой Mermaid или Graphviz.</summary>
    public static bool TryGetDiagramKind(string? language, out DiagramSourceKind kind)
    {
        var normalized = (language ?? string.Empty).Trim().ToLowerInvariant();
        if (normalized is "mermaid" or "mmd")
        {
            kind = DiagramSourceKind.Mermaid;
            return true;
        }

        if (normalized is "dot" or "graphviz")
        {
            kind = DiagramSourceKind.Graphviz;
            return true;
        }

        kind = default;
        return false;
    }

    /// <summary>Парсит и растеризует диаграмму с кэшированием по содержимому и теме.</summary>
    public static DiagramRenderResult Render(
        string sourceText,
        DiagramSourceKind kind,
        bool isDarkTheme,
        double scale = DefaultScale)
    {
        if (string.IsNullOrWhiteSpace(sourceText))
        {
            return new DiagramRenderResult(false, kind.ToString(), null, null, 0, 0, scale, "Пустое описание диаграммы.");
        }

        var trimmed = sourceText.Trim();
        var key = new CacheKey(kind, isDarkTheme, trimmed, scale);
        if (Cache.TryGetValue(key, out DiagramRenderResult? cached) && cached is not null)
        {
            return cached;
        }

        var rendered = RenderUncached(trimmed, kind, isDarkTheme, scale);
        Cache.Set(key, rendered, new MemoryCacheEntryOptions
        {
            Size = 1,
            SlidingExpiration = TimeSpan.FromMinutes(30),
        });
        return rendered;
    }

    private static DiagramRenderResult RenderUncached(
        string sourceText,
        DiagramSourceKind kind,
        bool isDarkTheme,
        double scale)
    {
        var theme = isDarkTheme ? DiagramTheme.Dark : DiagramTheme.Default;
        try
        {
            ISceneSource sceneSource;
            string label;

            if (kind == DiagramSourceKind.Mermaid)
            {
                var parseOptions = new MermaidParseOptions { DefaultTheme = theme };
                if (!MermaidDocument.TryParse(sourceText, parseOptions, out var document, out var error) || document is null)
                {
                    var message = !string.IsNullOrWhiteSpace(error.Message)
                        ? $"Ошибка синтаксиса Mermaid (строка {error.Line}, столбец {error.Column}): {error.Message}"
                        : "Не удалось разобрать диаграмму Mermaid.";
                    return new DiagramRenderResult(false, "Mermaid", null, null, 0, 0, scale, message);
                }

                sceneSource = document.Content;
                label = $"Mermaid · {document.DiagramType}";
            }
            else
            {
                var parseOptions = new GraphvizParseOptions { DefaultTheme = theme };
                if (!GraphvizDocument.TryParse(sourceText, parseOptions, out var document, out var error) || document is null)
                {
                    var message = !string.IsNullOrWhiteSpace(error.Message)
                        ? $"Ошибка синтаксиса Graphviz (строка {error.Line}, столбец {error.Column}): {error.Message}"
                        : "Не удалось разобрать граф Graphviz DOT.";
                    return new DiagramRenderResult(false, "Graphviz", null, null, 0, 0, scale, message);
                }

                sceneSource = document.Diagram;
                label = string.IsNullOrWhiteSpace(document.Name)
                    ? "Graphviz · DOT"
                    : $"Graphviz · {document.Name}";
            }

            var fontSet = CyrillicFonts.Value;
            var imageOptions = new SceneImageOptions
            {
                Scale = scale,
                Font = fontSet.Regular,
                BoldFont = fontSet.Bold,
                ItalicFont = fontSet.Italic,
                BoldItalicFont = fontSet.BoldItalic,
            };

            var measurer = SceneImageRenderer.CreateMeasurer(imageOptions);
            var scene = sceneSource.CreateScene(measurer);
            var svg = SvgSceneRenderer.Render(scene, new SvgRenderOptions());

            using var image = SceneImageRenderer.ToImage(scene, imageOptions);
            using var pngStream = new MemoryStream();
            image.Save(pngStream, new PngEncoder());
            var pngBytes = pngStream.ToArray();

            return new DiagramRenderResult(
                true,
                label,
                pngBytes,
                svg,
                image.Width,
                image.Height,
                scale,
                null);
        }
        catch (Exception ex)
        {
            return new DiagramRenderResult(
                false,
                kind == DiagramSourceKind.Mermaid ? "Mermaid" : "Graphviz",
                null,
                null,
                0,
                0,
                scale,
                $"Не удалось отрисовать диаграмму: {ex.Message}");
        }
    }

    private static SceneFontSet LoadUnicodeFontSet()
    {
        // Встроенный Liberation Sans содержит только латиницу; для кириллицы и Unicode
        // подбираем установленный системный шрифт с поддержкой кириллических глифов.
        var candidates = new[] { "Segoe UI", "Arial", "Inter", "DejaVu Sans", "Liberation Sans", "Noto Sans" };
        var cyrillicProbe = new Rune('Д');

        foreach (var family in candidates)
        {
            try
            {
                var regular = Font.LoadInstalled(family, weight: 400, isItalic: false);
                if (regular is null || !regular.ContainsGlyph(cyrillicProbe))
                {
                    continue;
                }

                var bold = Font.LoadInstalled(family, weight: 700, isItalic: false) ?? regular;
                var italic = Font.LoadInstalled(family, weight: 400, isItalic: true) ?? regular;
                var boldItalic = Font.LoadInstalled(family, weight: 700, isItalic: true) ?? bold;
                return new SceneFontSet(regular, bold, italic, boldItalic);
            }
            catch
            {
                // Пробуем следующее семейство шрифтов.
            }
        }

        return new SceneFontSet(null, null, null, null);
    }

    private readonly record struct CacheKey(DiagramSourceKind Kind, bool IsDarkTheme, string SourceText, double Scale);

    private readonly record struct SceneFontSet(Font? Regular, Font? Bold, Font? Italic, Font? BoldItalic);
}
