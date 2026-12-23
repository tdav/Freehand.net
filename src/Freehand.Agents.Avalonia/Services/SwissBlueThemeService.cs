using System.Reflection;
using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Styling;

namespace Freehand.Agents.Avalonia.Services;

/// <summary>Оформление приложения.</summary>
public enum ThemeMode
{
    /// <summary>Следовать системной теме ОС.</summary>
    System,

    /// <summary>Светлая палитра.</summary>
    Light,

    /// <summary>Тёмная палитра.</summary>
    Dark,
}

/// <summary>Загружает токены Swiss Editorial из корневого design.json в ресурсы Avalonia.</summary>
public sealed class SwissBlueThemeService
{
    /// <summary>Логическое имя встроенного ресурса <c>design.json</c>.</summary>
    public const string ResourceName = "Freehand.Agents.Avalonia.design.json";

    /// <summary>Имя загруженной дизайн-системы.</summary>
    public string ThemeName { get; private set; } = string.Empty;

    /// <summary>Количество цветовых ролей без совместимых имён старых представлений.</summary>
    public int LoadedColorRoleCount { get; private set; }

    /// <summary>Создаёт общую шкалу размеров и две переключаемые палитры.</summary>
    public void ApplyTo(Application app)
    {
        using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream(ResourceName)
            ?? throw new InvalidOperationException($"Встроенный ресурс «{ResourceName}» не найден.");
        using var document = JsonDocument.Parse(stream);
        var root = document.RootElement;

        this.ThemeName = root.GetProperty("$extensions").GetProperty("swiss-editorial").GetProperty("name").GetString()
            ?? throw new JsonException("Не задано имя дизайн-системы.");

        var resources = new ResourceDictionary();
        AddTypography(resources, root);
        AddDimensions(resources, root);

        // В color-dark перечислены только отличия от светлой темы.
        var colors = Tokens(root, "color").ToDictionary(p => p.Name, p => p.Value.GetProperty("$value"));
        this.LoadedColorRoleCount = colors.Count;
        resources.ThemeDictionaries[ThemeVariant.Light] = CreatePalette(colors, Tokens(root, "shadow"));
        foreach (var token in Tokens(root, "color-dark"))
        {
            colors[token.Name] = token.Value.GetProperty("$value");
        }

        resources.ThemeDictionaries[ThemeVariant.Dark] = CreatePalette(colors, Tokens(root, "shadow-dark"));
        app.Resources.MergedDictionaries.Add(resources);
    }

    /// <summary>Переключает режим темы приложения.</summary>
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

    private static IEnumerable<JsonProperty> Tokens(JsonElement root, string section) =>
        root.GetProperty(section).EnumerateObject().Where(p => !p.Name.StartsWith('$'));

    private static string Pascal(string name) =>
        string.Concat(name.Split('-').Select(part => char.ToUpperInvariant(part[0]) + part[1..]));

    private static double Pixels(JsonElement value) =>
        value.GetProperty("unit").GetString() == "px"
            ? value.GetProperty("value").GetDouble()
            : throw new JsonException($"Ожидался размер в пикселях: {value}.");

    private static void AddTypography(ResourceDictionary target, JsonElement root)
    {
        var family = root.GetProperty("fontFamily").GetProperty("sans").GetProperty("$value")[0].GetString();
        var ui = new FontFamily($"avares://freehand-desktop/Assets/Fonts/{family}#{family}");
        target["Swiss.FontFamily.Ui"] = ui;
        target["ContentControlThemeFontFamily"] = ui;
        target["Swiss.FontFamily.Mono"] = new FontFamily("Consolas, Menlo, DejaVu Sans Mono");

        foreach (var token in Tokens(root, "typography"))
        {
            var name = Pascal(token.Name);
            var value = token.Value.GetProperty("$value");
            var size = Pixels(value.GetProperty("fontSize"));
            target[$"Swiss.FontSize.{name}"] = size;
            target[$"Swiss.FontWeight.{name}"] = (FontWeight)value.GetProperty("fontWeight").GetInt32();
            target[$"Swiss.LetterSpacing.{name}"] = Pixels(value.GetProperty("letterSpacing"));
            // В DTCG межстрочный интервал задан множителем с четырьмя знаками после запятой.
            target[$"Swiss.LineHeight.{name}"] = Math.Round(size * value.GetProperty("lineHeight").GetDouble(), 2);
        }

        target["Swiss.FontSize.DialogText"] = target["Swiss.FontSize.BodySm"];
        target["Swiss.LineHeight.DialogText"] = target["Swiss.LineHeight.BodySm"];
        target["Swiss.FontSize.Code"] = target["Swiss.FontSize.BodySm"];
    }

