using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Freehand.Agents.Avalonia.Controls;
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

/// <summary>Полный набор функциональных, Headless UI и визуальных Skia-тестов Freehand Desktop.</summary>
public sealed class AvaloniaHostTests
{
    private static HeadlessUnitTestSession Session =>
        HeadlessUnitTestSession.GetOrStartForAssembly(typeof(AvaloniaHostTests).Assembly);

    [Fact]
    public async Task SwissEditorial_LoadsAllTokensAndSwitchesModes()
    {
        var ok = await Session.Dispatch(
            async () =>
            {
                using var ws = new TestWorkspace();
                await using var vm = await CreateInitializedViewModelAsync(ws, new ScriptedChatClient());
                var app = Assert.IsType<App>(Application.Current);

                Assert.Equal("Swiss Editorial", app.ThemeService.ThemeName);
                Assert.Equal(43, app.ThemeService.LoadedColorRoleCount);
                AssertColorToken(app, "Swiss.Color.Surface", ThemeVariant.Light, "#FFFFFF");
                AssertColorToken(app, "Swiss.Color.Surface", ThemeVariant.Dark, "#181D24");
                AssertColorToken(app, "Swiss.Color.Workspace", ThemeVariant.Light, "#EEF0F4");
                AssertColorToken(app, "Swiss.Color.Workspace", ThemeVariant.Dark, "#0F1318");
                AssertColorToken(app, "Swiss.Color.Accent", ThemeVariant.Light, "#0066CC");
                AssertColorToken(app, "Swiss.Color.Accent", ThemeVariant.Dark, "#5CA8FF");
                AssertColorToken(app, "Swiss.Color.Primary100", ThemeVariant.Light, "#E6F1FB");
                AssertColorToken(app, "Swiss.Color.Primary100", ThemeVariant.Dark, "#14304F");
                AssertColorToken(app, "Swiss.Color.OnPrimary", ThemeVariant.Dark, "#06182B");
                AssertColorToken(app, "Swiss.Color.Danger", ThemeVariant.Light, "#C82333");
                AssertColorToken(app, "Swiss.Color.Danger", ThemeVariant.Dark, "#FFA0A6");

                // Геометрия и типографика из design.json.
                Assert.True(app.TryFindResource("Swiss.Size.ControlHeight", ThemeVariant.Light, out var ctrlH));
                Assert.Equal(40.0, Assert.IsType<double>(ctrlH));
                Assert.True(app.TryFindResource("Swiss.Size.RowHeight", ThemeVariant.Light, out var rowH));
                Assert.Equal(44.0, Assert.IsType<double>(rowH));
                Assert.True(app.TryFindResource("Swiss.FontSize.DialogText", ThemeVariant.Light, out var fontSize));
                Assert.Equal(14.0, Assert.IsType<double>(fontSize));
                Assert.True(app.TryFindResource("Swiss.Radius.RadiusButton", ThemeVariant.Light, out var btnRadius));
                Assert.Equal(new CornerRadius(8), Assert.IsType<CornerRadius>(btnRadius));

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
    public async Task Theme_PreviewCanBeCancelled_AndOnlyAppliedModeSurvivesRestart()
    {
        await Session.Dispatch(
            async () =>
            {
                using var ws = new TestWorkspace();
                await using (var vm = await CreateInitializedViewModelAsync(ws, new ScriptedChatClient()))
                {
                    vm.SetThemeModeCommand.Execute(ThemeMode.Light);
                    Assert.True(vm.Theme.HasChanges);
                    vm.Theme.CancelCommand.Execute(null);
                    Assert.True(vm.Theme.IsSystem);
                    Assert.False(vm.Theme.HasChanges);

                    vm.SetThemeModeCommand.Execute(ThemeMode.Dark);
                    vm.Theme.SaveCommand.Execute(null);
                    Assert.False(vm.Theme.HasChanges);
                    vm.SetThemeModeCommand.Execute(ThemeMode.Light);
                    Assert.True(vm.Theme.HasChanges);
                }

                await using var fresh = await CreateInitializedViewModelAsync(ws, new ScriptedChatClient());
                Assert.True(fresh.Theme.IsDark);
                Assert.Equal(ThemeMode.Dark, fresh.CurrentThemeMode);
                Assert.Equal(ThemeVariant.Dark, Application.Current!.RequestedThemeVariant);
                fresh.SetThemeMode(ThemeMode.System);
                fresh.Theme.SaveCommand.Execute(null);
                return true;
            },
            TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task Startup_AllowsTypingWhileTheClientLoads_AndDefersReports()
    {
        await Session.Dispatch(
            async () =>
            {
                using var ws = new TestWorkspace();
                using var release = new ManualResetEventSlim();
                var started = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                var timeout = TimeSpan.FromSeconds(10);
                await using var vm = new MainWindowViewModel(
                    new FreehandStartupOptions { WorkingDirectory = ws.Workdir, NoMcp = true, NoHooks = true },
                    ws.ConfigDir,
                    chatClientFactory: _ =>
                    {
                        var onUi = Dispatcher.UIThread.CheckAccess();
                        started.TrySetResult(onUi);
                        if (!onUi && !release.Wait(timeout))
                        {
                            throw new TimeoutException();
                        }

                        return new ScriptedChatClient();
                    },
                    enableVoice: false);
                vm.PropertyChanged += (_, args) =>
                {
                    if (args.PropertyName == nameof(vm.IsInitializing) && !vm.IsInitializing)
                    {
                        ready.TrySetResult();
                    }
                };

                var window = new MainWindow { DataContext = vm };
                try
                {
                    window.Show();
                    Assert.False(await started.Task.WaitAsync(timeout));
                    Dispatcher.UIThread.RunJobs();
                    Assert.NotNull(window.CaptureRenderedFrame());
                    var progress = window.FindControl<ProgressBar>("StartupProgress")!;
                    Assert.True(progress.IsEffectivelyVisible);
                    Assert.False(vm.IsHooksPanelOpen);
                    Assert.False(vm.Chat.SendCommand.CanExecute(null));
                    var input = window.GetVisualDescendants().OfType<TextBox>().Single(x => x.Name == "PromptInputBox");
                    input.Focus();
                    window.KeyTextInput("Мой черновик");
                    Assert.Equal("Мой черновик", vm.Chat.InputText);

                    release.Set();
                    await ready.Task.WaitAsync(timeout);
                    Dispatcher.UIThread.RunJobs();
                    Assert.Null(vm.InitializationError);
                    Assert.False(progress.IsVisible);
                    Assert.True(vm.Chat.SendCommand.CanExecute(null));
                    Assert.Equal("Мой черновик", vm.Chat.InputText);
                    Assert.Empty(vm.Sessions.Sessions);
                    Assert.DoesNotContain(window.GetVisualDescendants().OfType<TextBlock>(),
                        block => string.Equals(block.Text, "Недавние", StringComparison.OrdinalIgnoreCase));
                    vm.SelectSection(DrawerSection.Sessions);
                    Assert.NotEmpty(vm.Sessions.Sessions);
                }
                finally
                {
                    release.Set();
                    window.Close();
                }

                return true;
            },
            TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task Drawer_HasNoChatItem_AndOpensEverySettingsSection()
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
                Assert.NotNull(window.Icon);
                Assert.NotNull(window.FindControl<Image>("BrandIcon")!.Source);
                var send = Assert.Single(window.GetVisualDescendants().OfType<Button>(), b => b.Command == vm.Chat.SendCommand);
                var icon = Assert.Single(send.GetVisualDescendants().OfType<global::Avalonia.Controls.Shapes.Path>());
                Assert.Same(Icons.Send, icon.Data);
                Assert.NotNull(icon.Stroke);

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
                    [DrawerSection.Memory] = typeof(EnvironmentView),
                    [DrawerSection.Cache] = typeof(EnvironmentView),
                    [DrawerSection.Sandbox] = typeof(EnvironmentView),
                    [DrawerSection.Logs] = typeof(EnvironmentView),
                    [DrawerSection.Theme] = typeof(ThemeView),
                    [DrawerSection.Models] = typeof(ModelsView),
                    [DrawerSection.Sessions] = typeof(SessionsView),
                    [DrawerSection.Mcp] = typeof(McpView),
                    [DrawerSection.Skills] = typeof(SkillsView),
                    [DrawerSection.Agents] = typeof(AgentsView),
                    [DrawerSection.Voice] = typeof(VoiceView),
                    [DrawerSection.Environment] = typeof(EnvironmentView),
                };

                Assert.Equal(12, vm.NavigationItems.Count);
                Assert.Equal(256, drawer.OpenPaneLength);
                Assert.Equal(76, drawer.CompactPaneLength);
                Assert.Contains(window.GetVisualDescendants(), v => v is ChatView);
                Assert.DoesNotContain(vm.NavigationItems, item => item.Section == DrawerSection.Chat);
                Assert.Same(vm.NewSessionCommand, window.FindControl<Button>("NewSessionButton")!.Command);
                window.FindControl<Button>("SettingsButton")!.Command!.Execute(null);
                Dispatcher.UIThread.RunJobs();
                Assert.True(vm.IsSettingsOpen);
                Assert.False(vm.IsHooksPanelVisible);
                Assert.Equal(DrawerSection.Environment, vm.SelectedNavItem.Section);
                Assert.Equal(new[] { "Режим и промпт", "Модели", "Память", "Кэширование", "MCP",
                    "Скиллы", "Агенты", "Песочница", "Хуки и логи", "Сессии", "Голос", "Тема" },
                    vm.NavigationItems.Select(item => item.Title));
                foreach (var nav in vm.NavigationItems)
                {
                    vm.SelectSectionCommand.Execute(nav);
                    Dispatcher.UIThread.RunJobs();
                    window.UpdateLayout();
                    Assert.Equal("Настройки", vm.ActiveSectionTitle);
                    Assert.Equal(nav.Title, window.FindControl<TextBlock>("SettingsHeading")!.Text);
                    Assert.True(nav.IsSelected);
                    var viewType = expectedViews[nav.Section];
                    Assert.Contains(window.GetVisualDescendants(), v => v.GetType() == viewType);
                }

                vm.ToggleSettingsCommand.Execute(null);
                Dispatcher.UIThread.RunJobs();
                Assert.False(vm.IsSettingsOpen);
                Assert.False(vm.IsHooksPanelVisible);
                Assert.Same(vm.Chat, vm.CurrentSectionViewModel);
                window.Width = 1024;
                Dispatcher.UIThread.RunJobs();
                Assert.False(drawer.IsPaneOpen);
                Assert.Equal(SplitViewDisplayMode.CompactOverlay, drawer.DisplayMode);

                // На узком экране панель выезжает поверх содержимого.
                window.Width = 640;
                window.Height = 400;
                Dispatcher.UIThread.RunJobs();
                var compactFrame = window.CaptureRenderedFrame();
                Assert.NotNull(compactFrame);
                Assert.Equal(SplitViewDisplayMode.Overlay, drawer.DisplayMode);
                Assert.True(icon.IsEffectivelyVisible);
                Assert.True(icon.Bounds.Width > 0);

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
                    "Все 11 разделов настроек, токены Swiss Editorial и оба режима освещения готовы к работе.",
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
                vm.SelectSection(DrawerSection.Environment);
                Capture("settings-light.png");
                vm.SetThemeMode(ThemeMode.Dark);
                Capture("settings-dark.png");
                foreach (var section in vm.NavigationItems)
                {
                    vm.SelectSection(section.Section);
                    Capture($"settings-{section.Section}.png");
                }

                vm.SelectSection(DrawerSection.Chat);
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

                // Сохраняем рядом длинную подпись, клавиатурный фокус и недоступную кнопку.
                vm.SelectSection(DrawerSection.Skills);
                Dispatcher.UIThread.RunJobs();
                var skills = Assert.Single(window.GetVisualDescendants().OfType<SkillsView>());
                skills.FindControl<Button>("ToggleSkillInstallerButton")!.Focus(NavigationMethod.Tab);
                var refresh = Assert.Single(skills.GetVisualDescendants().OfType<Button>(), b => b.Tag == Icons.Refresh);
                refresh.IsEnabled = false;
                Capture("09-skills-compact-640x400.png");

                window.Close();
                return true;
            },
            TestContext.Current.CancellationToken);

        Assert.True(ok);
    }

    [Fact]
    public async Task Workflow_ShowsOneActiveCard_OpensBuilderAndRestoresTaskWithoutReplayingModel()
    {
        var ok = await Session.Dispatch(
            async () =>
            {
                using var ws = new TestWorkspace(workflowEnabled: true);
                var client = new ScriptedChatClient();
                client.EnqueueReply("""
                    # Восстановление диалога

                    Сохранить текущий вопрос при закрытии окна.

                    - **История** — показать предыдущие вопросы и ответы.
                    - **Продолжение** — вернуть пользователя к открытому вопросу.
                    - **Проверка** — повторно открыть чат и убедиться, что ответ отправляется один раз.
                    """);
                await using var vm = await CreateInitializedViewModelAsync(ws, client, new TestSpeechOutput());
                vm.Chat.PlayCompletionBeep = false;
                var window = new MainWindow { DataContext = vm, Width = 1200, Height = 750 };
                window.Show();
                Dispatcher.UIThread.RunJobs();

                void Capture(string name)
                {
                    if (Environment.GetEnvironmentVariable("FREEHAND_UI_RENDER_DIR") is not { Length: > 0 } dir)
                    {
                        return;
                    }

                    window.UpdateLayout();
                    using var frame = window.CaptureRenderedFrame();
                    Assert.NotNull(frame);
                    Directory.CreateDirectory(dir);
                    frame.Save(Path.Combine(dir, name + ".png"), PngBitmapEncoderOptions.Default);
                }

                Assert.Contains(vm.Chat.Messages, m => m.Body.Contains("9 этапов в Harness") && m.Body.Contains("/skill-builder"));

                await vm.Chat.SubmitPromptAsync("Восстановить вопрос после закрытия окна.");
                Dispatcher.UIThread.RunJobs();
                var first = Assert.IsType<WorkflowCard>(vm.Chat.CurrentWorkflow);
                Assert.True(first.IsActive);
                Assert.Contains("Сохранить текущий вопрос", first.Text);
                Assert.DoesNotContain("/approve", first.Text);
                Assert.DoesNotContain("/return", first.Text);
                var planView = Assert.Single(window.GetVisualDescendants().OfType<MarkdownMessageView>(),
                    view => view.IsEffectivelyVisible && view.Markdown == first.Text);
                Assert.DoesNotContain(planView.GetVisualDescendants().OfType<SelectableTextBlock>(),
                    block => block.Text?.Contains("**") == true);
                Capture("workflow-plan");
                Assert.False(vm.Chat.IsBusy);
                Assert.True(vm.Chat.SendCommand.CanExecute(null));
                Assert.Equal(12, vm.NavigationItems.Count);
                var approve = Assert.Single(first.Actions, a => a.Command == "/approve");
                var returnAction = Assert.Single(first.Actions, a => a.Command.Trim() == "/return");
                await returnAction.Invoke.ExecuteAsync(null);
                Assert.True(first.ShowComment);
                Assert.False(first.ReturnCommand.CanExecute(null));
                first.Comment = "Уточните условия сохранения.";
                Assert.True(first.ReturnCommand.CanExecute(null));
                first.CancelCommentCommand.Execute(null);
                Assert.False(first.ShowComment);
                var requestCount = client.Requests.Count;
                Assert.True(requestCount > 0);

                vm.SelectSection(DrawerSection.Skills);
                Dispatcher.UIThread.RunJobs();
                var view = Assert.Single(window.GetVisualDescendants().OfType<SkillsView>());
                Assert.True(view.FindControl<Button>("SkillBuilderButton")!.IsEffectivelyVisible);
                Capture("workflow-skills");
                await vm.Skills.OpenBuilderCommand.ExecuteAsync(null);
                Dispatcher.UIThread.RunJobs();
                Assert.Equal(DrawerSection.Chat, vm.SelectedNavItem.Section);
                Assert.True(vm.Chat.CurrentWorkflow!.Snapshot.IsBuilder);
                Assert.DoesNotContain("/cancel", vm.Chat.CurrentWorkflow.Text);
                Capture("workflow-builder");
                Assert.False(first.IsActive);
                Assert.False(approve.Invoke.CanExecute(null));
                await approve.Invoke.ExecuteAsync(null);
                Assert.True(vm.Chat.CurrentWorkflow.Snapshot.IsBuilder);
                var create = Assert.Single(vm.Chat.CurrentWorkflow.Actions, a => a.Command == "новое");
                await create.Invoke.ExecuteAsync(null);
                Assert.DoesNotContain("/edit", vm.Chat.CurrentWorkflow!.Text);
                Assert.DoesNotContain("/cancel", vm.Chat.CurrentWorkflow.Text);
                var close = Assert.Single(vm.Chat.CurrentWorkflow.Actions, a => a.Command == "/cancel");
                await close.Invoke.ExecuteAsync(null);
                vm.Chat.RestoreWorkflow();
                vm.Chat.RestoreWorkflow();
                Dispatcher.UIThread.RunJobs();
                Assert.Equal(first.Snapshot.RequestId, vm.Chat.CurrentWorkflow!.Snapshot.RequestId);
                Assert.Single(vm.Chat.Messages, item => item.Workflow?.IsActive == true);
                Assert.Equal(requestCount, client.Requests.Count);
                var chat = Assert.Single(window.GetVisualDescendants().OfType<ChatView>());
                Assert.True(chat.FindControl<TextBox>("PromptInputBox")!.IsFocused);
                await vm.SwitchWorkingDirectoryAsync(ws.AltWorkdir);
                Assert.Null(vm.Chat.CurrentWorkflow);
                await vm.SwitchWorkingDirectoryAsync(ws.Workdir);
                Assert.Equal(first.Snapshot.RequestId, vm.Chat.CurrentWorkflow!.Snapshot.RequestId);
                Assert.Equal(requestCount, client.Requests.Count);
                window.Close();
                return true;
            },
            TestContext.Current.CancellationToken);

        Assert.True(ok);
    }

    [Fact]
    public async Task Interview_EditPreviousAnswer_PreservesDraftAndAdvancesOnPlainReply()
    {
        var ok = await Session.Dispatch(
            async () =>
            {
                using var ws = new TestWorkspace(workflowEnabled: true);
                var client = new ScriptedChatClient();
                client.EnqueueReply("Уточнить платформу и действия игрока.");
                client.EnqueueReply("""{"next":"platform","questions":[{"key":"platform","text":"Где запускать игру?","options":["Веб-версия","На компьютере"]}]}""");
                client.EnqueueReply("""{"next":"gameplay","text":"Какие действия нужны игроку?"}""");
                client.EnqueueReply("""{"next":"acceptance"}""");
                client.EnqueueReply("""{"next":"acceptance"}""");
                await using var vm = await CreateInitializedViewModelAsync(ws, client);
                vm.Chat.PlayCompletionBeep = false;
                var window = new MainWindow { DataContext = vm, Width = 900, Height = 620 };
                window.Show();
                await vm.Chat.SubmitPromptAsync("Создай игру про клетки");
                await vm.Chat.RunWorkflowAsync("/approve");
                Dispatcher.UIThread.RunJobs();
                var previous = vm.Chat.CurrentWorkflow!;
                var choice = Assert.Single(window.GetVisualDescendants().OfType<Button>(),
                    b => b.IsEffectivelyVisible && b.DataContext is WorkflowAction { Label: "Веб-версия" });
                var option = (WorkflowAction)choice.DataContext!;
                var pending = option.Invoke.ExecuteAsync(null);
                Assert.False(previous.IsActive);
                Assert.Null(previous.VisibleActions);
                await option.Invoke.ExecuteAsync(null);
                await pending;
                Dispatcher.UIThread.RunJobs();
                Assert.Single(vm.Chat.Messages, message => message.IsUser && message.Body == "Веб-версия");
                Assert.DoesNotContain(window.GetVisualDescendants().OfType<Button>(),
                    b => b.DataContext is WorkflowAction a && previous.Actions.Contains(a));
                Assert.Contains("[gameplay]", vm.Chat.CurrentWorkflow!.Text);
                await vm.Chat.SubmitPromptAsync("Выбор предоставляю тебе. Нужны макроорганизмы.");
                var card = Assert.IsType<WorkflowCard>(vm.Chat.CurrentWorkflow);
                Assert.Contains("[acceptance]", card.Text);
                const string draft = "Две клетки образуют макроорганизм";
                vm.Chat.InputText = draft;
                Dispatcher.UIThread.RunJobs();
                var edit = Assert.Single(window.GetVisualDescendants().OfType<Button>(),
                    b => b.IsEffectivelyVisible && b.DataContext is WorkflowAction { Command: "/edit " });
                edit.Focus();
                window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, "Enter");
                Dispatcher.UIThread.RunJobs();
                Assert.Equal(draft, vm.Chat.InputText);
                var picker = Assert.Single(window.GetVisualDescendants().OfType<ComboBox>(),
                    b => b.DataContext == card && b.IsEffectivelyVisible);
                var input = Assert.Single(window.GetVisualDescendants().OfType<TextBox>(),
                    b => b.DataContext == card && b.IsEffectivelyVisible);
                Assert.True(input.IsFocused);
                var answers = card.Snapshot.EditableAnswers!;
                picker.SelectedIndex = answers.ToList().FindIndex(a => a.Key == "gameplay");
                Assert.StartsWith("Выбор предоставляю", input.Text);
                picker.SelectedIndex = answers.ToList().FindIndex(a => a.Key == "platform");
                Assert.Equal("Веб-версия", input.Text);
                input.Text = "Отменённое изменение";
                card.CancelEditCommand.Execute(null);
                Assert.Equal(draft, vm.Chat.InputText);
                await Assert.Single(card.Actions, a => a.Command == "/edit ").Invoke.ExecuteAsync(null);
                picker.SelectedIndex = answers.ToList().FindIndex(a => a.Key == "platform");
                Assert.Equal("Веб-версия", input.Text);
                Assert.False(card.SaveAnswerCommand.CanExecute(null));
                input.Text = " ";
                Assert.False(card.SaveAnswerCommand.CanExecute(null));
                input.Text = "На компьютере";
                Assert.True(card.SaveAnswerCommand.CanExecute(null));
                if (Environment.GetEnvironmentVariable("FREEHAND_UI_RENDER_DIR") is { Length: > 0 } dir)
                {
                    Dispatcher.UIThread.RunJobs();
                    window.UpdateLayout();
                    using var frame = window.CaptureRenderedFrame();
                    Assert.NotNull(frame);
                    Directory.CreateDirectory(dir);
                    frame.Save(Path.Combine(dir, "workflow-edit-answer.png"), PngBitmapEncoderOptions.Default);
                }

                await card.SaveAnswerCommand.ExecuteAsync(null);
                Assert.False(card.IsActive);
                Assert.False(card.SaveAnswerCommand.CanExecute(null));
                await card.SaveAnswerCommand.ExecuteAsync(null);
                Assert.Equal(draft, vm.Chat.InputText);
                Assert.DoesNotContain(vm.Chat.Messages, m => m.IsUser && m.Body.Contains("/edit"));
                Assert.Contains("[acceptance]", vm.Chat.CurrentWorkflow!.Text);
                await vm.Chat.SendCommand.ExecuteAsync(null);
                var summary = vm.Chat.CurrentWorkflow!.Text;
                Assert.Contains("Решения интервью", summary);
                Assert.Contains("На компьютере", summary);
                Assert.Contains("Выбор предоставляю", summary);
                Assert.Contains(draft, summary);
                Assert.DoesNotContain("Отменённое изменение", summary);
                window.Close();
                return true;
            },
            TestContext.Current.CancellationToken);

        Assert.True(ok);
    }

    [Fact]
    public async Task Workflow_LongDecision_RendersInBothThemesAndCompactWindow_WithKeyboardActions()
    {
        var ok = await Session.Dispatch(
            async () =>
            {
                using var ws = new TestWorkspace(workflowEnabled: true);
                await using var vm = await CreateInitializedViewModelAsync(ws, new ScriptedChatClient());
                var window = new MainWindow { DataContext = vm };
                window.Show();
                Dispatcher.UIThread.RunJobs();
                vm.Chat.Messages.Clear();
                var document = "# Проверка требований\n\n" + string.Join("\n", Enumerable.Range(1, 60).Select(i =>
                    $"- **Требование {i}**. После перезапуска сохраняются ответы и номер текущего вопроса."));
                var snapshot = new WorkflowSnapshot("run-a", "ask-a", "Проверка спецификации", "Верификатор", document,
                    [new("Утвердить спецификацию и перейти к плану реализации", "/approve"), new("Вернуть автору", "/return "), new("Остановить", "/stop")],
                    StageNumber: 5, SpeechText: document);
                var decisions = new List<string>();
                var card = new WorkflowCard(snapshot, input =>
                {
                    decisions.Add(input);
                    return Task.CompletedTask;
                });
                vm.Chat.Messages.Add(new ChatMessageItem(ChatMessageKind.Workflow, snapshot.Stage, document) { Workflow = card });
                var renderDir = Environment.GetEnvironmentVariable("FREEHAND_UI_RENDER_DIR");
                foreach (var mode in new[] { ThemeMode.Light, ThemeMode.Dark })
                {
                    vm.SetThemeMode(mode);
                    foreach (var size in new[] { (1200, 750), (640, 400) })
                    {
                        window.Width = size.Item1;
                        window.Height = size.Item2;
                        vm.IsDrawerOpen = size.Item1 > 760;
                        Dispatcher.UIThread.RunJobs();
                        window.UpdateLayout();
                        var chat = Assert.Single(window.GetVisualDescendants().OfType<ChatView>());
                        chat.FindControl<ScrollViewer>("MessagesScroll")!.ScrollToEnd();
                        Dispatcher.UIThread.RunJobs();
                        window.UpdateLayout();
                        using var frame = window.CaptureRenderedFrame();
                        Assert.NotNull(frame);
                        if (!string.IsNullOrWhiteSpace(renderDir))
                        {
                            Directory.CreateDirectory(renderDir);
                            frame.Save(Path.Combine(renderDir, $"workflow-{mode}-{size.Item1}.png"), PngBitmapEncoderOptions.Default);
                        }

                        var buttons = chat.GetVisualDescendants().OfType<Button>().Where(b => b.DataContext is WorkflowAction).ToList();
                        var feed = chat.FindControl<ScrollViewer>("MessagesScroll")!;
                        Assert.True(feed.Extent.Height > feed.Viewport.Height);
                        var markdown = Assert.Single(chat.GetVisualDescendants().OfType<MarkdownMessageView>(),
                            view => view.Markdown == document && view.IsEffectivelyVisible);
                        Assert.Same(feed, markdown.FindAncestorOfType<ScrollViewer>());
                        Assert.Equal(new Thickness(0, 1, 0, 0), markdown.FindAncestorOfType<Border>()!.BorderThickness);
                        var pinnedTitle = chat.FindControl<Border>("PinnedTitle")!;
                        Assert.False(pinnedTitle.IsEffectivelyVisible);
                        Assert.Equal(3, buttons.Count);
                        foreach (var button in buttons)
                        {
                            Assert.True(button.IsEffectivelyVisible && button.IsEnabled);
                            var position = button.TranslatePoint(default, window);
                            Assert.NotNull(position);
                            Assert.InRange(position.Value.X + button.Bounds.Width, 1, window.Bounds.Width);
                            Assert.InRange(position.Value.Y + button.Bounds.Height, 1, window.Bounds.Height);
                        }

                        buttons[0].Focus();
                        feed.ScrollToHome();
                        Dispatcher.UIThread.RunJobs();
                        window.UpdateLayout();
                        Assert.True(pinnedTitle.IsEffectivelyVisible);
                        Assert.True(buttons[0].IsFocused);
                        Assert.Equal(buttons, chat.GetVisualDescendants().OfType<Button>()
                            .Where(b => b.IsEffectivelyVisible && b.DataContext is WorkflowAction));
                        using var pinnedFrame = window.CaptureRenderedFrame();
                        if (!string.IsNullOrWhiteSpace(renderDir))
                            pinnedFrame!.Save(Path.Combine(renderDir, $"pinned-{mode}-{size.Item1}.png"), PngBitmapEncoderOptions.Default);
                        feed.ScrollToEnd();
                        Dispatcher.UIThread.RunJobs();
                        window.UpdateLayout();
                        Assert.False(pinnedTitle.IsEffectivelyVisible);
                    }
                }

                var returnButton = Assert.Single(window.GetVisualDescendants().OfType<Button>(),
                    b => b.DataContext is WorkflowAction { Command: "/return " });
                returnButton.Focus();
                window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, "Enter");
                Dispatcher.UIThread.RunJobs();
                Assert.True(card.ShowComment);
                Assert.Equal(3, card.ReturnIndex);
                Assert.Equal(5, card.ReturnStages.Count);
                var comment = Assert.Single(window.GetVisualDescendants().OfType<TextBox>(), t => t.Name == "WorkflowComment" && t.DataContext == card);
                Assert.True(comment.IsFocused);
                var target = Assert.Single(window.GetVisualDescendants().OfType<ComboBox>(),
                    t => t.DataContext == card && t.IsEffectivelyVisible);
                target.SelectedIndex = 1;
                card.Comment = "Покажите проверку на двух клиентах.";
                await card.ReturnCommand.ExecuteAsync(null);
                Assert.Equal(["/return 2 Покажите проверку на двух клиентах."], decisions);
                window.Close();
                return true;
            },
            TestContext.Current.CancellationToken);

        Assert.True(ok);
    }

    [Fact]
    public async Task WorkflowSpeech_QuestionsAreSilentUntilPressed_AndHistoryCanReplayWithoutChangingInterview()
    {
        var ok = await Session.Dispatch(
            async () =>
            {
                using var ws = new TestWorkspace(workflowEnabled: true);
                var output = new TestSpeechOutput();
                var client = new ScriptedChatClient();
                client.EnqueueReply("План работы над игрой");
                client.EnqueueReply("""{"next":"gameplay","text":"Какие действия нужны игроку?"}""");
                client.EnqueueReply("""{"next":"acceptance"}""");
                await using var vm = await CreateInitializedViewModelAsync(ws, client, output);
                vm.Chat.PlayCompletionBeep = false;
                var window = new MainWindow { DataContext = vm, Width = 1100, Height = 760 };
                window.Show();
                await vm.Chat.SubmitPromptAsync("Создай игру про клетки");
                var plan = vm.Chat.Messages.Last(m => m.IsWorkflow);
                Assert.Empty(output.Calls);
                await vm.Chat.RunWorkflowAsync("/approve");
                Dispatcher.UIThread.RunJobs();

                var chat = Assert.Single(window.GetVisualDescendants().OfType<ChatView>());
                Assert.Null(chat.FindControl<CheckBox>("AutoSpeakQuestionsBox"));
                Assert.Null(chat.FindControl<ContentControl>("QuestionSpeech"));
                Assert.True(chat.FindControl<TextBox>("PromptInputBox")!.IsFocused);
                var question = vm.Chat.Messages.Last(m => m.IsWorkflow);
                Assert.Empty(output.Calls);
                Assert.False(vm.Chat.IsBusy);
                vm.Chat.InputText = "Черновик ответа";
                var requestId = vm.Chat.CurrentWorkflow!.Snapshot.RequestId;
                Button SpeechButton(ChatMessageItem item)
                {
                    var button = Assert.Single(chat.GetVisualDescendants().OfType<Button>(),
                        b => b.Name == "SpeechButton" && b.DataContext == item && b.IsEffectivelyVisible);
                    Assert.Contains(button.GetVisualAncestors(),
                        parent => parent is Border { Name: "MessageRow" } card && card.DataContext == item);
                    Assert.IsType<Viewbox>(button.Content);
                    return button;
                }
                string? SpeechName(ChatMessageItem item) => AutomationProperties.GetName(SpeechButton(item));
                void PressSpeech(ChatMessageItem item)
                {
                    var button = SpeechButton(item);
                    Assert.True(button.IsEnabled);
                    button.Focus();
                    window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, "Enter");
                    Dispatcher.UIThread.RunJobs();
                }

                Assert.Equal("Озвучить", SpeechName(question));
                Assert.Equal("Озвучить", SpeechName(plan));
                if (Environment.GetEnvironmentVariable("FREEHAND_UI_RENDER_DIR") is { Length: > 0 } dir)
                {
                    window.UpdateLayout();
                    using var frame = window.CaptureRenderedFrame();
                    Assert.NotNull(frame);
                    Directory.CreateDirectory(dir);
                    frame.Save(Path.Combine(dir, "workflow-speech.png"), PngBitmapEncoderOptions.Default);
                }

                PressSpeech(question);
                var call = Assert.Single(output.Calls);
                Assert.Equal("[gameplay] Какие действия нужны игроку?", call.Text);
                Assert.Equal("Остановить звук", SpeechName(question));
                Assert.False(vm.Chat.IsBusy);
                PressSpeech(question);
                Assert.True(call.Token.IsCancellationRequested);
                Assert.Equal("Озвучить", SpeechName(question));
                PressSpeech(question);
                Assert.Equal(call.Text, output.Calls[1].Text);
                Assert.False(plan.Workflow!.IsActive);
                PressSpeech(plan);
                Assert.True(output.Calls[1].Token.IsCancellationRequested);
                Assert.StartsWith("План работы над игрой", output.Calls[2].Text);
                Assert.Equal(plan.Workflow.Snapshot.SpeechText, output.Calls[2].Text);
                Assert.DoesNotContain("/approve", output.Calls[2].Text);
                Assert.DoesNotContain("токенов", output.Calls[2].Text);
                Assert.Equal(requestId, vm.Chat.CurrentWorkflow!.Snapshot.RequestId);
                Assert.Equal("Черновик ответа", vm.Chat.InputText);
                vm.Chat.RestoreWorkflow();
                Dispatcher.UIThread.RunJobs();
                Assert.True(output.Calls[2].Token.IsCancellationRequested);
                Assert.Equal(3, output.Calls.Count);
                var restored = vm.Chat.Messages.Last(m => m.IsWorkflow);
                Assert.Equal("Озвучить", SpeechName(restored));
                await vm.Chat.SendCommand.ExecuteAsync(null);
                Dispatcher.UIThread.RunJobs();
                Assert.Contains("[acceptance]", vm.Chat.CurrentWorkflow!.Text);
                Assert.Equal(3, output.Calls.Count);
                var next = vm.Chat.Messages.Last(m => m.IsWorkflow);
                Assert.False(restored.Workflow!.IsActive);
                Assert.True(restored.IsExpanded);
                var collapse = Assert.Single(chat.GetVisualDescendants().OfType<Button>(),
                    b => b.Name == "ToggleMessage" && b.DataContext == restored);
                collapse.Focus();
                window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, "Enter");
                Dispatcher.UIThread.RunJobs();
                Assert.False(restored.IsExpanded);
                Assert.Equal("Озвучить", SpeechName(restored));
                restored.IsExpanded = true;
                Dispatcher.UIThread.RunJobs();
                Assert.DoesNotContain(chat.GetVisualDescendants().OfType<Button>(),
                    b => b.DataContext is WorkflowAction a && restored.Workflow.Actions.Contains(a));
                Assert.Equal("Озвучить", SpeechName(next));
                Assert.Equal("Озвучить", SpeechName(restored));
                PressSpeech(next);
                Assert.Contains("[acceptance]", output.Calls[3].Text);
                await vm.Chat.SubmitPromptAsync("Клетки образуют организм");
                Dispatcher.UIThread.RunJobs();
                Assert.True(output.Calls[3].Token.IsCancellationRequested);
                Assert.Equal(4, output.Calls.Count);
                Assert.Contains("Решения интервью", vm.Chat.CurrentWorkflow!.Text);
                Assert.Equal("Озвучить", SpeechName(vm.Chat.Messages.Last(m => m.IsWorkflow)));
                var sessionId = vm.Runtime!.CurrentSessionName;
                await vm.NewSessionCommand.ExecuteAsync(null);
                await vm.SelectChatSessionCommand.ExecuteAsync(vm.ChatSessions.Single(s => s.SessionId == sessionId));
                Dispatcher.UIThread.RunJobs();
                var answered = Assert.Single(vm.Chat.Messages, item => item.Workflow?.Snapshot.RequestId == requestId);
                Assert.True(answered.IsExpanded);
                Assert.False(answered.Workflow!.IsActive);
                Assert.Empty(answered.Workflow.Actions);
                Assert.Equal("Озвучить", SpeechName(answered));
                Assert.Single(vm.Chat.Messages, item => item.IsUser && item.Body == "Черновик ответа");
                Assert.Single(vm.Chat.Messages, item => item.Workflow?.IsActive == true);
                if (Environment.GetEnvironmentVariable("FREEHAND_UI_RENDER_DIR") is { Length: > 0 } historyDir)
                {
                    window.UpdateLayout();
                    using var frame = window.CaptureRenderedFrame();
                    frame!.Save(Path.Combine(historyDir, "workflow-history.png"), PngBitmapEncoderOptions.Default);
                }
                window.Close();
                return true;
            },
            TestContext.Current.CancellationToken);

