using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Freehand.Agents.Avalonia;
using Freehand.Agents.Avalonia.Models;
using Freehand.Agents.Avalonia.Services;
using Freehand.Agents.Avalonia.ViewModels;
using Freehand.Agents.Avalonia.Views;
using Freehand.Agents.Host;
using Freehand.Voice.Models;
using Microsoft.Extensions.AI;
using Xunit;

namespace Freehand.Avalonia.Tests;

/// <summary>Полный набор функциональных, Headless UI и визуальных Skia-тестов Avalonia App Host (Swiss Blue).</summary>
public sealed class AvaloniaHostTests
{
    private static HeadlessUnitTestSession Session =>
        HeadlessUnitTestSession.GetOrStartForAssembly(typeof(AvaloniaHostTests).Assembly);

    [Fact]
    public async Task SwissBlueTheme_LoadsAllTokensAndSwitchesModes()
    {
        var ok = await Session.Dispatch(
            async () =>
            {
                using var ws = new TestWorkspace();
                await using var vm = await CreateInitializedViewModelAsync(ws, new ScriptedChatClient());
                var app = Assert.IsType<App>(Application.Current);

                // Проверяем загрузку дизайн-системы Swiss Blue из встроенного design.json.
                Assert.Equal("Swiss Blue", app.ThemeService.ThemeName);
                Assert.True(app.ThemeService.LoadedColorRoleCount >= 38);

                // Проверяем точные HEX-токены Светлой и Тёмной палитр (единый тёплый ультрамарин #436096).
                AssertColorToken(app, "Swiss.Color.Surface", ThemeVariant.Light, "#FFFFFF");
                AssertColorToken(app, "Swiss.Color.Surface", ThemeVariant.Dark, "#3A3C42");
                AssertColorToken(app, "Swiss.Color.Workspace", ThemeVariant.Light, "#ECEBE8");
                AssertColorToken(app, "Swiss.Color.Workspace", ThemeVariant.Dark, "#4B4D54");
                AssertColorToken(app, "Swiss.Color.Bar", ThemeVariant.Light, "#F5F4F2");
                AssertColorToken(app, "Swiss.Color.Bar", ThemeVariant.Dark, "#42444B");
                AssertColorToken(app, "Swiss.Color.Accent", ThemeVariant.Light, "#436096");
                AssertColorToken(app, "Swiss.Color.Accent", ThemeVariant.Dark, "#436096");
                AssertColorToken(app, "Swiss.Color.Path", ThemeVariant.Light, "#436096");
                AssertColorToken(app, "Swiss.Color.Path", ThemeVariant.Dark, "#436096");
                AssertColorToken(app, "Swiss.Color.Danger", ThemeVariant.Light, "#B22238");
                AssertColorToken(app, "Swiss.Color.Danger", ThemeVariant.Dark, "#FFC5CC");

                // Геометрия и типографика из design.json.
                Assert.True(app.TryFindResource("Swiss.Size.ControlHeight", ThemeVariant.Light, out var ctrlH));
                Assert.Equal(32.0, Assert.IsType<double>(ctrlH));
                Assert.True(app.TryFindResource("Swiss.Size.RowHeight", ThemeVariant.Light, out var rowH));
                Assert.Equal(26.0, Assert.IsType<double>(rowH));
                Assert.True(app.TryFindResource("Swiss.FontSize.DialogText", ThemeVariant.Light, out var fontSize));
                Assert.Equal(14.0, Assert.IsType<double>(fontSize));
                Assert.True(app.TryFindResource("Swiss.Radius.RadiusButton", ThemeVariant.Light, out var btnRadius));
                Assert.Equal(new CornerRadius(5), Assert.IsType<CornerRadius>(btnRadius));

                // Цикл переключения режимов: System -> Light -> Dark -> System.
                Assert.Equal(ThemeMode.System, vm.CurrentThemeMode);
                vm.ToggleThemeCommand.Execute(null);
                Assert.Equal(ThemeMode.Light, vm.CurrentThemeMode);
                Assert.Equal(ThemeVariant.Light, app.RequestedThemeVariant);

                vm.ToggleThemeCommand.Execute(null);
                Assert.Equal(ThemeMode.Dark, vm.CurrentThemeMode);
                Assert.Equal(ThemeVariant.Dark, app.RequestedThemeVariant);

                vm.ToggleThemeCommand.Execute(null);
                Assert.Equal(ThemeMode.System, vm.CurrentThemeMode);
                Assert.Equal(ThemeVariant.Default, app.RequestedThemeVariant);

                return true;
            },
            TestContext.Current.CancellationToken);

        Assert.True(ok);
    }

