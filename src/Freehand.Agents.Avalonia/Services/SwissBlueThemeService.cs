using System.Globalization;
using System.Reflection;
using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Styling;

namespace Freehand.Agents.Avalonia.Services;

/// <summary>Режим освещения интерфейса Swiss Blue: Светлая, Тёмная или Как в системе.</summary>
public enum ThemeMode
{
    /// <summary>Следовать системной теме ОС.</summary>
    System,

    /// <summary>Светлая палитра Swiss Blue.</summary>
    Light,

    /// <summary>Тёмная палитра Swiss Blue.</summary>
    Dark,
}

/// <summary>
/// Загружает рабочие токены темы <b>Swiss Blue</b> из встроенного ресурса <c>design.json</c>
/// и заполняет словари <see cref="ThemeVariant.Light"/> и <see cref="ThemeVariant.Dark"/>,
/// а также типографику, отступы, размеры и радиусы в ресурсах приложения Avalonia.
/// </summary>
public sealed class SwissBlueThemeService
{
    /// <summary>Логическое имя встроенного ресурса <c>design.json</c>.</summary>
    public const string ResourceName = "Freehand.Agents.Avalonia.design.json";

    /// <summary>Имя загруженной дизайн-системы.</summary>
    public string ThemeName { get; private set; } = "Swiss Blue";

    /// <summary>Число цветовых ролей, загруженных из <c>design.json</c>.</summary>
    public int LoadedColorRoleCount { get; private set; }