    private static void AddDimensions(ResourceDictionary target, JsonElement root)
    {
        foreach (var token in Tokens(root, "size"))
        {
            target[$"Swiss.Size.{Pascal(token.Name)}"] = Pixels(token.Value.GetProperty("$value"));
        }

        foreach (var token in Tokens(root, "spacing"))
        {
            target[$"Swiss.Space.{Pascal(token.Name)}"] = Pixels(token.Value.GetProperty("$value"));
        }

        foreach (var token in Tokens(root, "radius"))
        {
            var name = Pascal(token.Name["radius-".Length..]);
            target[$"Swiss.Radius.{name}"] = new CornerRadius(Pixels(token.Value.GetProperty("$value")));
        }

        foreach (var token in Tokens(root, "borderWidth"))
        {
            target[$"Swiss.{Pascal(token.Name)}"] = new Thickness(Pixels(token.Value.GetProperty("$value")));
        }

        foreach (var token in Tokens(root, "duration"))
        {
            var value = token.Value.GetProperty("$value");
            target[$"Swiss.Duration.{Pascal(token.Name)}"] = TimeSpan.FromMilliseconds(value.GetProperty("value").GetDouble());
        }

        target["Swiss.Size.ControlHeight"] = target["Swiss.Size.ControlMd"];
        target["Swiss.Size.RowHeight"] = target["Swiss.Size.NavItem"];
        target["Swiss.Radius.RadiusControl"] = target["Swiss.Radius.Md"];
        target["Swiss.Radius.RadiusButton"] = target["Swiss.Radius.Md"];
    }

    private static Color ColorValue(JsonElement value)
    {
        var color = Color.Parse(value.GetProperty("hex").GetString()!);
        if (!value.TryGetProperty("alpha", out var alpha))
        {
            return color;
        }

        return Color.FromArgb(checked((byte)Math.Round(alpha.GetDouble() * 255)), color.R, color.G, color.B);
    }

    private static Color ResolveColor(IReadOnlyDictionary<string, JsonElement> colors, JsonElement value)
    {
        // Ссылки вида {color.neutral-0} разрешаем после наложения текущей палитры.
        for (int depth = 0; value.ValueKind == JsonValueKind.String; depth++)
        {
            string name = value.GetString()!;
            if (depth >= colors.Count || !name.StartsWith("{color.", StringComparison.Ordinal)
                || !name.EndsWith('}') || !colors.TryGetValue(name[7..^1], out value))
            {
                throw new JsonException($"Некорректная ссылка на цвет: {name}.");
            }
        }

        return ColorValue(value);
    }

    private static BoxShadow ReadShadow(JsonElement value) => new()
    {
        OffsetX = Pixels(value.GetProperty("offsetX")),
        OffsetY = Pixels(value.GetProperty("offsetY")),
        Blur = Pixels(value.GetProperty("blur")),
        Spread = Pixels(value.GetProperty("spread")),
        Color = ColorValue(value.GetProperty("color")),
    };