    [Fact]
    public async Task DrawerPage_TogglesViaShortcutAndCommand_AndRendersAll7Views()
    {
        var ok = await Session.Dispatch(
            async () =>
            {
                using var ws = new TestWorkspace();
                await using var vm = await CreateInitializedViewModelAsync(ws, new ScriptedChatClient());
                var window = new MainWindow { DataContext = vm };
                window.Show();
                Dispatcher.UIThread.RunJobs();

                var drawer = window.FindControl<SplitView>("RootDrawer");
                Assert.NotNull(drawer);
                Assert.Equal(SplitViewPanePlacement.Left, drawer.PanePlacement);
                Assert.Equal(SplitViewDisplayMode.CompactInline, drawer.DisplayMode);
                Assert.True(drawer.IsPaneOpen);

                // Хоткей Ctrl+B сворачивает и разворачивает Drawer Menu.
                window.KeyPress(Key.B, RawInputModifiers.Control, PhysicalKey.B, "b");
                Dispatcher.UIThread.RunJobs();
                Assert.False(vm.IsDrawerOpen);
                Assert.False(drawer.IsPaneOpen);

                window.KeyPress(Key.B, RawInputModifiers.Control, PhysicalKey.B, "b");
                Dispatcher.UIThread.RunJobs();
                Assert.True(vm.IsDrawerOpen);
                Assert.True(drawer.IsPaneOpen);

                // Проверяем, что каждый из 7 разделов реально инстанцирует своё представление.
                var expectedViews = new Dictionary<DrawerSection, Type>
                {
                    [DrawerSection.Chat] = typeof(ChatView),
                    [DrawerSection.Models] = typeof(ModelsView),
                    [DrawerSection.Sessions] = typeof(SessionsView),
                    [DrawerSection.Mcp] = typeof(McpView),
                    [DrawerSection.Skills] = typeof(SkillsView),
                    [DrawerSection.Voice] = typeof(VoiceView),
                    [DrawerSection.Environment] = typeof(EnvironmentView),
                };

                Assert.Equal(7, vm.NavigationItems.Count);
                foreach (var nav in vm.NavigationItems)
                {
                    vm.SelectSectionCommand.Execute(nav);
                    Dispatcher.UIThread.RunJobs();
                    window.UpdateLayout();
                    Assert.Equal(nav.Title, vm.ActiveSectionTitle);
                    Assert.True(nav.IsSelected);
                    var viewType = expectedViews[nav.Section];
                    Assert.Contains(window.GetVisualDescendants(), v => v.GetType() == viewType);
                }

                // Проверяем узкое окно 640x400 (адаптация в Overlay ниже 760 DIP).
                window.Width = 640;
                window.Height = 400;
                Dispatcher.UIThread.RunJobs();
                var compactFrame = window.CaptureRenderedFrame();
                Assert.NotNull(compactFrame);
                Assert.Equal(SplitViewDisplayMode.Overlay, drawer.DisplayMode);

                window.Close();
                return true;
            },
            TestContext.Current.CancellationToken);

        Assert.True(ok);
    }

