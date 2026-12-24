using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform.Storage;
using Avalonia.Styling;
using Freehand.Agents.Avalonia.Services;
using Meziantou.Framework.Language;
using Meziantou.Framework.Markdown;

namespace Freehand.Agents.Avalonia.Controls;

/// <summary>
/// Контрол отображения Markdown-ответов агента на базе <c>Meziantou.Framework.Markdown</c>,
/// с рендерингом диаграмм Mermaid и Graphviz (<c>Meziantou.Framework.Mermaid</c>,
/// <c>Meziantou.Framework.Graphviz</c>, <c>Meziantou.Framework.Imaging.VectorGraphics</c>)
/// и подсветкой синтаксиса блоков кода (<c>Meziantou.Framework.SyntaxHighlighting</c>).
/// </summary>
public sealed class MarkdownMessageView : UserControl
{
    /// <summary>Свойство привязки исходного текста Markdown.</summary>
    public static readonly StyledProperty<string> MarkdownProperty =
        AvaloniaProperty.Register<MarkdownMessageView, string>(nameof(Markdown), string.Empty);

    private readonly StackPanel rootPanel;
    private readonly List<Bitmap> ownedBitmaps = [];

    /// <summary>Создаёт контрол отображения Markdown-сообщения.</summary>
    public MarkdownMessageView()
    {
        this.rootPanel = new StackPanel
        {
            Spacing = 8,
            HorizontalAlignment = HorizontalAlignment.Stretch,
        };
        this.Content = this.rootPanel;
    }

    /// <summary>Исходный Markdown-текст ответа ассистента.</summary>
    public string Markdown
    {
        get => this.GetValue(MarkdownProperty);
        set => this.SetValue(MarkdownProperty, value);
    }

    /// <summary>Количество успешно отрисованных растровых диаграмм в текущем сообщении.</summary>
    public int RenderedDiagramCount => this.ownedBitmaps.Count;