        Assert.True(ok);
    }

    [Fact]
    public async Task AssistantSpeech_ShowsLocalErrorAllowsRetryAndStopsOnNavigationAndClose()
    {
        var ok = await Session.Dispatch(
            async () =>
            {
                using var ws = new TestWorkspace();
                var output = new TestSpeechOutput { Fail = true };
                await using var vm = await CreateInitializedViewModelAsync(ws, new ScriptedChatClient(), output);
                var window = new MainWindow { DataContext = vm, Width = 1000, Height = 750 };
                window.Show();
                vm.Chat.LoadSessionTranscript(new ChatSessionRecord("old", "Окно", ws.Root, ws.Workdir, DateTime.Now, DateTime.Now),
                    [new("user", "Вопрос"), new("assistant", "Ответ", "Скрытые рассуждения")]);
                Dispatcher.UIThread.RunJobs();
                Assert.Empty(output.Calls);
                var message = Assert.Single(vm.Chat.Messages, m => m.IsAssistant);
                var button = Assert.Single(window.GetVisualDescendants().OfType<Button>(),
                    b => b.Name == "SpeechButton" && b.IsEffectivelyVisible);
                Assert.Same(message, button.CommandParameter);
                button.Command!.Execute(button.CommandParameter);
                Assert.Equal("Ответ", Assert.Single(output.Calls).Text);
                Assert.Contains("Устройство недоступно", message.SpeechError);
                Assert.False(message.IsSpeaking);
                Assert.DoesNotContain(vm.Chat.Messages, m => m.IsError);
                output.Fail = false;
                output.CompleteImmediately = true;
                vm.Chat.ToggleSpeechCommand.Execute(message);
                Assert.Null(message.SpeechError);
                Assert.False(message.IsSpeaking);
                output.CompleteImmediately = false;
                vm.Chat.ToggleSpeechCommand.Execute(message);
                Assert.True(message.IsSpeaking);
                vm.SelectSection(DrawerSection.Skills);
                Assert.True(output.Calls[2].Token.IsCancellationRequested);
                vm.SelectSection(DrawerSection.Chat);
                Dispatcher.UIThread.RunJobs();
                vm.Chat.ToggleSpeechCommand.Execute(message);
                Assert.True(message.IsSpeaking);
                window.Close();
                Assert.True(output.Calls[3].Token.IsCancellationRequested);
                return true;
            },
            TestContext.Current.CancellationToken);

        Assert.True(ok);
    }

    [Fact]
    public async Task Skills_DeleteAsksForConfirmationAndRemovesFolder()
    {
        await Session.Dispatch(
            async () =>
            {
                using var ws = new TestWorkspace();
                var folder = Path.Combine(ws.Home, "skills", "demo-skill");
                var external = Path.Combine(ws.Workdir, ".claude", "skills", "outer-skill");
                foreach (var dir in new[] { folder, external })
                {
                    Directory.CreateDirectory(dir);
                    File.WriteAllText(Path.Combine(dir, "SKILL.md"),
                        $"---\nname: {Path.GetFileName(dir)}\ndescription: Проверка удаления\n---\nШаги.\n");
                }

                await using var vm = await CreateInitializedViewModelAsync(ws, new ScriptedChatClient());
                vm.SetThemeMode(ThemeMode.Light);
                var window = new MainWindow { DataContext = vm, Width = 1200, Height = 900 };
                window.Show();
                vm.SelectSection(DrawerSection.Skills);
                Dispatcher.UIThread.RunJobs();
                var view = Assert.Single(window.GetVisualDescendants().OfType<SkillsView>());
                var delete = view.FindControl<Button>("DeleteSkillButton")!;
                var confirmation = view.FindControl<StackPanel>("DeleteSkillConfirmation")!;

                void Capture(string name)
                {
                    Dispatcher.UIThread.RunJobs();
                    if (Environment.GetEnvironmentVariable("FREEHAND_UI_RENDER_DIR") is not { Length: > 0 } dir)
                    {
                        return;
                    }

                    delete.BringIntoView();
                    confirmation.BringIntoView();
                    window.UpdateLayout();
                    Dispatcher.UIThread.RunJobs();
                    using var frame = window.CaptureRenderedFrame();
                    Assert.NotNull(frame);
                    Directory.CreateDirectory(dir);
                    frame.Save(Path.Combine(dir, name + ".png"), PngBitmapEncoderOptions.Default);
                }

                vm.Skills.SelectedSkill = vm.Skills.Skills.Single(s => s.Name == "outer-skill");
                Dispatcher.UIThread.RunJobs();
                Assert.False(delete.IsEffectivelyEnabled);
                Assert.Equal("Скилл из внешней папки — удалите его там", ToolTip.GetTip(delete));
                Capture("skill-delete-external");

                vm.Skills.SelectedSkill = vm.Skills.Skills.Single(s => s.Name == "demo-skill");
                Dispatcher.UIThread.RunJobs();
                Assert.True(delete.IsEffectivelyEnabled);
                Assert.False(confirmation.IsEffectivelyVisible);
                Capture("skill-delete-before");

                delete.Command!.Execute(null);
                Dispatcher.UIThread.RunJobs();
                Assert.True(confirmation.IsEffectivelyVisible);
                Assert.False(delete.IsEffectivelyVisible);
                Assert.Contains(folder, vm.Skills.DeleteConfirmationText);
                Capture("skill-delete-confirm");

                // Выбор другого скилла закрывает подтверждение и ничего не удаляет.
                vm.Skills.SelectedSkill = vm.Skills.Skills.Single(s => s.Name == "outer-skill");
                Assert.False(vm.Skills.IsConfirmingDelete);
                vm.Skills.SelectedSkill = vm.Skills.Skills.Single(s => s.Name == "demo-skill");
                vm.Skills.DeleteSkillCommand.Execute(null);
                vm.Skills.CancelDeleteCommand.Execute(null);
                Assert.False(vm.Skills.IsConfirmingDelete);
                Assert.True(Directory.Exists(folder));

                var changed = 0;
                vm.Skills.SkillsChanged += () => changed++;
                vm.Skills.DeleteSkillCommand.Execute(null);
                vm.Skills.ConfirmDeleteCommand.Execute(null);
                Dispatcher.UIThread.RunJobs();
                Assert.False(Directory.Exists(folder));
                Assert.DoesNotContain(vm.Skills.Skills, s => s.Name == "demo-skill");
                Assert.False(vm.Skills.IsConfirmingDelete);
                Assert.Equal(1, changed);

                window.Close();
                return true;
            },
            TestContext.Current.CancellationToken);
    }

    private static async Task<MainWindowViewModel> CreateInitializedViewModelAsync(TestWorkspace ws, ScriptedChatClient client,
        TestSpeechOutput? speechOutput = null)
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
            enableVoice: false,
            speechOutput: speechOutput);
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