    [Fact]
    public async Task Chat_StreamsThinkingTextCommandsToolsAndUpdatesStatusBar()
    {
        var ok = await Session.Dispatch(
            async () =>
            {
                using var ws = new TestWorkspace();
                var client = new ScriptedChatClient();
                // Шаг 1: рассуждения + вызов инструмента search_skills; шаг 2: финальный ответ.
                client.Enqueue(_ => new ChatResponse(new ChatMessage(
                    ChatRole.Assistant,
                    [
                        new TextReasoningContent("Сначала поищу подходящий скилл аудита."),
                        new FunctionCallContent(
                            "call-1",
                            "search_skills",
                            new Dictionary<string, object?> { ["query"] = "audit" }),
                    ]))
                {
                    Usage = new UsageDetails { InputTokenCount = 1200, CachedInputTokenCount = 300, OutputTokenCount = 85 },
                    FinishReason = ChatFinishReason.ToolCalls,
                });
                client.EnqueueReply("Аудит завершён: найден скилл code-audit.", thinking: "Формулирую итог.", input: 1600, cached: 500, output: 110);

                await using var vm = await CreateInitializedViewModelAsync(ws, client);
                vm.Chat.PlayCompletionBeep = false;

                await vm.Chat.SubmitPromptAsync("Найди скилл аудита");
                Dispatcher.UIThread.RunJobs();

                Assert.Contains(vm.Chat.Messages, m => m.Kind == ChatMessageKind.User && m.Body.Contains("Найди скилл аудита"));
                Assert.Contains(vm.Chat.Messages, m => m.Kind == ChatMessageKind.Thinking && m.Body.Contains("поищу подходящий скилл"));
                Assert.Contains(vm.Chat.Messages, m => m.Kind == ChatMessageKind.Tool && m.Title.Contains("search_skills") && m.Meta is not null && m.Meta.Contains("ok"));
                Assert.Contains(vm.Chat.Messages, m => m.Kind == ChatMessageKind.Assistant && m.Body.Contains("Аудит завершён"));
                Assert.Contains("in ", vm.StatusTokensText);
                Assert.Contains("ход ", vm.StatusTurnText);
                Assert.Contains("$", vm.StatusCostText);

                return true;
            },
            TestContext.Current.CancellationToken);

        Assert.True(ok);
    }

