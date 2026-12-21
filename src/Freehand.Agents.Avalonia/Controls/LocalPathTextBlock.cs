using System.Text;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Media;
using Freehand.Agents.Avalonia.Services;

namespace Freehand.Agents.Avalonia.Controls;

/// <summary>
/// Текстовый контрол на базе <see cref="SelectableTextBlock"/>, автоматически распознающий полные локальные пути
/// (чистые <see cref="Run"/> без сдвига базовой линии) и добавляющий контекстное меню
/// «Открыть с помощью проводника», «Копировать путь» и «Копировать».
/// </summary>
public sealed class LocalPathTextBlock : SelectableTextBlock
{
    /// <summary>Исходный текст с возможными полными путями к файлам и папкам.</summary>
    public static readonly StyledProperty<string> SourceTextProperty =
        AvaloniaProperty.Register<LocalPathTextBlock, string>(nameof(SourceText), string.Empty);

    /// <summary>Создаёт текстовый контрол с распознаванием полных путей.</summary>
    public LocalPathTextBlock()
    {
        this.TextWrapping = TextWrapping.Wrap;
    }

    /// <inheritdoc/>
    protected override Type StyleKeyOverride => typeof(SelectableTextBlock);

    /// <summary>Исходный текст сообщения.</summary>
    public string SourceText
    {
        get => this.GetValue(SourceTextProperty);
        set => this.SetValue(SourceTextProperty, value);
    }

    /// <inheritdoc/>
    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == SourceTextProperty)
        {
            this.RebuildInlines();
        }
    }

    /// <inheritdoc/>
    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        this.RebuildInlines();
    }

    private void RebuildInlines()
    {
        var value = this.SourceText;
        this.Inlines?.Clear();
        this.Text = null;

        if (string.IsNullOrEmpty(value))
        {
            LocalFilePathService.UpdatePathContext(this, [], string.Empty);
            return;
        }

        var segments = LocalFilePathService.SplitTextWithFullPaths(value);
        if (segments.Count == 1 && segments[0].FullPath is null)
        {
            this.Text = value;
            LocalFilePathService.UpdatePathContext(this, [], value);
            return;
        }

        var spans = new List<LocalPathSpan>();
        var plain = new StringBuilder(value.Length);
        this.Inlines ??= [];
        foreach (var segment in segments)
        {
            if (segment.FullPath is not null)
            {
                var startIndex = plain.Length;
                var display = segment.Text;
                this.Inlines.Add(LocalFilePathService.CreatePathRun(this, display));
                plain.Append(display);
                spans.Add(new LocalPathSpan(startIndex, display.Length, segment.FullPath));
            }
            else
            {
                this.Inlines.Add(new Run(segment.Text));
                plain.Append(segment.Text);
            }
        }

        LocalFilePathService.UpdatePathContext(this, spans, plain.ToString());
    }
}