    /// <inheritdoc/>
    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == MarkdownProperty)
        {
            this.RebuildContent();
        }
    }

    /// <inheritdoc/>
    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        this.ActualThemeVariantChanged += this.OnThemeVariantChanged;
        this.RebuildContent();
    }

    /// <inheritdoc/>
    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        this.ActualThemeVariantChanged -= this.OnThemeVariantChanged;
        this.DisposeBitmaps();
        base.OnDetachedFromVisualTree(e);
    }

    private void OnThemeVariantChanged(object? sender, EventArgs e)
    {
        this.RebuildContent();
    }

    private void DisposeBitmaps()
    {
        foreach (var bitmap in this.ownedBitmaps)
        {
            bitmap.Dispose();
        }

        this.ownedBitmaps.Clear();
    }

    private void RebuildContent()
    {
        this.DisposeBitmaps();
        this.rootPanel.Children.Clear();

        var text = this.Markdown;
        if (string.IsNullOrEmpty(text))
        {
            return;
        }

        var isDark = this.ActualThemeVariant == ThemeVariant.Dark;
        try
        {
            var tree = MarkdownSyntaxTree.ParseText(text, MarkdownParseOptions.GitHubFlavored);
            var root = tree.GetRoot();
            this.AppendBlocks(this.rootPanel.Children, root.Blocks, isDark);
        }
        catch
        {
            // При непредвиденной ошибке парсера выводим исходный текст целиком.
            var fallback = new SelectableTextBlock
            {
                Text = text,
                TextWrapping = TextWrapping.Wrap,
            };
            fallback[!TextBlock.ForegroundProperty] = this.GetResourceObservable("Swiss.Ink").ToBinding();
            this.rootPanel.Children.Add(fallback);
        }
    }

    private void AppendBlocks(IList<Control> target, IEnumerable<MarkdownBlockSyntax> blocks, bool isDark)
    {
        foreach (var block in blocks)
        {
            var control = this.BuildBlock(block, isDark);
            if (control is not null)
            {
                target.Add(control);
            }
        }
    }

    private Control? BuildBlock(MarkdownBlockSyntax block, bool isDark)
    {
        switch (block)
        {
            case MarkdownHeadingSyntax heading:
                return this.BuildHeading(heading, isDark);

            case MarkdownParagraphSyntax paragraph:
                return this.BuildParagraph(paragraph.Inlines, isDark);

            case MarkdownCodeBlockSyntax codeBlock:
                return this.BuildCodeOrDiagramBlock(codeBlock, isDark);

            case MarkdownListSyntax list:
                return this.BuildList(list, isDark);

            case MarkdownTableSyntax table:
                return this.BuildTable(table, isDark);

            case MarkdownAlertSyntax alert:
                return this.BuildAlert(alert, isDark);

            case MarkdownBlockQuoteSyntax quote:
                return this.BuildBlockQuote(quote, isDark);

            case MarkdownThematicBreakSyntax:
                return this.BuildThematicBreak();

            case MarkdownHtmlBlockSyntax htmlBlock:
                return this.BuildPlainCodeFallback(htmlBlock.GetPlainText());

            default:
                var plain = block.GetPlainText().Trim();
                if (plain.Length == 0)
                {
                    return null;
                }

                return this.BuildPlainTextBlock(plain);
        }
    }

    private Control BuildHeading(MarkdownHeadingSyntax heading, bool isDark)
    {
        var textBlock = this.CreateTextBlock();
        textBlock.FontWeight = FontWeight.SemiBold;
        textBlock.FontSize = heading.Level switch
        {
            1 => 20,
            2 => 17,
            3 => 15.5,
            4 => 14.5,
            _ => 14,
        };
        // Высота строки основного текста обрезает нижнюю часть крупных заголовков.
        textBlock.LineHeight = Math.Ceiling(textBlock.FontSize * 1.45);
        textBlock.Margin = new Thickness(0, heading.Level <= 2 ? 6 : 4, 0, 2);
        var pathSpans = new List<LocalPathSpan>();
        var plainText = new System.Text.StringBuilder();
        this.AppendInlines(textBlock.Inlines!, heading.Inlines, isDark, isBold: true, isItalic: false, isStrike: false, pathSpans, plainText);
        LocalFilePathService.UpdatePathContext(textBlock, pathSpans, plainText.ToString());
        return textBlock;
    }

    private Control BuildParagraph(IEnumerable<SyntaxNodeOrToken> inlines, bool isDark)
    {
        var textBlock = this.CreateTextBlock();
        var pathSpans = new List<LocalPathSpan>();
        var plainText = new System.Text.StringBuilder();
        this.AppendInlines(textBlock.Inlines!, inlines, isDark, isBold: false, isItalic: false, isStrike: false, pathSpans, plainText);
        LocalFilePathService.UpdatePathContext(textBlock, pathSpans, plainText.ToString());
        return textBlock;
    }

    private Control BuildList(MarkdownListSyntax list, bool isDark)
    {
        var panel = new StackPanel
        {
            Spacing = list.IsTight ? 3 : 6,
            Margin = new Thickness(4, 0, 0, 0),
        };

        var index = list.StartNumber > 0 ? list.StartNumber : 1;
        foreach (var item in list.Items)
        {
            var row = new Grid
            {
                ColumnDefinitions = new ColumnDefinitions("Auto,*"),
                ColumnSpacing = 8,
            };

            string marker;
            if (item.IsTask)
            {
                marker = item.IsChecked ? "☑" : "☐";
            }
            else if (list.IsOrdered)
            {
                marker = $"{index}.";
            }
            else
            {
                marker = "•";
            }

            index++;

            var markerBlock = new TextBlock
            {
                Text = marker,
                FontWeight = FontWeight.SemiBold,
                VerticalAlignment = VerticalAlignment.Top,
                MinWidth = list.IsOrdered ? 20 : 12,
            };
            markerBlock[!TextBlock.ForegroundProperty] = this.GetResourceObservable(
                item.IsTask && item.IsChecked ? "Swiss.Success" : "Swiss.Link").ToBinding();
            Grid.SetColumn(markerBlock, 0);
            row.Children.Add(markerBlock);

            var contentPanel = new StackPanel { Spacing = 4 };
            this.AppendBlocks(contentPanel.Children, item.Blocks, isDark);
            Grid.SetColumn(contentPanel, 1);
            row.Children.Add(contentPanel);

            panel.Children.Add(row);
        }

        return panel;
    }

    private Control BuildBlockQuote(MarkdownBlockQuoteSyntax quote, bool isDark)
    {
        var content = new StackPanel { Spacing = 6 };
        this.AppendBlocks(content.Children, quote.Blocks, isDark);

        var border = new Border
        {
            BorderThickness = new Thickness(3, 1, 1, 1),
            CornerRadius = new CornerRadius(4),
            Padding = new Thickness(10, 6),
            Child = content,
        };
        border[!Border.BackgroundProperty] = this.GetResourceObservable("Swiss.SurfaceRaised").ToBinding();
        border[!Border.BorderBrushProperty] = this.GetResourceObservable("Swiss.Focus").ToBinding();
        return border;
    }

    private Control BuildAlert(MarkdownAlertSyntax alert, bool isDark)
    {
        var accentKey = (alert.AlertKind ?? string.Empty).Trim().ToUpperInvariant() switch
        {
            "WARNING" => "Swiss.Warning",
            "CAUTION" => "Swiss.Danger",
            "TIP" => "Swiss.Success",
            "IMPORTANT" => "Swiss.Marked",
            _ => "Swiss.Focus",
        };

        var header = new TextBlock
        {
            Text = string.IsNullOrWhiteSpace(alert.AlertKind) ? "NOTE" : alert.AlertKind.ToUpperInvariant(),
            FontWeight = FontWeight.SemiBold,
            FontSize = 12,
        };
        header[!TextBlock.ForegroundProperty] = this.GetResourceObservable(accentKey).ToBinding();

        var content = new StackPanel { Spacing = 4 };
        content.Children.Add(header);
        this.AppendBlocks(content.Children, alert.Blocks, isDark);

        var border = new Border
        {
            BorderThickness = new Thickness(3, 1, 1, 1),
            CornerRadius = new CornerRadius(4),
            Padding = new Thickness(10, 8),
            Child = content,
        };
        border[!Border.BackgroundProperty] = this.GetResourceObservable("Swiss.SurfaceRaised").ToBinding();
        border[!Border.BorderBrushProperty] = this.GetResourceObservable(accentKey).ToBinding();
        return border;
    }

    private Control BuildTable(MarkdownTableSyntax table, bool isDark)
    {
        var rows = new List<MarkdownTableRowSyntax>();
        if (table.HeaderRow is not null)
        {
            rows.Add(table.HeaderRow);
        }

        foreach (var row in table.Rows)
        {
            if (!row.IsDelimiter)
            {
                rows.Add(row);
            }
        }

        if (rows.Count == 0)
        {
            return this.BuildPlainTextBlock(table.GetPlainText());
        }

        var rowCells = rows.Select(r => r.Cells.ToList()).ToList();
        var columnCount = rowCells.Max(cells => cells.Count);
        if (columnCount == 0)
        {
            return this.BuildPlainTextBlock(table.GetPlainText());
        }

        var grid = new Grid();
        for (var c = 0; c < columnCount; c++)
        {
            grid.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Auto));
        }

        for (var r = 0; r < rows.Count; r++)
        {
            grid.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
        }

        var alignments = table.Alignments.ToList();
        for (var r = 0; r < rows.Count; r++)
        {
            var row = rows[r];
            var cells = rowCells[r];
            var isHeader = row.IsHeader || (r == 0 && table.HeaderRow is not null);
            for (var c = 0; c < columnCount; c++)
            {
                var cellText = this.CreateTextBlock();
                if (isHeader)
                {
                    cellText.FontWeight = FontWeight.SemiBold;
                }

                if (c < alignments.Count)
                {
                    cellText.TextAlignment = alignments[c] switch
                    {
                        MarkdownTableAlignment.Center => TextAlignment.Center,
                        MarkdownTableAlignment.Right => TextAlignment.Right,
                        _ => TextAlignment.Left,
                    };
                }

                if (c < cells.Count)
                {
                    var cellSpans = new List<LocalPathSpan>();
                    var cellPlain = new System.Text.StringBuilder();
                    this.AppendInlines(cellText.Inlines!, cells[c].Inlines, isDark, isHeader, isItalic: false, isStrike: false, cellSpans, cellPlain);
                    LocalFilePathService.UpdatePathContext(cellText, cellSpans, cellPlain.ToString());
                }

                var cellBorder = new Border
                {
                    BorderThickness = new Thickness(c == 0 ? 0 : 1, r == 0 ? 0 : 1, 0, 0),
                    Padding = new Thickness(10, 6),
                    Child = cellText,
                };
                cellBorder[!Border.BorderBrushProperty] = this.GetResourceObservable("Swiss.Line").ToBinding();
                cellBorder[!Border.BackgroundProperty] = this.GetResourceObservable(
                    isHeader ? "Swiss.SurfaceRaised" : "Swiss.Surface").ToBinding();

                Grid.SetRow(cellBorder, r);
                Grid.SetColumn(cellBorder, c);
                grid.Children.Add(cellBorder);
            }
        }

        var outer = new Border
        {
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(4),
            Child = new ScrollViewer
            {
                HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
                VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
                Content = grid,
            },
        };
        outer[!Border.BorderBrushProperty] = this.GetResourceObservable("Swiss.Line").ToBinding();
        return outer;
    }

    private Control BuildThematicBreak()
    {
        var line = new Border
        {
            Height = 1,
            Margin = new Thickness(0, 4),
            HorizontalAlignment = HorizontalAlignment.Stretch,
        };
        line[!Border.BackgroundProperty] = this.GetResourceObservable("Swiss.Line").ToBinding();
        return line;
    }

    private Control BuildCodeOrDiagramBlock(MarkdownCodeBlockSyntax codeBlock, bool isDark)
    {
        var code = (codeBlock.Code ?? string.Empty).TrimEnd('\r', '\n');
        var language = codeBlock.Language?.Trim();

        if (DiagramRenderService.TryGetDiagramKind(language, out var diagramKind))
        {
            return this.BuildDiagramCard(code, diagramKind, language ?? "mermaid", isDark);
        }

        return this.BuildCodeCard(code, language, isDark);
    }

    private Control BuildDiagramCard(string code, DiagramSourceKind kind, string languageLabel, bool isDark)
    {
        var render = DiagramRenderService.Render(code, kind, isDark);
        var codeView = this.BuildHighlightedCodeSurface(code, languageLabel, isDark);

        Control visualBody;
        Button? toggleButton = null;
        Button? savePngButton = null;
        Button? saveSvgButton = null;

        if (render.Success && render.PngBytes is { Length: > 0 } pngBytes)
        {
            using var stream = new MemoryStream(pngBytes, writable: false);
            var bitmap = new Bitmap(stream);
            this.ownedBitmaps.Add(bitmap);

            var logicalWidth = Math.Max(120, render.PixelWidth / render.Scale);
            var logicalHeight = Math.Max(80, render.PixelHeight / render.Scale);

            var image = new Image
            {
                Source = bitmap,
                Width = logicalWidth,
                Height = logicalHeight,
                MaxWidth = 1400,
                Stretch = Stretch.Uniform,
                HorizontalAlignment = HorizontalAlignment.Left,
            };
            RenderOptions.SetBitmapInterpolationMode(image, BitmapInterpolationMode.HighQuality);

            var diagramScroll = new ScrollViewer
            {
                HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
                VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
                Padding = new Thickness(10),
                Content = image,
            };

            codeView.IsVisible = false;

            var bodyStack = new StackPanel();
            bodyStack.Children.Add(diagramScroll);
            bodyStack.Children.Add(codeView);
            visualBody = bodyStack;

            toggleButton = CreateActionButton("Код");
            toggleButton.Click += (_, _) =>
            {
                var showingCode = !codeView.IsVisible;
                codeView.IsVisible = showingCode;
                diagramScroll.IsVisible = !showingCode;
                toggleButton.Content = showingCode ? "Диаграмма" : "Код";
            };

            savePngButton = CreateActionButton("PNG");
            savePngButton.Click += async (_, _) => await this.SaveBytesAsync(pngBytes, "diagram.png", "PNG-изображение", ["*.png"]);

            if (!string.IsNullOrEmpty(render.Svg))
            {
                var svgContent = render.Svg;
                saveSvgButton = CreateActionButton("SVG");
                saveSvgButton.Click += async (_, _) => await this.SaveBytesAsync(
                    System.Text.Encoding.UTF8.GetBytes(svgContent),
                    "diagram.svg",
                    "SVG-графика",
                    ["*.svg"]);
            }
        }
        else
        {
            var errorBanner = new TextBlock
            {
                Text = render.ErrorMessage ?? "Не удалось построить диаграмму.",
                TextWrapping = TextWrapping.Wrap,
                FontSize = 12,
                Margin = new Thickness(10, 6, 10, 2),
            };
            errorBanner[!TextBlock.ForegroundProperty] = this.GetResourceObservable("Swiss.Warning").ToBinding();

            var fallbackStack = new StackPanel();
            fallbackStack.Children.Add(errorBanner);
            fallbackStack.Children.Add(codeView);
            visualBody = fallbackStack;
        }

        var copyButton = CreateActionButton("Копировать");
        copyButton.Click += async (_, _) => await this.CopyTextAsync(code, copyButton);

        var actions = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 6,
        };
        if (toggleButton is not null)
        {
            actions.Children.Add(toggleButton);
        }

        if (savePngButton is not null)
        {
            actions.Children.Add(savePngButton);
        }

        if (saveSvgButton is not null)
        {
            actions.Children.Add(saveSvgButton);
        }

        actions.Children.Add(copyButton);

        return this.WrapCard(render.DiagramLabel, actions, visualBody, isDiagram: true);
    }

    private Control BuildCodeCard(string code, string? language, bool isDark)
    {
        var label = string.IsNullOrWhiteSpace(language) ? "Код" : language;
        var copyButton = CreateActionButton("Копировать");
        copyButton.Click += async (_, _) => await this.CopyTextAsync(code, copyButton);

        var actions = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 6,
        };
        actions.Children.Add(copyButton);

        var body = this.BuildHighlightedCodeSurface(code, language, isDark);
        return this.WrapCard(label, actions, body, isDiagram: false);
    }

    private Control BuildHighlightedCodeSurface(string code, string? language, bool isDark)
    {
        var codeText = new SelectableTextBlock
        {
            TextWrapping = TextWrapping.NoWrap,
            Padding = new Thickness(10, 8),
        };
        codeText.Classes.Add("code");
        codeText[!TextBlock.ForegroundProperty] = this.GetResourceObservable("Swiss.Ink").ToBinding();

        var spans = CodeHighlightService.Tokenize(code, language);
        foreach (var span in spans)
        {
            var run = new Run(span.Text);
            var brush = CodeHighlightService.ResolveBrush(span.TokenClass, isDark);
            if (brush is not null)
            {
                run.Foreground = brush;
            }

            codeText.Inlines!.Add(run);
        }

        return new ScrollViewer
        {
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Content = codeText,
        };
    }

    private Control WrapCard(string headerTitle, Control actions, Control body, bool isDiagram)
    {
        var titleBlock = new TextBlock
        {
            Text = headerTitle,
            FontWeight = FontWeight.SemiBold,
            FontSize = 12,
            VerticalAlignment = VerticalAlignment.Center,
        };
        titleBlock[!TextBlock.ForegroundProperty] = this.GetResourceObservable(
            isDiagram ? "Swiss.Link" : "Swiss.InkMuted").ToBinding();

        var headerGrid = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("*,Auto"),
            ColumnSpacing = 8,
        };
        Grid.SetColumn(titleBlock, 0);
        Grid.SetColumn(actions, 1);
        headerGrid.Children.Add(titleBlock);
        headerGrid.Children.Add(actions);

        var headerBorder = new Border
        {
            BorderThickness = new Thickness(0, 0, 0, 1),
            Padding = new Thickness(10, 5),
            Child = headerGrid,
        };
        headerBorder[!Border.BackgroundProperty] = this.GetResourceObservable("Swiss.SurfaceRaised").ToBinding();
        headerBorder[!Border.BorderBrushProperty] = this.GetResourceObservable("Swiss.Line").ToBinding();

        var stack = new StackPanel();
        stack.Children.Add(headerBorder);
        stack.Children.Add(body);

        var card = new Border
        {
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(5),
            ClipToBounds = true,
            Child = stack,
        };
        card[!Border.BackgroundProperty] = this.GetResourceObservable(
            isDiagram ? "Swiss.Surface" : "Swiss.Field").ToBinding();
        card[!Border.BorderBrushProperty] = this.GetResourceObservable("Swiss.Line").ToBinding();
        return card;
    }

    private void AppendInlines(
        InlineCollection target,
        IEnumerable<SyntaxNodeOrToken> inlines,
        bool isDark,
        bool isBold,
        bool isItalic,
        bool isStrike,
        List<LocalPathSpan> pathSpans,
        System.Text.StringBuilder plainText)
    {
        var textBuffer = new System.Text.StringBuilder();

        void FlushTextBuffer()
        {
            if (textBuffer.Length == 0)
            {
                return;
            }

            this.AppendTextWithPaths(target, textBuffer.ToString(), isBold, isItalic, isStrike, pathSpans, plainText);
            textBuffer.Clear();
        }

        foreach (var item in inlines)
        {
            if (item.AsNode() is MarkdownSyntaxNode node)
            {
                FlushTextBuffer();
                this.AppendInlineNode(target, node, isDark, isBold, isItalic, isStrike, pathSpans, plainText);
            }
            else
            {
                var token = item.AsToken();
                var raw = token.ValueText ?? token.Text ?? string.Empty;
                if (raw.Length == 0)
                {
                    continue;
                }

                if (raw is "\r\n" or "\n" or "\r")
                {
                    FlushTextBuffer();
                    target.Add(new LineBreak());
                    plainText.Append('\n');
                }
                else
                {
                    textBuffer.Append(raw);
                }
            }
        }

        FlushTextBuffer();
    }

    private void AppendInlineNode(
        InlineCollection target,
        MarkdownSyntaxNode node,
        bool isDark,
        bool isBold,
        bool isItalic,
        bool isStrike,
        List<LocalPathSpan> pathSpans,
        System.Text.StringBuilder plainText)
    {
        switch (node)
        {
            case MarkdownEmphasisSyntax emphasis:
                this.AppendInlines(
                    target,
                    emphasis.Inlines,
                    isDark,
                    isBold || emphasis.IsStrong,
                    isItalic || !emphasis.IsStrong,
                    isStrike,
                    pathSpans,
                    plainText);
                break;

            case MarkdownStrikethroughSyntax strike:
                this.AppendInlines(target, strike.Inlines, isDark, isBold, isItalic, isStrike: true, pathSpans, plainText);
                break;

            case MarkdownCodeSpanSyntax codeSpan:
                if (LocalFilePathService.TryExtractFullPath(codeSpan.Code, out var codeFullPath))
                {
                    var run = LocalFilePathService.CreatePathRun(
                        this,
                        codeSpan.Code,
                        isCodeSpan: true,
                        isBold: isBold,
                        isItalic: isItalic,
                        isStrike: isStrike);
                    var startIndex = plainText.Length;
                    var text = run.Text ?? codeSpan.Code;
                    target.Add(run);
                    plainText.Append(text);
                    pathSpans.Add(new LocalPathSpan(startIndex, text.Length, codeFullPath));
                    break;
                }

                var codeText = $" {codeSpan.Code} ";
                var codeRun = new Run(codeText)
                {
                    FontWeight = isBold ? FontWeight.SemiBold : FontWeight.Normal,
                };
                codeRun[!Run.FontFamilyProperty] = this.GetResourceObservable("Swiss.FontFamily.Mono").ToBinding();
                codeRun[!Run.ForegroundProperty] = this.GetResourceObservable("Swiss.Code").ToBinding();
                codeRun[!Run.BackgroundProperty] = this.GetResourceObservable("Swiss.Field").ToBinding();
                target.Add(codeRun);
                plainText.Append(codeText);
                break;

            case MarkdownLinkSyntax link:
                var destination = link.Destination ?? link.Definition?.Destination;
                var linkText = link.GetPlainText();
                if (string.IsNullOrWhiteSpace(linkText))
                {
                    linkText = destination ?? string.Empty;
                }

                if (link.IsImage)
                {
                    var imgText = $"[Изображение: {linkText}]";
                    target.Add(this.CreateStyledRun(imgText, isBold, isItalic: true, isStrike));
                    plainText.Append(imgText);
                }
                else
                {
                    this.AppendLinkInline(target, linkText, destination, pathSpans, plainText);
                }

                break;

            case MarkdownAutolinkSyntax autolink:
                this.AppendLinkInline(target, autolink.Text ?? autolink.Destination ?? string.Empty, autolink.Destination, pathSpans, plainText);
                break;

            default:
                var fallback = node.GetPlainText();
                if (!string.IsNullOrEmpty(fallback))
                {
                    this.AppendTextWithPaths(target, fallback, isBold, isItalic, isStrike, pathSpans, plainText);
                }

                break;
        }
    }

    private void AppendTextWithPaths(
        InlineCollection target,
        string text,
        bool isBold,
        bool isItalic,
        bool isStrike,
        List<LocalPathSpan> pathSpans,
        System.Text.StringBuilder plainText)
    {
        foreach (var segment in LocalFilePathService.SplitTextWithFullPaths(text))
        {
            if (segment.FullPath is not null)
            {
                var startIndex = plainText.Length;
                target.Add(LocalFilePathService.CreatePathRun(
                    this,
                    segment.Text,
                    isCodeSpan: false,
                    isBold: isBold,
                    isItalic: isItalic,
                    isStrike: isStrike));
                plainText.Append(segment.Text);
                pathSpans.Add(new LocalPathSpan(startIndex, segment.Text.Length, segment.FullPath));
            }
            else
            {
                target.Add(this.CreateStyledRun(segment.Text, isBold, isItalic, isStrike));
                plainText.Append(segment.Text);
            }
        }
    }

    private void AppendLinkInline(
        InlineCollection target,
        string label,
        string? destination,
        List<LocalPathSpan> pathSpans,
        System.Text.StringBuilder plainText)
    {
        if (LocalFilePathService.TryExtractFullPath(destination, out var localFullPath))
        {
            var startIndex = plainText.Length;
            target.Add(LocalFilePathService.CreatePathRun(this, label));
            plainText.Append(label);
            pathSpans.Add(new LocalPathSpan(startIndex, label.Length, localFullPath, IsLink: true));
            return;
        }

        if (string.IsNullOrWhiteSpace(destination)
            || !Uri.TryCreate(destination, UriKind.Absolute, out var uri)
            || uri.Scheme is not ("http" or "https" or "mailto"))
        {
            var plainRun = new Run(label);
            plainRun[!Run.ForegroundProperty] = this.GetResourceObservable("Swiss.Link").ToBinding();
            target.Add(plainRun);
            plainText.Append(label);
            return;
        }

        var button = new Button
        {
            Content = label,
            Padding = new Thickness(0),
            MinHeight = 0,
            Background = Brushes.Transparent,
            BorderThickness = new Thickness(0),
            Cursor = new Cursor(StandardCursorType.Hand),
            VerticalAlignment = VerticalAlignment.Center,
        };
        button[!Button.ForegroundProperty] = this.GetResourceObservable("Swiss.Link").ToBinding();
        ToolTip.SetTip(button, uri.ToString());
        button.Click += (_, _) =>
        {
            try
            {
                Process.Start(new ProcessStartInfo(uri.ToString()) { UseShellExecute = true });
            }
            catch
            {
                // Не роняем GUI, если системный браузер недоступен.
            }
        };

        target.Add(new InlineUIContainer(button) { BaselineAlignment = BaselineAlignment.TextBottom });
        plainText.Append('\uFFFC');
    }

    private Run CreateStyledRun(string text, bool isBold, bool isItalic, bool isStrike)
    {
        var run = new Run(text)
        {
            FontWeight = isBold ? FontWeight.SemiBold : FontWeight.Normal,
            FontStyle = isItalic ? FontStyle.Italic : FontStyle.Normal,
        };
        if (isStrike)
        {
            run.TextDecorations = TextDecorations.Strikethrough;
        }

        return run;
    }

    private SelectableTextBlock CreateTextBlock()
    {
        var textBlock = new SelectableTextBlock
        {
            TextWrapping = TextWrapping.Wrap,
        };
        textBlock[!TextBlock.FontSizeProperty] = this.GetResourceObservable("Swiss.FontSize.DialogText").ToBinding();
        textBlock[!TextBlock.LineHeightProperty] = this.GetResourceObservable("Swiss.LineHeight.DialogText").ToBinding();
        textBlock[!TextBlock.ForegroundProperty] = this.GetResourceObservable("Swiss.Ink").ToBinding();
        return textBlock;
    }

    private Control BuildPlainTextBlock(string text)
    {
        var block = this.CreateTextBlock();
        block.Text = text;
        return block;
    }

    private Control BuildPlainCodeFallback(string text)
    {
        var block = new SelectableTextBlock
        {
            Text = text,
            TextWrapping = TextWrapping.Wrap,
        };
        block.Classes.Add("code");
        block[!TextBlock.ForegroundProperty] = this.GetResourceObservable("Swiss.InkMuted").ToBinding();
        return block;
    }

    private static Button CreateActionButton(string content) => new()
    {
        Content = content,
        MinHeight = 24,
        Padding = new Thickness(8, 2),
        FontSize = 11.5,
    };

    private async Task CopyTextAsync(string text, Button button)
    {
        var clipboard = TopLevel.GetTopLevel(this)?.Clipboard;
        if (clipboard is null)
        {
            return;
        }

        try
        {
            await clipboard.SetTextAsync(text);
            var original = button.Content;
            button.Content = "Скопировано";
            await Task.Delay(1200);
            button.Content = original;
        }
        catch
        {
            // Буфер обмена может быть недоступен в headless-среде.
        }
    }

    private async Task SaveBytesAsync(byte[] bytes, string suggestedName, string typeName, IReadOnlyList<string> patterns)
    {
        var storage = TopLevel.GetTopLevel(this)?.StorageProvider;
        if (storage is null)
        {
            return;
        }

        try
        {
            var file = await storage.SaveFilePickerAsync(new FilePickerSaveOptions
            {
                SuggestedFileName = suggestedName,
                FileTypeChoices = [new FilePickerFileType(typeName) { Patterns = patterns }],
            });
            if (file is null)
            {
                return;
            }

            await using var stream = await file.OpenWriteAsync();
            await stream.WriteAsync(bytes);
        }
        catch
        {
            // Игнорируем отмену или ошибку сохранения файла.
        }
    }
}