    [Fact]
    public async Task Chat_SupportsAllSlashCommandsAutocompleteAndInputHistory()
    {
        var ok = await Session.Dispatch(
            async () =>
            {
                using var ws = new TestWorkspace();
                var client = new ScriptedChatClient("Ответ на задачу со скиллом.");
                await using var vm = await CreateInitializedViewModelAsync(ws, client);
                vm.Chat.PlayCompletionBeep = false;

                var exitSignalled = false;
                vm.ExitRequested += () => exitSignalled = true;

                // Автодополнение slash-команд и скиллов.
                vm.Chat.InputText = "/co";
                Assert.True(vm.Chat.HasSlashSuggestions);
                Assert.Contains("/context", vm.Chat.SlashSuggestions);
                Assert.Contains("/code-audit", vm.Chat.SlashSuggestions);
                Assert.True(vm.Chat.CompleteSlashCommand());
                Assert.StartsWith("/", vm.Chat.InputText);

                // Выполняем все slash-команды.
                await vm.Chat.SubmitPromptAsync("/help");
                await vm.Chat.SubmitPromptAsync("/thinking high");
                Assert.Equal(ReasoningEffort.High, vm.Runtime!.CurrentReasoning?.Effort);
                await vm.Chat.SubmitPromptAsync("/thinking hide");
                Assert.False(vm.Runtime.ShowThinking);
                await vm.Chat.SubmitPromptAsync("/thinking show");
                Assert.True(vm.Runtime.ShowThinking);

                await vm.Chat.SubmitPromptAsync("/model qwen-b");
                Assert.Equal("qwen-b", vm.Runtime.CurrentSelection.Connection.Model);

                await vm.Chat.SubmitPromptAsync("/voice status");
                await vm.Chat.SubmitPromptAsync("/mcp");
                await vm.Chat.SubmitPromptAsync("/skills");
                await vm.Chat.SubmitPromptAsync("/context");
                await vm.Chat.SubmitPromptAsync("/details db");
                await vm.Chat.SubmitPromptAsync("/details all");
                await vm.Chat.SubmitPromptAsync("/details history");

                // Запуск скилла по /<имя-скилла>.
                await vm.Chat.SubmitPromptAsync("/code-audit проверь проект");
                Dispatcher.UIThread.RunJobs();
                Assert.Contains(vm.Chat.Messages, m => m.Kind == ChatMessageKind.Assistant && m.Body.Contains("Ответ на задачу со скиллом."));

                // История ввода Up / Down.
                vm.Chat.NavigateHistoryUp();
                Assert.Equal("/code-audit проверь проект", vm.Chat.InputText);
                vm.Chat.NavigateHistoryUp();
                Assert.Equal("/details history", vm.Chat.InputText);
                vm.Chat.NavigateHistoryDown();
                Assert.Equal("/code-audit проверь проект", vm.Chat.InputText);
                vm.Chat.NavigateHistoryDown();
                Assert.Equal(string.Empty, vm.Chat.InputText);

                // /clear сбрасывает сессию.
                var beforeClear = vm.Runtime.CurrentSessionName;
                await vm.Chat.SubmitPromptAsync("/clear");
                Assert.NotEqual(beforeClear, vm.Runtime.CurrentSessionName);

                // /exit вызывает ExitRequested.
                await vm.Chat.SubmitPromptAsync("/exit");
                Assert.True(exitSignalled);

                return true;
            },
            TestContext.Current.CancellationToken);

        Assert.True(ok);
    }

    [Fact]
    public async Task Chat_ToolApprovalCard_ApprovesAndRejectsInteractively()
    {
        var ok = await Session.Dispatch(
            async () =>
            {
                var (approveItem, approveTask) = ChatMessageItem.CreateApprovalRequest("write_file", "{\"path\":\"a.txt\"}");
                Assert.True(approveItem.IsApprovalPending);
                approveItem.ApproveCommand.Execute(null);
                Assert.False(approveItem.IsApprovalPending);
                Assert.True(await approveTask);
                Assert.Contains("Разрешено", approveItem.ApprovalDecisionText);

                var (rejectItem, rejectTask) = ChatMessageItem.CreateApprovalRequest("delete_file", "{\"path\":\"b.txt\"}");
                Assert.True(rejectItem.IsApprovalPending);
                rejectItem.RejectCommand.Execute(null);
                Assert.False(rejectItem.IsApprovalPending);
                Assert.False(await rejectTask);
                Assert.Contains("Отклонено", rejectItem.ApprovalDecisionText);

                return true;
            },
            TestContext.Current.CancellationToken);

        Assert.True(ok);
    }