    private static ResourceDictionary CreatePalette(
        IReadOnlyDictionary<string, JsonElement> colors,
        IEnumerable<JsonProperty> shadows)
    {
        var target = new ResourceDictionary();
        foreach (var (key, token) in colors)
        {
            var name = Pascal(key);
            var color = ResolveColor(colors, token);
            var brush = new SolidColorBrush(color);
            target[$"Swiss.Color.{name}"] = color;
            target[$"Swiss.Brush.{name}"] = brush;
            target[$"Swiss.{name}"] = brush;
        }

        foreach (var token in shadows)
        {
            var value = token.Value.GetProperty("$value");
            target[$"Swiss.Shadow.{Pascal(token.Name)}"] = value.ValueKind == JsonValueKind.Array
                ? new BoxShadows(ReadShadow(value[0]), value.EnumerateArray().Skip(1).Select(ReadShadow).ToArray())
                : new BoxShadows(ReadShadow(value));
        }

        // Семантические имена для существующих представлений чата, редакторов и диалогов.
        void Alias(string alias, string role)
        {
            target[$"Swiss.Color.{alias}"] = target[$"Swiss.Color.{role}"];
            target[$"Swiss.Brush.{alias}"] = target[$"Swiss.Brush.{role}"];
            target[$"Swiss.{alias}"] = target[$"Swiss.{role}"];
        }

        Alias("Workspace", "Canvas");
        Alias("Bar", "Surface");
        Alias("BarHover", "Primary100");
        Alias("BarPressed", "Primary100");
        Alias("Button", "Surface");
        Alias("Path", "Surface");
        Alias("OnPath", "Ink");
        Alias("Field", "Surface");
        Alias("Line", "Border");
        Alias("Edge", "BorderControl");
        Alias("InkDisabled", "Neutral500");
        Alias("Cursor", "Primary100");
        Alias("Accent", "Primary500");
        Alias("OnAccent", "OnPrimary");
        Alias("Focus", "Primary500");
        Alias("OnFocus", "OnPrimary");
        Alias("Link", "Primary500");
        Alias("Folder", "Primary500");
        Alias("Syntax", "Primary700");
        Alias("Marked", "Primary700");
        Alias("MarkedBg", "Primary100");
        Alias("Code", "Ink");
        Alias("Hidden", "InkMuted");
        Alias("Track", "SurfaceSunken");
        Alias("Keycap", "SurfaceSunken");
        Alias("Success", "Success700");
        Alias("Warning", "Warning900");
        Alias("Danger", "Danger700");

        AddFluentColors(target);
        return target;
    }

    private static void AddFluentColors(ResourceDictionary target)
    {
        void Map(string role, params string[] keys)
        {
            foreach (var key in keys)
            {
                target[key] = target[$"Swiss.{role}"];
            }
        }

        target["SystemAccentColor"] = target["Swiss.Color.Primary500"];
        Map("Ink", "SystemControlForegroundBaseHighBrush", "TextControlForeground",
            "TextControlForegroundPointerOver", "TextControlForegroundFocused", "ComboBoxForeground");
        Map("InkMuted", "SystemControlForegroundBaseMediumBrush", "TextControlPlaceholderForeground",
            "TextControlPlaceholderForegroundPointerOver", "TextControlPlaceholderForegroundFocused");
        Map("Neutral500", "SystemControlForegroundBaseMediumLowBrush", "TextControlForegroundDisabled");
        Map("Surface", "SystemControlBackgroundAltHighBrush", "SystemControlBackgroundChromeMediumLowBrush",
            "TextControlBackground", "TextControlBackgroundPointerOver", "TextControlBackgroundFocused",
            "ComboBoxBackground", "CheckBoxCheckBackgroundFillUnchecked");
        Map("SurfaceSunken", "SystemControlBackgroundBaseLowBrush", "TextControlBackgroundDisabled");
        Map("SurfaceRaised", "ComboBoxDropDownBackground");
        Map("Border", "ComboBoxDropDownBorderBrush");
        Map("BorderControl", "TextControlBorderBrush", "ComboBoxBorderBrush", "CheckBoxCheckBackgroundStrokeUnchecked");
        Map("Primary100", "SystemControlHighlightListAccentLowBrush", "SystemControlHighlightListAccentMediumBrush",
            "SystemControlHighlightListLowBrush", "SystemControlHighlightListMediumBrush", "ComboBoxBackgroundPointerOver",
            "ComboBoxBackgroundPressed", "CheckBoxCheckBackgroundFillUncheckedPointerOver");
        Map("Primary500", "SystemControlHighlightAccentBrush", "TextControlBorderBrushPointerOver",
            "TextControlBorderBrushFocused", "TextControlSelectionHighlightColor", "ComboBoxBorderBrushPointerOver",
            "CheckBoxCheckBackgroundFillChecked", "CheckBoxCheckBackgroundStrokeChecked");
        Map("Primary600", "CheckBoxCheckBackgroundFillCheckedPointerOver");
        Map("OnPrimary", "CheckBoxCheckGlyphForegroundChecked");
        Map("Inverse", "ToolTipBackground", "ToolTipBorderBrush");
        Map("OnInverse", "ToolTipForeground");

        target["ExpanderHeaderBackground"] = Brushes.Transparent;
        target["ExpanderHeaderBackgroundPointerOver"] = Brushes.Transparent;
        target["ExpanderHeaderBackgroundPressed"] = Brushes.Transparent;
        target["ExpanderContentBackground"] = Brushes.Transparent;
        target["ExpanderHeaderBorderBrush"] = Brushes.Transparent;
        target["ExpanderContentBorderBrush"] = Brushes.Transparent;
    }
}
