using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Media.Imaging;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Freehand.Agents.Avalonia;
using Freehand.Agents.Avalonia.Controls;
using Freehand.Agents.Avalonia.Models;
using Freehand.Agents.Avalonia.Services;
using Freehand.Agents.Avalonia.ViewModels;
using Freehand.Agents.Avalonia.Views;
using Freehand.Agents.Host;
using Freehand.Voice;
using Freehand.Voice.Asr;
using Freehand.Voice.Audio;
using Freehand.Voice.Models;
using Microsoft.Extensions.AI;
using Xunit;

namespace Freehand.Avalonia.Tests;

/// <summary>Тесты рендеринга Markdown/Mermaid/Graphviz на базе Meziantou.Framework и управления кастомными MCP в Avalonia UI.</summary>
public sealed class MarkdownAndCustomMcpTests
{
    private static readonly byte[] PngSignature = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];

    private static HeadlessUnitTestSession Session =>
        HeadlessUnitTestSession.GetOrStartForAssembly(typeof(MarkdownAndCustomMcpTests).Assembly);

    [Fact]
    public void DiagramRenderService_RendersMermaidFlowchartSequencePieAndGraphvizInBothThemes()
    {
        var flowchart = """
            flowchart LR
                A[Старт] --> B{Проверка}
                B -->|Да| C[Готово]
                B -->|Нет| D[Повтор]
            """;
        var sequence = """
            sequenceDiagram
                Клиент->>Сервер: Запрос MCP
                Сервер-->>Клиент: Инструменты
            """;
        var pie = """
            pie title Распределение токенов
                "Вход" : 65
                "Кэш" : 20
                "Выход" : 15
            """;
        var dot = """
            digraph Pipeline {
                rankdir=LR;
                parse [label="Разбор"];
                render [label="Рендер"];
                parse -> render;
            }
            """;

        foreach (var isDark in new[] { false, true })
        {
            AssertRendered(DiagramRenderService.Render(flowchart, DiagramSourceKind.Mermaid, isDark));
            AssertRendered(DiagramRenderService.Render(sequence, DiagramSourceKind.Mermaid, isDark));
            AssertRendered(DiagramRenderService.Render(pie, DiagramSourceKind.Mermaid, isDark));
            AssertRendered(DiagramRenderService.Render(dot, DiagramSourceKind.Graphviz, isDark));
        }

        // Невалидный синтаксис должен возвращать понятную ошибку без исключения.
        var invalid = DiagramRenderService.Render("flowchart ??? invalid %%% syntax", DiagramSourceKind.Mermaid, isDarkTheme: false);
        Assert.False(invalid.Success);
        Assert.False(string.IsNullOrWhiteSpace(invalid.ErrorMessage));
    }

    [Fact]
    public void CodeHighlightService_TokenizesCSharpAndJsonAndResolvesColors()
    {
        var csTokens = CodeHighlightService.Tokenize("public sealed class Demo { public int Value => 42; }", "csharp");
        Assert.True(csTokens.Count > 1);
        Assert.Contains(csTokens, t => t.TokenClass is not null && CodeHighlightService.ResolveBrush(t.TokenClass, isDarkTheme: false) is not null);
        Assert.Contains(csTokens, t => t.TokenClass is not null && CodeHighlightService.ResolveBrush(t.TokenClass, isDarkTheme: true) is not null);

        var jsonTokens = CodeHighlightService.Tokenize("""{"mcpServers": {"demo": {"enabled": true}}}""", "json");
        Assert.True(jsonTokens.Count > 1);
    }

    [Fact]
    public async Task MarkdownMessageView_RendersMarkdownCodeAndDiagramsInHeadlessSkia()
    {
        var ok = await Session.Dispatch(
            async () =>
            {
                using var ws = new IsolatedWorkspace();
                var markdownReply = """
                    # Архитектура ответа

                    Ответ поддерживает **жирный текст**, *курсив*, `inline-код` и ссылку [Freehand](https://example.com).

                    - [x] Рендер Markdown
                    - [x] Диаграммы Mermaid и Graphviz

                    | Компонент | Статус |
                    |---|---|
                    | Mermaid | Готово |
                    | VectorGraphics | Готово |

                    ```csharp
                    var result = DiagramRenderService.Render("flowchart LR\nA-->B", DiagramSourceKind.Mermaid, false);
                    ```

                    ```mermaid
                    flowchart LR
                        Agent[Агент] --> Mermaid[Meziantou.Mermaid]
                        Mermaid --> Image[VectorGraphics PNG]
                    ```

                    ```dot
                    digraph G {
                        A -> B;
                    }
                    ```

                    ```mermaid
                    broken diagram syntax $$$
                    ```
                    """;

                var client = new SimpleScriptedClient(markdownReply);
                await using var vm = await CreateViewModelAsync(ws, client, noMcp: true);
                vm.Chat.PlayCompletionBeep = false;

                var window = new MainWindow { DataContext = vm, Width = 1100, Height = 750 };
                window.Show();
                Dispatcher.UIThread.RunJobs();

                await vm.Chat.SubmitPromptAsync("Покажи архитектуру");
                Dispatcher.UIThread.RunJobs();
                window.UpdateLayout();

                var markdownViews = window.GetVisualDescendants().OfType<MarkdownMessageView>().ToList();
                var assistantMarkdown = Assert.Single(markdownViews, v => v.Markdown.Contains("Архитектура ответа"));
                Assert.Equal(2, assistantMarkdown.RenderedDiagramCount);

                var heading = Assert.Single(assistantMarkdown.GetVisualDescendants().OfType<SelectableTextBlock>(),
                    block => block.FontSize == 20);
                Assert.True(heading.LineHeight >= heading.FontSize * 1.4);
                Assert.True(heading.Bounds.Height >= heading.LineHeight);

                var renderedImages = assistantMarkdown.GetVisualDescendants()
                    .OfType<Image>()
                    .Where(img => img.Source is Bitmap bmp && bmp.PixelSize.Width > 0 && bmp.PixelSize.Height > 0)
                    .ToList();
                Assert.Equal(2, renderedImages.Count);

                // Проверяем Skia-рендеринг в светлой и тёмной темах.
                vm.SetThemeMode(ThemeMode.Light);
                Dispatcher.UIThread.RunJobs();
                var lightFrame = window.CaptureRenderedFrame();
                Assert.NotNull(lightFrame);

                vm.SetThemeMode(ThemeMode.Dark);
                Dispatcher.UIThread.RunJobs();
                Assert.Equal(2, assistantMarkdown.RenderedDiagramCount);
                var darkFrame = window.CaptureRenderedFrame();
                Assert.NotNull(darkFrame);

                window.Close();
                return true;
            },
            TestContext.Current.CancellationToken);

        Assert.True(ok);
    }

    [Fact]
    public async Task McpView_AllowsAddingEditingTogglingImportingAndDeletingCustomMcpServers()
    {
        var ok = await Session.Dispatch(
            async () =>
            {
                using var ws = new IsolatedWorkspace();
                var client = new SimpleScriptedClient("ok");
                await using var vm = await CreateViewModelAsync(ws, client, noMcp: false);
                vm.Chat.PlayCompletionBeep = false;

                var window = new MainWindow { DataContext = vm, Width = 1100, Height = 750 };
                window.Show();
                vm.SelectSection(DrawerSection.Mcp);
                Dispatcher.UIThread.RunJobs();

                // 1. Открываем форму добавления и проверяем валидацию пустого имени.
                vm.Mcp.OpenAddEditorCommand.Execute(null);
                Assert.True(vm.Mcp.IsEditorOpen);
                await vm.Mcp.SaveEditorCommand.ExecuteAsync(null);
                Assert.False(string.IsNullOrWhiteSpace(vm.Mcp.EditorError));
                Assert.True(vm.Mcp.IsEditorOpen);

                // 2. Добавляем кастомный stdio MCP-сервер (отключённый, чтобы тест был мгновенным и детерминированным).
                vm.Mcp.EditorName = "custom-tools";
                vm.Mcp.EditorScopeIndex = 0; // Глобальный
                vm.Mcp.EditorTransportIndex = 0; // stdio
                vm.Mcp.EditorCommand = "nonexistent-freehand-mcp-bin";
                vm.Mcp.EditorArgsText = "--port\n8080";
                vm.Mcp.EditorEnvText = "TOKEN=abc";
                vm.Mcp.EditorEnabled = false;

                await vm.Mcp.SaveEditorCommand.ExecuteAsync(null);
                Dispatcher.UIThread.RunJobs();
                Assert.False(vm.Mcp.IsEditorOpen);
                var added = Assert.Single(vm.Mcp.Servers, s => s.Name == "custom-tools");
                Assert.True(added.IsEditable);
                Assert.Equal("Глобальный", added.SourceBadge);
                Assert.False(added.Enabled);

                // 3. Редактируем сервер — переводим в HTTP-транспорт и в проектный .mcp.json.
                vm.Mcp.EditServerCommand.Execute(added);
                Assert.True(vm.Mcp.IsEditorOpen);
                Assert.True(vm.Mcp.IsEditingExisting);
                vm.Mcp.EditorScopeIndex = 1; // Проект
                vm.Mcp.EditorTransportIndex = 1; // HTTP
                vm.Mcp.EditorUrl = "https://mcp.example.com/v1";
                vm.Mcp.EditorHeadersText = "Authorization: Bearer test-token";
                vm.Mcp.EditorEnabled = false;
                await vm.Mcp.SaveEditorCommand.ExecuteAsync(null);
                Dispatcher.UIThread.RunJobs();

                var edited = Assert.Single(vm.Mcp.Servers, s => s.Name == "custom-tools");
                Assert.Equal("Проект", edited.SourceBadge);
                Assert.Equal("http", edited.Transport);
                Assert.Contains("https://mcp.example.com/v1", edited.EndpointPreview);

                // 4. Импорт из JSON.
                vm.Mcp.OpenJsonImportCommand.Execute(null);
                Assert.True(vm.Mcp.IsJsonImportMode);
                vm.Mcp.EditorScopeIndex = 0;
                vm.Mcp.EditorJsonText = """
                    {
                      "mcpServers": {
                        "json-imported": {
                          "command": "nonexistent-freehand-json-bin",
                          "enabled": false
                        }
                      }
                    }
                    """;
                await vm.Mcp.SaveEditorCommand.ExecuteAsync(null);
                Dispatcher.UIThread.RunJobs();
                Assert.Contains(vm.Mcp.Servers, s => s.Name == "json-imported");

                // 5. Проверяем Skia-рендер раздела MCP с добавленными серверами.
                var mcpFrame = window.CaptureRenderedFrame();
                Assert.NotNull(mcpFrame);

                // 6. Удаление через UI-команду.
                var toDelete = Assert.Single(vm.Mcp.Servers, s => s.Name == "json-imported");
                await vm.Mcp.DeleteServerCommand.ExecuteAsync(toDelete);
                Assert.DoesNotContain(vm.Mcp.Servers, s => s.Name == "json-imported");

                // 7. Slash-команды /mcp add и /mcp remove в чате.
                vm.SelectSection(DrawerSection.Chat);
                await vm.Chat.SubmitPromptAsync("/mcp add cli-added stdio nonexistent-freehand-cli-bin --flag");
                Dispatcher.UIThread.RunJobs();
                Assert.Contains(vm.Runtime!.ListConfiguredMcpServers(), s => s.Name == "cli-added");

                await vm.Chat.SubmitPromptAsync("/mcp remove cli-added");
                Dispatcher.UIThread.RunJobs();
                Assert.DoesNotContain(vm.Runtime.ListConfiguredMcpServers(), s => s.Name == "cli-added");

                window.Close();
                return true;
            },
            TestContext.Current.CancellationToken);

        Assert.True(ok);
    }

    [Fact]
    public async Task VoiceToggle_SingleStartStopButtonWorksAndNoCancelButtonExists()
    {
        var ok = await Session.Dispatch(
            async () =>
            {
                using var ws = new IsolatedWorkspace();
                var modelsDir = Path.Combine(ws.HomeDir, "voice-models");
                var modelFolder = Path.Combine(modelsDir, ModelCatalog.GigaAmV3E2eInt8.FolderName);
                Directory.CreateDirectory(modelFolder);
                foreach (var file in ModelCatalog.GigaAmV3E2eInt8.Files)
                {
                    File.WriteAllText(Path.Combine(modelFolder, file.LocalName), "stub");
                }

                using var fakeMic = new FakeVoiceMic();
                using var fakeVoice = new VoiceInputSession(
                    new VoiceInputOptions(ModelsDirectory: modelsDir, ModelId: ModelCatalog.GigaAmV3E2eInt8.Id, TermsEnabled: false),
                    micOverride: fakeMic,
                    engineFactoryOverride: _ => new FakeVoiceEngine("проверка голоса успешно"));

                var client = new SimpleScriptedClient("ok");
                var output = new TestSpeechOutput();
                var options = new FreehandStartupOptions
                {
                    WorkingDirectory = ws.Workdir,
                    NoMcp = true,
                    NoHooks = true,
                };
                await using var vm = new MainWindowViewModel(
                    options,
                    ws.ConfigDir,
                    chatClientFactory: _ => client,
                    enableVoice: true,
                    voiceOverride: fakeVoice,
                    speechOutput: output);
                await vm.InitializeAsync();
                vm.Chat.PlayCompletionBeep = false;

                var window = new MainWindow { DataContext = vm, Width = 1100, Height = 750 };
                window.Show();
                Dispatcher.UIThread.RunJobs();

                // В ChatView должна быть одна компактная контурная кнопка-микрофон без кнопки «Отмена».
                var chatView = Assert.Single(window.GetVisualDescendants().OfType<ChatView>());
                var toggleBtn = chatView.FindControl<Button>("VoiceToggleButton");
                var micIcon = chatView.FindControl<global::Avalonia.Controls.Shapes.Path>("VoiceMicIcon");
                Assert.NotNull(toggleBtn);
                Assert.NotNull(micIcon);
                Assert.Equal(global::Avalonia.Media.Brushes.Transparent, micIcon.Fill);
                Assert.True(micIcon.StrokeThickness > 0);
                Assert.True(toggleBtn.Width <= 40);
                Assert.DoesNotContain("recording", toggleBtn.Classes);
                Assert.Equal("Старт", vm.Chat.VoiceButtonLabel);
                Assert.DoesNotContain(
                    chatView.GetVisualDescendants().OfType<Button>(),
                    b => string.Equals(b.Content as string, "Отмена", StringComparison.Ordinal));

                var answer = new ChatMessageItem(ChatMessageKind.Assistant, "Модель", "Нужно ли продолжить?");
                vm.Chat.Messages.Add(answer);
                vm.Chat.ToggleSpeechCommand.Execute(answer);
                Assert.True(answer.IsSpeaking);

                // Нажимаем микрофон — запись запускается, включается класс recording (красный + пульсация 1с) и кнопка остаётся доступной.
                Assert.True(vm.Chat.ToggleVoiceCommand.CanExecute(null));
                vm.Chat.ToggleVoiceCommand.Execute(null);
                Dispatcher.UIThread.RunJobs();

                Assert.True(vm.Chat.IsRecordingVoice);
                Assert.True(fakeMic.Started);
                Assert.True(Assert.Single(output.Calls).Token.IsCancellationRequested);
                Assert.False(vm.Chat.ToggleSpeechCommand.CanExecute(answer));
                Assert.Contains("recording", toggleBtn.Classes);
                Assert.Equal("Стоп", vm.Chat.VoiceButtonLabel);
                Assert.True(vm.Chat.ToggleVoiceCommand.CanExecute(null));

                // Повторное нажатие ТОЙ ЖЕ кнопки останавливает запись, снимает пульсацию и вставляет распознанный текст.
                vm.Chat.ToggleVoiceCommand.Execute(null);
                await vm.Chat.WaitForVoiceCompletionAsync().WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
                Dispatcher.UIThread.RunJobs();

                Assert.False(vm.Chat.IsRecordingVoice);
                Assert.False(vm.Chat.IsStoppingVoice);
                Assert.DoesNotContain("recording", toggleBtn.Classes);
                Assert.True(fakeMic.Stopped);
                Assert.Equal("Старт", vm.Chat.VoiceButtonLabel);
                Assert.Equal("проверка голоса успешно", vm.Chat.InputText);

                // Проверяем реальный клик мышью по центру кнопки микрофона: Старт -> Стоп.
                vm.Chat.InputText = string.Empty;
                var topLeft = toggleBtn.TranslatePoint(new Point(0, 0), window);
                Assert.NotNull(topLeft);
                var center = new Point(topLeft.Value.X + toggleBtn.Bounds.Width / 2, topLeft.Value.Y + toggleBtn.Bounds.Height / 2);

                window.MouseDown(center, MouseButton.Left);
                window.MouseUp(center, MouseButton.Left);
                Dispatcher.UIThread.RunJobs();
                Assert.True(vm.Chat.IsRecordingVoice);

                // Кликаем мышью повторно по центру кнопки во время записи (поверх Viewbox/Canvas/Path).
                window.MouseDown(center, MouseButton.Left);
                window.MouseUp(center, MouseButton.Left);
                await vm.Chat.WaitForVoiceCompletionAsync().WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
                Dispatcher.UIThread.RunJobs();

                Assert.False(vm.Chat.IsRecordingVoice);
                Assert.False(vm.Chat.IsStoppingVoice);
                Assert.Equal("проверка голоса успешно", vm.Chat.InputText);

                // Проверяем отправку сообщения во время активной записи: запись автоматически останавливается и не зависает.
                vm.Chat.InputText = string.Empty;
                vm.Chat.ToggleVoiceCommand.Execute(null);
                Dispatcher.UIThread.RunJobs();
                Assert.True(vm.Chat.IsRecordingVoice);

                await vm.Chat.SendCommand.ExecuteAsync(null);
                Dispatcher.UIThread.RunJobs();
                Assert.False(vm.Chat.IsRecordingVoice);
                Assert.False(vm.Chat.IsStoppingVoice);
                Assert.Contains(vm.Chat.Messages, m => m.Kind == ChatMessageKind.User && m.Body.Contains("проверка голоса успешно"));

                // Ни правка, ни замечание не должны перезаписать черновик основного поля.
                vm.Chat.InputText = "Черновик";
                var card = new WorkflowCard(new WorkflowSnapshot("run", "current", "Интервью", "interviewer",
                    "Вопрос", [new("Правка", "/edit "), new("Замечание", "/return ")],
                    EditableAnswers: [new("key", "Вопрос", "до после")]), _ => Task.CompletedTask);
                vm.Chat.Messages.Add(new ChatMessageItem(ChatMessageKind.Workflow, "Этап", card.Text) { Workflow = card });
                await card.Actions[0].Invoke.ExecuteAsync(null);
                Dispatcher.UIThread.RunJobs();
                var edit = Assert.Single(chatView.GetVisualDescendants().OfType<TextBox>(),
                    box => box.DataContext == card && box.IsEffectivelyVisible);
                edit.Focus();
                edit.CaretIndex = 2;
                window.KeyPress(Key.D, RawInputModifiers.Alt, PhysicalKey.D, "d");
                Assert.True(vm.Chat.IsRecordingVoice);
                window.KeyPress(Key.D, RawInputModifiers.Alt, PhysicalKey.D, "d");
                await vm.Chat.WaitForVoiceCompletionAsync().WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
                Assert.Equal("до проверка голоса успешно после", card.AnswerText);
                Assert.Equal("Черновик", vm.Chat.InputText);
                card.CancelEditCommand.Execute(null);
                await card.Actions[1].Invoke.ExecuteAsync(null);
                Dispatcher.UIThread.RunJobs();
                var mic = Assert.Single(chatView.GetVisualDescendants().OfType<Button>(),
                    button => button.DataContext == card && button.Classes.Contains("voice-mic") && button.IsEffectivelyVisible);
                Assert.Same(card, mic.CommandParameter);
                mic.Focus();
                window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, "Enter");
                Assert.True(vm.Chat.IsRecordingVoice);
                mic.Focus();
                window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, "Enter");
                await vm.Chat.WaitForVoiceCompletionAsync().WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
                Assert.Equal("проверка голоса успешно", card.Comment);
                Assert.Equal("Черновик", vm.Chat.InputText);
                mic.Command!.Execute(mic.CommandParameter);
                Assert.True(vm.Chat.IsRecordingVoice);
                card.IsActive = false;
                await vm.Chat.WaitForVoiceCompletionAsync().WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
                Assert.False(vm.Chat.IsRecordingVoice);
                Assert.False(card.ShowComment);
                Assert.Equal("Черновик", vm.Chat.InputText);

                window.Close();
                return true;
            },
            TestContext.Current.CancellationToken);

        Assert.True(ok);
    }

    private sealed class FakeVoiceMic : IMicCapture
    {
        public bool Started { get; private set; }
        public bool Stopped { get; private set; }
        public double CurrentRmsDb => -20.0;

        public IReadOnlyList<DeviceInfo> EnumerateDevices() => [new DeviceInfo("fake-mic", "Fake Mic")];

        public void Start(string deviceId) => this.Started = true;

        public float[] StopAndDrain()
        {
            this.Stopped = true;
            return new float[16_000];
        }

        public void Dispose()
        {
        }
    }

    private sealed class FakeVoiceEngine(string text) : IAsrEngine
    {
        public AsrResult Transcribe(ReadOnlySpan<float> pcm16k, TimeSpan audioDuration) =>
            new(text, audioDuration, TimeSpan.FromMilliseconds(5));

        public void Dispose()
        {
        }
    }

    private static void AssertRendered(DiagramRenderResult result)
    {
        Assert.True(result.Success, result.ErrorMessage);
        Assert.NotNull(result.PngBytes);
        Assert.True(result.PngBytes.Length > PngSignature.Length);
        Assert.Equal(PngSignature, result.PngBytes[..PngSignature.Length]);
        Assert.True(result.PixelWidth > 0 && result.PixelHeight > 0);
        Assert.NotNull(result.Svg);
        Assert.Contains("<svg", result.Svg, StringComparison.OrdinalIgnoreCase);
    }

    private static async Task<MainWindowViewModel> CreateViewModelAsync(IsolatedWorkspace ws, SimpleScriptedClient client, bool noMcp)
    {
        var options = new FreehandStartupOptions
        {
            WorkingDirectory = ws.Workdir,
            NoMcp = noMcp,
            NoHooks = true,
        };
        var vm = new MainWindowViewModel(
            options,
            ws.ConfigDir,
            chatClientFactory: _ => client,
            enableVoice: false);
        await vm.InitializeAsync();
        Assert.False(vm.HasInitializationError);
        Assert.NotNull(vm.Runtime);
        return vm;
    }

    private sealed class IsolatedWorkspace : IDisposable
    {
        private readonly string? previousHome;
        private readonly string root;

        public IsolatedWorkspace()
        {
            this.previousHome = Environment.GetEnvironmentVariable("FREEHAND_HOME");
            this.root = Path.Combine(Path.GetTempPath(), "freehand-av-md-" + Guid.NewGuid().ToString("N")[..8]);
            this.HomeDir = Path.Combine(this.root, "home");
            this.ConfigDir = Path.Combine(this.root, "config");
            this.Workdir = Path.Combine(this.root, "work");
            Directory.CreateDirectory(this.HomeDir);
            Directory.CreateDirectory(this.ConfigDir);
            Directory.CreateDirectory(this.Workdir);
            Environment.SetEnvironmentVariable("FREEHAND_HOME", this.HomeDir);

            File.WriteAllText(
                Path.Combine(this.ConfigDir, "appsettings.json"),
                """
                {
                  "Freehand": {
                    "Workflow": { "Enabled": false },
                    "Provider": "local",
                    "Model": "qwen-test",
                    "Providers": {
                      "local": {
                        "Type": "OpenAI",
                        "Name": "Local",
                        "BaseUrl": "http://localhost:1234/v1",
                        "ApiKey": "test",
                        "Models": [{ "Id": "qwen-test", "Name": "Qwen Test" }]
                      }
                    }
                  }
                }
                """);
        }

        public string HomeDir { get; }
        public string ConfigDir { get; }
        public string Workdir { get; }

        public void Dispose()
        {
            Environment.SetEnvironmentVariable("FREEHAND_HOME", this.previousHome);
            try
            {
                Directory.Delete(this.root, recursive: true);
            }
            catch
            {
                // Игнорируем возможную блокировку лог-файла на Windows.
            }
        }
    }

    private sealed class SimpleScriptedClient(string replyText) : IChatClient
    {
        public Task<ChatResponse> GetResponseAsync(
            IEnumerable<ChatMessage> messages,
            ChatOptions? options = null,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(new ChatResponse(new ChatMessage(ChatRole.Assistant, replyText))
            {
                FinishReason = ChatFinishReason.Stop,
            });

        public async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(
            IEnumerable<ChatMessage> messages,
            ChatOptions? options = null,
            [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            await Task.Yield();
            yield return new ChatResponseUpdate(ChatRole.Assistant, replyText)
            {
                FinishReason = ChatFinishReason.Stop,
            };
        }

        public object? GetService(Type serviceType, object? serviceKey = null) => null;

        public void Dispose()
        {
        }
    }
}