    [Fact]
    public async Task Models_Sessions_Mcp_Skills_Voice_And_Environment_FullWorkflow()
    {
        var ok = await Session.Dispatch(
            async () =>
            {
                using var ws = new TestWorkspace();
                var client = new ScriptedChatClient("Скилл выполнен.");
                await using var vm = await CreateInitializedViewModelAsync(ws, client);
                vm.Chat.PlayCompletionBeep = false;

                // 1. Раздел «Модели» + быстрый оверлей-пикер (Ctrl+P / Esc / Enter).
                vm.SelectSection(DrawerSection.Models);
                Assert.Equal(3, vm.Models.FilteredModels.Count);
                vm.Models.FilterText = "claude";
                Assert.Single(vm.Models.FilteredModels);
                vm.Models.SelectModelCommand.Execute(vm.Models.FilteredModels[0]);
                Assert.Equal("claude-sonnet-5-5", vm.Runtime!.CurrentSelection.Connection.Model);
                Assert.Equal(200_000, vm.Runtime.CurrentSelection.ContextLimit);

                vm.Models.SelectedReasoningLevel = "low";
                Assert.Equal(ReasoningEffort.Low, vm.Runtime.CurrentReasoning?.Effort);

                vm.OpenModelPickerCommand.Execute(null);
                Assert.True(vm.IsModelPickerOpen);
                vm.ModelPickerFilter = "qwen-b";
                Assert.Single(vm.PickerModels);
                vm.ConfirmModelPickerCommand.Execute(vm.PickerModels[0]);
                Assert.False(vm.IsModelPickerOpen);
                Assert.Equal("qwen-b", vm.Runtime.CurrentSelection.Connection.Model);

                // 2. Раздел «Сессии»: индексация, отчёт, фильтр дат, продолжение сессии.
                vm.SelectSection(DrawerSection.Sessions);
                vm.Sessions.IndexAllCommand.Execute(null);
                Assert.NotEmpty(vm.Sessions.Sessions);
                var oldSession = vm.Sessions.Sessions.First(s => s.Name == "20261219-101500-abc123");
                vm.Sessions.SelectedSession = oldSession;
                Assert.NotNull(vm.Sessions.SelectedReport);
                Assert.Single(vm.Sessions.Turns);
                Assert.Single(vm.Sessions.Commands);
                Assert.Single(vm.Sessions.Prompts);

                vm.Sessions.FromDateText = "2026-12-01";
                vm.Sessions.ToDateText = "2026-12-31";
                vm.Sessions.LoadHistoryCommand.Execute(null);
                Assert.NotEmpty(vm.Sessions.HistorySessions);

                vm.Sessions.FromDateText = "bad-date";
                vm.Sessions.LoadHistoryCommand.Execute(null);
                Assert.Contains("ГГГГ-ММ-ДД", vm.Sessions.StatusMessage);

                Assert.True(vm.Sessions.ResumeSessionCommand.CanExecute(null));
                vm.Sessions.ResumeSessionCommand.Execute(null);
                Assert.Equal("20261219-101500-abc123", vm.Runtime.CurrentSessionName);

                // 3. Раздел «MCP» + модальное окно McpTrustDialog.
                vm.SelectSection(DrawerSection.Mcp);
                await vm.Mcp.ReloadCommand.ExecuteAsync(null);
                Assert.Contains("Переподключено", vm.Mcp.StatusMessage);

                var trustPrompt = new McpTrustPrompt(
                    ServerName: "project-db",
                    SourceFile: Path.Combine(ws.Workdir, ".mcp.json"),
                    IsChanged: false,
                    DisablesServer: false,
                    CommandDisplay: "npx @demo/mcp",
                    CommandNotFound: false,
                    WorkingDirectory: ws.Workdir,
                    Url: null,
                    KeptEnvironment: [new KeyValuePair<string, string>("MODE", "ro")],
                    DroppedEnvironment: [],
                    Headers: [],
                    ReplacesGlobalServer: false,
                    FormattedQuestion: "MCP-сервер project-db просит разрешения на запуск.");
                var trustDialog = new McpTrustDialog(trustPrompt);
                trustDialog.Show();
                Dispatcher.UIThread.RunJobs();
                var buttons = trustDialog.GetVisualDescendants().OfType<Button>().ToList();
                var rejectBtn = Assert.Single(buttons, b => b.Content?.ToString() == "Отклонить");
                Assert.True(rejectBtn.IsDefault);
                Assert.True(rejectBtn.IsCancel);
                trustDialog.Close();

                // 4. Раздел «Скиллы»: поиск, чтение SKILL.md, запуск в чате.
                vm.SelectSection(DrawerSection.Skills);
                vm.Skills.FilterText = "code-audit";
                Assert.Single(vm.Skills.Skills);
                Assert.Contains("Инструкция аудита", vm.Skills.SelectedSkillBody);
                vm.Skills.SkillTaskInput = "Проверь тесты";
                vm.Skills.RunSkillInChatCommand.Execute(null);
                await Task.Delay(150);
                Dispatcher.UIThread.RunJobs();
                Assert.Same(vm.Chat, vm.CurrentSectionViewModel);
                Assert.Contains(vm.Chat.Messages, m => m.Kind == ChatMessageKind.User && m.Title.Contains("code-audit"));

                // 5. Раздел «Голос»: проверка состояния и вставки текста диктовки.
                vm.SelectSection(DrawerSection.Voice);
                Assert.False(vm.Voice.IsAvailable);
                var (merged, cursor) = FreehandRuntime.InsertVoiceText("Привет", "мир", "дорогой");
                Assert.Equal("Привет дорогой мир", merged);
                Assert.Equal("Привет дорогой".Length, cursor);
                Assert.NotEmpty(ModelCatalog.All);

                // 6. Раздел «Среда и память»: редактирование MEMORY.md, kv, журнал хуков, ApplyAndRestart.
                vm.SelectSection(DrawerSection.Environment);
                Assert.Contains("Global Memory", vm.Environment.GlobalMemoryText);
                Assert.Contains("Swiss Blue", vm.Environment.ProjectMemoryText);

                vm.Environment.ProjectMemoryText = "# Updated Project Memory\nТест записи памяти.";
                vm.Environment.SaveProjectMemoryCommand.Execute(null);
                Assert.Contains("Тест записи памяти.", File.ReadAllText(Path.Combine(ws.Workdir, ".freehand", "MEMORY.md")));

                vm.Environment.AppendHookEvent("⚑ hook input [12:00:00.000] test");
                Dispatcher.UIThread.RunJobs();
                Assert.Single(vm.Environment.HookEvents);
                vm.Environment.ClearHooksCommand.Execute(null);
                Assert.Empty(vm.Environment.HookEvents);

                vm.Environment.KvCommandInput = "--help";
                await vm.Environment.RunKvCommand.ExecuteAsync(null);
                Assert.Contains("kv", vm.Environment.KvOutput, StringComparison.OrdinalIgnoreCase);

                // Смена рабочей папки + включение Harness и перезапуск runtime.
                vm.Environment.WorkingDirectory = ws.AltWorkdir;
                vm.Environment.UseHarness = true;
                await vm.Environment.ApplyAndRestartCommand.ExecuteAsync(null);
                Assert.Equal(Path.GetFullPath(ws.AltWorkdir), vm.Runtime.WorkingDirectory);
                Assert.True(vm.Runtime.IsHarnessMode);

                return true;
            },
            TestContext.Current.CancellationToken);

        Assert.True(ok);
    }