    /// <summary>Применяет все токены из встроенного <c>design.json</c> к ресурсам <paramref name="app"/>.</summary>
    public void ApplyTo(Application app)
    {
        using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream(ResourceName)
            ?? throw new InvalidOperationException($"Встроенный ресурс дизайн-системы «{ResourceName}» не найден.");
        using var document = JsonDocument.Parse(stream);
        var root = document.RootElement;

        if (root.TryGetProperty("name", out var nameProp) && nameProp.ValueKind == JsonValueKind.String)
        {
            this.ThemeName = nameProp.GetString() ?? this.ThemeName;
        }

        var lightDict = new ResourceDictionary();
        var darkDict = new ResourceDictionary();
        var themeRoot = new ResourceDictionary();
        themeRoot.ThemeDictionaries[ThemeVariant.Light] = lightDict;
        themeRoot.ThemeDictionaries[ThemeVariant.Dark] = darkDict;

        var lightColors = new Dictionary<string, Color>(StringComparer.OrdinalIgnoreCase);
        var darkColors = new Dictionary<string, Color>(StringComparer.OrdinalIgnoreCase);

        // 1. Основные цветовые токены из color.tokens.
        if (root.TryGetProperty("color", out var colorSection)
            && colorSection.TryGetProperty("tokens", out var colorTokens)
            && colorTokens.ValueKind == JsonValueKind.Array)
        {
            foreach (var token in colorTokens.EnumerateArray())
            {
                var name = token.GetProperty("name").GetString();
                var value = token.GetProperty("value");
                if (string.IsNullOrWhiteSpace(name))
                {
                    continue;
                }

                if (value.TryGetProperty("light", out var l) && TryParseColor(l.GetString(), out var lightColor))
                {
                    lightColors[name] = lightColor;
                }

                if (value.TryGetProperty("dark", out var d) && TryParseColor(d.GetString(), out var darkColor))
                {
                    darkColors[name] = darkColor;
                }
            }
        }

        // 2. Расширенные роли из preview.colors (link, path, on-path, marked, success, warning, danger, track, keycap, button, workspace, shadow и др.).
        if (root.TryGetProperty("preview", out var previewSection)
            && previewSection.TryGetProperty("colors", out var previewColors)
            && previewColors.ValueKind == JsonValueKind.Object)
        {
            foreach (var prop in previewColors.EnumerateObject())
            {
                if (prop.Value.TryGetProperty("light", out var l) && TryParseColor(l.GetString(), out var lightColor))
                {
                    lightColors[prop.Name] = lightColor;
                }

                if (prop.Value.TryGetProperty("dark", out var d) && TryParseColor(d.GetString(), out var darkColor))
                {
                    darkColors[prop.Name] = darkColor;
                }
            }
        }

        this.LoadedColorRoleCount = Math.Max(lightColors.Count, darkColors.Count);

        PopulatePaletteDictionary(lightDict, lightColors);
        PopulatePaletteDictionary(darkDict, darkColors);

        // 3. Типографика из type.families и type.groups.
        if (root.TryGetProperty("type", out var typeSection))
        {
            if (typeSection.TryGetProperty("families", out var families))
            {
                if (families.TryGetProperty("ui", out var uiFam) && uiFam.GetString() is { } uiRaw)
                {
                    themeRoot["Swiss.FontFamily.Ui"] = new FontFamily(CleanFontFamilyList(uiRaw));
                }

                if (families.TryGetProperty("mono", out var monoFam) && monoFam.GetString() is { } monoRaw)
                {
                    themeRoot["Swiss.FontFamily.Mono"] = new FontFamily(CleanFontFamilyList(monoRaw));
                }
            }

            if (typeSection.TryGetProperty("groups", out var groups) && groups.ValueKind == JsonValueKind.Array)
            {
                foreach (var group in groups.EnumerateArray())
                {
                    if (!group.TryGetProperty("styles", out var styles) || styles.ValueKind != JsonValueKind.Array)
                    {
                        continue;
                    }

                    foreach (var style in styles.EnumerateArray())
                    {
                        var styleName = style.GetProperty("name").GetString();
                        if (string.IsNullOrWhiteSpace(styleName))
                        {
                            continue;
                        }

                        var pascal = ToPascalCase(styleName);
                        if (style.TryGetProperty("fontSize", out var fs) && TryParsePx(fs.GetString(), out var fontSize))
                        {
                            themeRoot[$"Swiss.FontSize.{pascal}"] = fontSize;
                        }

                        if (style.TryGetProperty("lineHeight", out var lh) && TryParsePx(lh.GetString(), out var lineHeight))
                        {
                            themeRoot[$"Swiss.LineHeight.{pascal}"] = lineHeight;
                        }

                        if (style.TryGetProperty("fontWeight", out var fw) && fw.TryGetInt32(out var weight))
                        {
                            themeRoot[$"Swiss.FontWeight.{pascal}"] = (FontWeight)weight;
                        }
                    }
                }
            }
        }

        // 4. Отступы (spacing.tokens).
        if (root.TryGetProperty("spacing", out var spacingSection)
            && spacingSection.TryGetProperty("tokens", out var spacingTokens)
            && spacingTokens.ValueKind == JsonValueKind.Array)
        {
            foreach (var token in spacingTokens.EnumerateArray())
            {
                var name = token.GetProperty("name").GetString();
                if (!string.IsNullOrWhiteSpace(name) && TryParsePx(token.GetProperty("value").GetString(), out var px))
                {
                    themeRoot[$"Swiss.Space.{ToPascalCase(name)}"] = px;
                }
            }
        }

        // 5. Размеры контролов (size.tokens).
        if (root.TryGetProperty("size", out var sizeSection)
            && sizeSection.TryGetProperty("tokens", out var sizeTokens)
            && sizeTokens.ValueKind == JsonValueKind.Array)
        {
            foreach (var token in sizeTokens.EnumerateArray())
            {
                var name = token.GetProperty("name").GetString();
                if (!string.IsNullOrWhiteSpace(name) && TryParsePx(token.GetProperty("value").GetString(), out var px))
                {
                    themeRoot[$"Swiss.Size.{ToPascalCase(name)}"] = px;
                }
            }
        }

        // 6. Радиусы (radius.tokens).
        if (root.TryGetProperty("radius", out var radiusSection)
            && radiusSection.TryGetProperty("tokens", out var radiusTokens)
            && radiusTokens.ValueKind == JsonValueKind.Array)
        {
            foreach (var token in radiusTokens.EnumerateArray())
            {
                var name = token.GetProperty("name").GetString();
                if (!string.IsNullOrWhiteSpace(name) && TryParsePx(token.GetProperty("value").GetString(), out var px))
                {
                    themeRoot[$"Swiss.Radius.{ToPascalCase(name)}"] = new CornerRadius(px);
                }
            }
        }

        // 7. Геометрия макета и компонентов (preview.layout и preview.components).
        if (root.TryGetProperty("preview", out var preview))
        {
            if (preview.TryGetProperty("layout", out var layout) && layout.ValueKind == JsonValueKind.Object)
            {
                foreach (var prop in layout.EnumerateObject())
                {
                    if (prop.Value.TryGetDouble(out var number))
                    {
                        themeRoot[$"Swiss.Layout.{ToPascalCase(prop.Name)}"] = number;
                    }
                }
            }

            if (preview.TryGetProperty("components", out var components) && components.ValueKind == JsonValueKind.Object)
            {
                if (components.TryGetProperty("input", out var input))
                {
                    if (input.TryGetProperty("padding", out var pad) && pad.ValueKind == JsonValueKind.Array && pad.GetArrayLength() == 2)
                    {
                        themeRoot["Swiss.InputPadding"] = new Thickness(pad[0].GetDouble(), pad[1].GetDouble());
                    }

                    if (input.TryGetProperty("focusWidth", out var fw) && fw.TryGetDouble(out var focusWidth))
                    {
                        themeRoot["Swiss.FocusThickness"] = new Thickness(focusWidth);
                    }
                }

                if (components.TryGetProperty("tooltip", out var tooltip)
                    && tooltip.TryGetProperty("padding", out var tipPad)
                    && tipPad.ValueKind == JsonValueKind.Array
                    && tipPad.GetArrayLength() == 2)
                {
                    themeRoot["Swiss.TooltipPadding"] = new Thickness(tipPad[0].GetDouble(), tipPad[1].GetDouble());
                }

                if (components.TryGetProperty("selection", out var selection))
                {
                    if (selection.TryGetProperty("indicator", out var ind) && ind.TryGetDouble(out var indSize))
                    {
                        themeRoot["Swiss.Selection.IndicatorSize"] = indSize;
                    }

                    if (selection.TryGetProperty("gap", out var gap) && gap.TryGetDouble(out var gapSize))
                    {
                        themeRoot["Swiss.Selection.Gap"] = gapSize;
                    }
                }

                if (components.TryGetProperty("fileRow", out var fileRow)
                    && fileRow.TryGetProperty("focusWidth", out var rowFocus)
                    && rowFocus.TryGetDouble(out var rowFocusWidth))
                {
                    themeRoot["Swiss.RowFocusThickness"] = new Thickness(rowFocusWidth, 0, 0, 0);
                }

                if (components.TryGetProperty("scrollBar", out var sb)
                    && sb.TryGetProperty("width", out var sbWidth)
                    && sbWidth.TryGetDouble(out var scrollWidth))
                {
                    themeRoot["Swiss.ScrollBarWidth"] = scrollWidth;
                }
            }
        }

        // Гарантированные значения по умолчанию для геометрии, если их нет в JSON.
        themeRoot.TryAdd("Swiss.InputPadding", new Thickness(8, 4));
        themeRoot.TryAdd("Swiss.TooltipPadding", new Thickness(8, 4));
        themeRoot.TryAdd("Swiss.FocusThickness", new Thickness(2));
        themeRoot.TryAdd("Swiss.RowFocusThickness", new Thickness(3, 0, 0, 0));
        themeRoot.TryAdd("Swiss.ScrollBarWidth", 4.0);
        themeRoot.TryAdd("Swiss.PanePadding", new Thickness(12));

        app.Resources.MergedDictionaries.Add(themeRoot);
    }