    [Fact]
    public async Task VisualRender_CapturesKeyScreensInLightDarkAndCompact()
    {
        var outputDir = Environment.GetEnvironmentVariable("FREEHAND_UI_RENDER_DIR");
        var ok = await Session.Dispatch(
            async () =>
            {
                using var ws = new TestWorkspace();
                var client = new ScriptedChatClient();
                client.EnqueueReply(
                    "Все 7 разделов Drawer Menu, токены Swiss Blue и оба режима освещения готовы к работе.",
                    thinking: "Проверяю соответствие цветовых ролей surface, bar, path, on-path и keycap.",
                    input: 4200,
                    cached: 1200,
                    output: 310);

                await using var vm = await CreateInitializedViewModelAsync(ws, client);
                vm.Chat.PlayCompletionBeep = false;

                var window = new MainWindow { DataContext = vm };
                window.Show();
                Dispatcher.UIThread.RunJobs();

                await vm.Chat.SubmitPromptAsync("Покажи статус проекта и рассуждения");
                Dispatcher.UIThread.RunJobs();

                // Добавляем показательные карточки команды и подтверждения инструмента для визуального осмотра.
                vm.Chat.Messages.Add(new ChatMessageItem(ChatMessageKind.Command, "$ dotnet build Freehand.slnx -c Release", "Сборка решения", "exit 0, 4.1s"));
                var (approvalCard, _) = ChatMessageItem.CreateApprovalRequest("execute_code", "{\"backend\":\"python\",\"code\":\"print(2+2)\"}");
                vm.Chat.Messages.Add(approvalCard);
                Dispatcher.UIThread.RunJobs();

                void Capture(string fileName)
                {
                    Dispatcher.UIThread.RunJobs();
                    var frame = window.CaptureRenderedFrame();
                    Assert.NotNull(frame);
                    Assert.True(frame.PixelSize.Width > 0 && frame.PixelSize.Height > 0);
                    if (!string.IsNullOrWhiteSpace(outputDir))
                    {
                        Directory.CreateDirectory(outputDir);
                        frame.Save(Path.Combine(outputDir, fileName), PngBitmapEncoderOptions.Default);
                    }
                }

                // 1. Светлая тема 1200x750 — Чат.
                vm.SetThemeMode(ThemeMode.Light);
                Capture("01-chat-light-1200x750.png");

                // 2. Тёмная тема 1200x750 — Чат.
                vm.SetThemeMode(ThemeMode.Dark);
                Capture("02-chat-dark-1200x750.png");

                // 3. Тёмная тема — Быстрый пикер моделей.
                vm.OpenModelPickerCommand.Execute(null);
                Capture("03-model-picker-dark.png");
                vm.CloseModelPickerCommand.Execute(null);

                // 4. Светлая тема — Раздел «Сессии» (с проиндексированными данными).
                vm.SetThemeMode(ThemeMode.Light);
                vm.SelectSection(DrawerSection.Sessions);
                vm.Sessions.IndexAllCommand.Execute(null);
                var oldSession = vm.Sessions.Sessions.FirstOrDefault(s => s.Name == "20261219-101500-abc123");
                if (oldSession is not null)
                {
                    vm.Sessions.SelectedSession = oldSession;
                }

                Capture("04-sessions-light.png");

                // 5. Тёмная тема — Раздел «Модели».
                vm.SetThemeMode(ThemeMode.Dark);
                vm.SelectSection(DrawerSection.Models);
                Capture("05-models-dark.png");

                // 6. Светлая тема — Раздел «Скиллы».
                vm.SetThemeMode(ThemeMode.Light);
                vm.SelectSection(DrawerSection.Skills);
                Capture("06-skills-light.png");

                // 7. Тёмная тема — Раздел «Среда и память».
                vm.SetThemeMode(ThemeMode.Dark);
                vm.SelectSection(DrawerSection.Environment);
                vm.Environment.AppendHookEvent("⚑ hook pre_model_call [02:45:10.120] модель qwen-a, сообщений: 4");
                Capture("07-environment-dark.png");

                // 8. Узкий экран 640x400 — Чат в компактном режиме (светлая тема).
                vm.SetThemeMode(ThemeMode.Light);
                vm.SelectSection(DrawerSection.Chat);
                vm.IsDrawerOpen = false;
                window.Width = 640;
                window.Height = 400;
                Capture("08-chat-compact-640x400.png");

                window.Close();
                return true;
            },
            TestContext.Current.CancellationToken);

        Assert.True(ok);
    }

    private static async Task<MainWindowViewModel> CreateInitializedViewModelAsync(TestWorkspace ws, ScriptedChatClient client)
    {
        var options = new FreehandStartupOptions
        {
            WorkingDirectory = ws.Workdir,
            NoMcp = true,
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

    private static void AssertColorToken(App app, string key, ThemeVariant variant, string expectedHex)
    {
        Assert.True(app.TryFindResource(key, variant, out var found), $"Ресурс {key} не найден в теме {variant}.");
        Assert.Equal(Color.Parse(expectedHex), Assert.IsType<Color>(found));
    }
}