    /// <summary>Переключает режим темы приложения (Светлая, Тёмная или Как в системе).</summary>
    public static void SetThemeMode(Application? app, ThemeMode mode)
    {
        if (app is null)
        {
            return;
        }

        app.RequestedThemeVariant = mode switch
        {
            ThemeMode.Light => ThemeVariant.Light,
            ThemeMode.Dark => ThemeVariant.Dark,
            _ => ThemeVariant.Default,
        };
    }

    /// <summary>Возвращает русское название режима темы.</summary>
    public static string FormatModeName(ThemeMode mode) => mode switch
    {
        ThemeMode.Light => "Светлая",
        ThemeMode.Dark => "Тёмная",
        _ => "Как в системе",
    };

    private static void PopulatePaletteDictionary(ResourceDictionary target, Dictionary<string, Color> colors)
    {
        foreach (var (name, color) in colors)
        {
            var pascal = ToPascalCase(name);
            target[$"Swiss.Color.{pascal}"] = color;
            target[$"Swiss.{pascal}"] = new SolidColorBrush(color);
        }

        // Тень кнопок Swiss Blue из роли shadow (#AARRGGBB).
        if (colors.TryGetValue("shadow", out var shadowColor))
        {
            target["Swiss.ButtonShadow"] = new BoxShadows(new BoxShadow
            {
                OffsetX = 0,
                OffsetY = 1,
                Blur = 2,
                Spread = 0,
                Color = shadowColor,
            });
            target["Swiss.PopupShadow"] = new BoxShadows(new BoxShadow
            {
                OffsetX = 0,
                OffsetY = 4,
                Blur = 14,
                Spread = 0,
                Color = shadowColor,
            });
        }

        // Сопоставление ролей Swiss Blue со стандартными ресурсами FluentTheme, чтобы базовые контролы
        // (TextBox, ComboBox, CheckBox, ListBox, ScrollViewer, TabControl, ToolTip) наследовали палитру автоматически.
        void MapBrush(string fluentKey, string role)
        {
            if (colors.TryGetValue(role, out var c))
            {
                target[fluentKey] = new SolidColorBrush(c);
            }
        }

        void MapColor(string fluentKey, string role)
        {
            if (colors.TryGetValue(role, out var c))
            {
                target[fluentKey] = c;
            }
        }

        MapColor("SystemAccentColor", "accent");
        MapBrush("SystemControlForegroundBaseHighBrush", "ink");
        MapBrush("SystemControlForegroundBaseMediumBrush", "ink-muted");
        MapBrush("SystemControlForegroundBaseMediumLowBrush", "ink-disabled");
        MapBrush("SystemControlBackgroundAltHighBrush", "surface");
        MapBrush("SystemControlBackgroundChromeMediumLowBrush", "bar");
        MapBrush("SystemControlBackgroundBaseLowBrush", "surface-raised");
        MapBrush("SystemControlHighlightAccentBrush", "accent");
        MapBrush("SystemControlHighlightListAccentLowBrush", "cursor");
        MapBrush("SystemControlHighlightListAccentMediumBrush", "cursor");
        MapBrush("SystemControlHighlightListLowBrush", "bar-hover");
        MapBrush("SystemControlHighlightListMediumBrush", "bar-pressed");

        // Ресурсы TextBox, ComboBox, CheckBox, ScrollBar, ToolTip в FluentTheme.
        MapBrush("TextControlBackground", "field");
        MapBrush("TextControlBackgroundPointerOver", "field");
        MapBrush("TextControlBackgroundFocused", "field");
        MapBrush("TextControlBackgroundDisabled", "surface-raised");
        MapBrush("TextControlBorderBrush", "edge");
        MapBrush("TextControlBorderBrushPointerOver", "link");
        MapBrush("TextControlBorderBrushFocused", "focus");
        MapBrush("TextControlForeground", "ink");
        MapBrush("TextControlForegroundPointerOver", "ink");
        MapBrush("TextControlForegroundFocused", "ink");
        MapBrush("TextControlForegroundDisabled", "ink-disabled");
        MapBrush("TextControlPlaceholderForeground", "ink-muted");
        MapBrush("TextControlPlaceholderForegroundPointerOver", "ink-muted");
        MapBrush("TextControlPlaceholderForegroundFocused", "ink-muted");
        MapBrush("TextControlSelectionHighlightColor", "focus");

        MapBrush("ComboBoxBackground", "field");
        MapBrush("ComboBoxBackgroundPointerOver", "bar-hover");
        MapBrush("ComboBoxBackgroundPressed", "bar-pressed");
        MapBrush("ComboBoxBorderBrush", "edge");
        MapBrush("ComboBoxBorderBrushPointerOver", "link");
        MapBrush("ComboBoxDropDownBackground", "surface");
        MapBrush("ComboBoxDropDownBorderBrush", "line");

        MapBrush("CheckBoxCheckBackgroundFillUnchecked", "field");
        MapBrush("CheckBoxCheckBackgroundFillUncheckedPointerOver", "bar-hover");
        MapBrush("CheckBoxCheckBackgroundStrokeUnchecked", "edge");
        MapBrush("CheckBoxCheckBackgroundFillChecked", "focus");
        MapBrush("CheckBoxCheckBackgroundFillCheckedPointerOver", "accent");
        MapBrush("CheckBoxCheckBackgroundStrokeChecked", "focus");
        MapBrush("CheckBoxCheckGlyphForegroundChecked", "on-focus");

        MapBrush("ToolTipBackground", "surface-raised");
        MapBrush("ToolTipForeground", "ink");
        MapBrush("ToolTipBorderBrush", "edge");

        target["ExpanderHeaderBackground"] = Brushes.Transparent;
        target["ExpanderHeaderBackgroundPointerOver"] = Brushes.Transparent;
        target["ExpanderHeaderBackgroundPressed"] = Brushes.Transparent;
        target["ExpanderContentBackground"] = Brushes.Transparent;
        target["ExpanderHeaderBorderBrush"] = Brushes.Transparent;
        target["ExpanderContentBorderBrush"] = Brushes.Transparent;
    }

    private static bool TryParseColor(string? value, out Color color)
    {
        if (!string.IsNullOrWhiteSpace(value) && Color.TryParse(value.Trim(), out color))
        {
            return true;
        }

        color = default;
        return false;
    }

    private static bool TryParsePx(string? value, out double pixels)
    {
        pixels = 0;
        if (string.IsNullOrWhiteSpace(value))
        {
            return false;
        }

        var trimmed = value.Trim();
        if (trimmed.EndsWith("px", StringComparison.OrdinalIgnoreCase))
        {
            trimmed = trimmed[..^2].Trim();
        }

        return double.TryParse(trimmed, NumberStyles.Float, CultureInfo.InvariantCulture, out pixels);
    }

    private static string CleanFontFamilyList(string raw)
    {
        var parts = raw.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(p => p.Trim('"', '\''))
            .Where(p => !string.Equals(p, "system-ui", StringComparison.OrdinalIgnoreCase)
                        && !string.Equals(p, "sans-serif", StringComparison.OrdinalIgnoreCase)
                        && !string.Equals(p, "monospace", StringComparison.OrdinalIgnoreCase))
            .ToList();
        return parts.Count > 0 ? string.Join(", ", parts) : "Inter, Segoe UI";
    }

    private static string ToPascalCase(string kebabOrCamel)
    {
        var parts = kebabOrCamel.Split(['-', '_', ' '], StringSplitOptions.RemoveEmptyEntries);
        return string.Concat(parts.Select(p => char.ToUpperInvariant(p[0]) + p[1..]));
    }
}
