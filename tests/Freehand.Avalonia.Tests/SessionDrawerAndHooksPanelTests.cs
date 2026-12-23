using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Layout;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Freehand.Agents.Avalonia.Models;
using Freehand.Agents.Avalonia.ViewModels;
using Freehand.Agents.Avalonia.Views;
using Freehand.Agents.Host;
using Microsoft.Extensions.AI;
using Xunit;

namespace Freehand.Avalonia.Tests;

/// <summary>Тесты кнопки папки в шапке, дочерних сессий чата с собственной папкой и правой панели хуков с детализацией.</summary>
public sealed class SessionDrawerAndHooksPanelTests
{
    private static HeadlessUnitTestSession Session =>
        HeadlessUnitTestSession.GetOrStartForAssembly(typeof(SessionDrawerAndHooksPanelTests).Assembly);

    [Fact]
    public async Task Workflow_ChildSessionsKeepSeparatePendingRequestsAndRestoreFocus()
    {
        var ok = await Session.Dispatch(
            async () =>
            {
                using var ws = new TestWorkspace(workflowEnabled: true);
                var client = new ScriptedChatClient();
                client.EnqueueReply("План первой задачи.");
                client.EnqueueReply("План второй задачи.");
                var options = new FreehandStartupOptions
                {
                    WorkingDirectory = ws.Workdir,
                    NoMcp = true,
                    NoMemory = true,
                    NoHooks = true,
                };
                await using var vm = new MainWindowViewModel(
                    options, ws.ConfigDir, chatClientFactory: _ => client, enableVoice: false);
                await vm.InitializeAsync();
                var window = new MainWindow { DataContext = vm };
                window.Show();
                Dispatcher.UIThread.RunJobs();
                try
                {
                    var first = vm.Runtime!.CurrentSessionName;
                    await vm.Chat.SubmitPromptAsync("Первая задача");
                    var firstCard = Assert.IsType<WorkflowCard>(vm.Chat.CurrentWorkflow);
                    await vm.NewSessionCommand.ExecuteAsync(null);
                    Assert.Null(vm.Chat.CurrentWorkflow);
                    Assert.False(firstCard.IsActive);
                    var second = vm.Runtime.CurrentSessionName;
                    await vm.Chat.SubmitPromptAsync("Вторая задача");
                    var secondCard = Assert.IsType<WorkflowCard>(vm.Chat.CurrentWorkflow);
                    Assert.NotEqual(firstCard.Snapshot.RunId, secondCard.Snapshot.RunId);
                    foreach (var (session, card) in new[] { (first, firstCard), (second, secondCard) })
                    {
                        await vm.SelectChatSessionCommand.ExecuteAsync(vm.ChatSessions.Single(s => s.SessionId == session));
                        Dispatcher.UIThread.RunJobs();
                        Assert.Equal(card.Snapshot.RequestId, vm.Chat.CurrentWorkflow!.Snapshot.RequestId);
                        Assert.Single(vm.Chat.Messages, m => m.Workflow is { IsActive: true });
                        var chat = Assert.Single(window.GetVisualDescendants().OfType<ChatView>());
                        Assert.True(chat.FindControl<TextBox>("PromptInputBox")!.IsFocused);
                    }

                    var stop = Assert.Single(vm.Chat.CurrentWorkflow!.Actions, a => a.Command == "/stop");
                    await Task.WhenAll(stop.Invoke.ExecuteAsync(null), stop.Invoke.ExecuteAsync(null));
                    Assert.Null(vm.Chat.CurrentWorkflow);
                    Assert.Single(vm.Chat.Messages, m => m.Workflow?.Snapshot.Completed == true);
                    Assert.Equal(2, client.Requests.Count);
                }
                finally
                {
                    window.Close();
                    Dispatcher.UIThread.RunJobs();
                }

                return true;
            },
            TestContext.Current.CancellationToken);
        Assert.True(ok);
    }

    [Fact]
    public async Task TopBarFolderButton_FormatsTwoLevels_AndSwitchesActiveSessionWorkingDirectory()
    {
        var ok = await Session.Dispatch(
            async () =>
            {
                using var ws = new IsolatedWorkspace();
                var deepDir = Path.Combine(ws.Workdir, "bin", "Debug", "net11.0");
                var otherDir = Path.Combine(ws.Workdir, "alpha", "beta");
                Directory.CreateDirectory(deepDir);
                Directory.CreateDirectory(otherDir);

                var options = new FreehandStartupOptions
                {
                    WorkingDirectory = deepDir,
                    NoMcp = true,
                    NoMemory = true,
                    NoHooks = true,
                };

                await using var vm = new MainWindowViewModel(
                    options,
                    ws.ConfigDir,
                    chatClientFactory: _ => new EchoScriptedClient(),
                    enableVoice: false,
                    dispatchOverride: action => action());
                await vm.InitializeAsync();

                Assert.False(vm.HasInitializationError);
                Assert.NotNull(vm.Runtime);
                Assert.Equal(Path.Combine("Debug", "net11.0"), vm.WorkingDirectoryShort);
                Assert.Equal(Path.GetFullPath(deepDir), vm.WorkingDirectoryFull);

                var window = new MainWindow { DataContext = vm };
                window.Show();
                Dispatcher.UIThread.RunJobs();

                try
                {
                    var folderBtn = window.FindControl<Button>("WorkingDirectoryButton");
                    Assert.NotNull(folderBtn);
                    Assert.True(folderBtn.IsVisible);

                    // Имитируем выбор новой папки через верхнюю кнопку.
                    vm.PickFolderHandler = () => Task.FromResult<string?>(otherDir);
                    await vm.ChangeWorkingDirectoryCommand.ExecuteAsync(null);
                    Dispatcher.UIThread.RunJobs();

                    Assert.Equal(Path.GetFullPath(otherDir), vm.Runtime.WorkingDirectory);
                    Assert.Equal(Path.Combine("alpha", "beta"), vm.WorkingDirectoryShort);

                    // Новая папка сохранилась в таблице chat_sessions за текущей сессией.
                    var stored = vm.Runtime.ChatSessions.Get(vm.Runtime.CurrentSessionName);
                    Assert.NotNull(stored);
                    Assert.Equal(Path.GetFullPath(otherDir), stored.WorkingDirectory);
                }
                finally
                {
                    window.Close();
                    Dispatcher.UIThread.RunJobs();
                }

                return true;
            },
            TestContext.Current.CancellationToken);

        Assert.True(ok);
    }

    [Fact]
    public async Task ChildSessions_KeepIndependentWorkingDirectories_AndRestoreMessagesOnSwitch()
    {
        var ok = await Session.Dispatch(
            async () =>
            {
                using var ws = new IsolatedWorkspace();
                var projA = Path.Combine(ws.Workdir, "org", "project-a");
                var projB = Path.Combine(ws.Workdir, "org", "project-b");
                Directory.CreateDirectory(projA);
                Directory.CreateDirectory(projB);

                var options = new FreehandStartupOptions
                {
                    WorkingDirectory = projA,
                    NoMcp = true,
                    NoMemory = true,
                    NoHooks = true,
                };

                await using var vm = new MainWindowViewModel(
                    options,
                    ws.ConfigDir,
                    chatClientFactory: _ => new EchoScriptedClient(),
                    enableVoice: false,
                    dispatchOverride: action => action());
                await vm.InitializeAsync();
                Assert.NotNull(vm.Runtime);

                var firstSessionId = vm.Runtime.CurrentSessionName;
                await vm.Chat.SubmitPromptAsync("Задача для проекта A");
                Assert.Contains(vm.Chat.Messages, m => m.Kind == ChatMessageKind.User && m.Body.Contains("Задача для проекта A"));
                Assert.Contains(vm.Chat.Messages, m => m.Kind == ChatMessageKind.Assistant && m.Body.Contains("Echo: Задача для проекта A"));

                // Создаём вторую дочернюю сессию и назначаем ей папку projB.
                await vm.NewSessionCommand.ExecuteAsync(null);
                var secondSessionId = vm.Runtime.CurrentSessionName;
                Assert.NotEqual(firstSessionId, secondSessionId);

                await vm.SwitchWorkingDirectoryAsync(projB);
                await vm.Chat.SubmitPromptAsync("Задача для проекта B");

                Assert.Equal(Path.GetFullPath(projB), vm.Runtime.WorkingDirectory);
                Assert.Equal(2, vm.ChatSessions.Count);

                var firstNav = vm.ChatSessions.Single(s => s.SessionId == firstSessionId);
                var secondNav = vm.ChatSessions.Single(s => s.SessionId == secondSessionId);
                Assert.Equal(Path.GetFullPath(projA), firstNav.WorkingDirectory);
                Assert.Equal(Path.GetFullPath(projB), secondNav.WorkingDirectory);
                Assert.Equal("Задача для проекта A", firstNav.Title);
                Assert.Equal("Задача для проекта B", secondNav.Title);

                // Переключаемся обратно на первую сессию через Drawer-команду.
                await vm.SelectChatSessionCommand.ExecuteAsync(firstNav);

                Assert.Equal(firstSessionId, vm.Runtime.CurrentSessionName);
                Assert.Equal(Path.GetFullPath(projA), vm.Runtime.WorkingDirectory);
                Assert.Equal(Path.Combine("org", "project-a"), vm.WorkingDirectoryShort);
                Assert.Contains(vm.Chat.Messages, m => m.Kind == ChatMessageKind.User && m.Body.Contains("Задача для проекта A"));
                Assert.Contains(vm.Chat.Messages, m => m.Kind == ChatMessageKind.Assistant && m.Body.Contains("Echo: Задача для проекта A"));
                Assert.DoesNotContain(vm.Chat.Messages, m => m.Body.Contains("Задача для проекта B"));

                return true;
            },
            TestContext.Current.CancellationToken);

        Assert.True(ok);
    }

    [Fact]
    public async Task RightHooksPanel_CollectsFiltersInspectsDetails_AndToggles()
    {
        var ok = await Session.Dispatch(
            async () =>
            {
                using var ws = new IsolatedWorkspace();
                var options = new FreehandStartupOptions
                {
                    WorkingDirectory = ws.Workdir,
                    NoMcp = true,
                    NoMemory = true,
                    NoHooks = true,
                };

                await using var vm = new MainWindowViewModel(
                    options,
                    ws.ConfigDir,
                    chatClientFactory: _ => new EchoScriptedClient(),
                    enableVoice: false,
                    dispatchOverride: action => action());
                await vm.InitializeAsync();

                var window = new MainWindow { DataContext = vm };
                window.Show();
                Dispatcher.UIThread.RunJobs();

                try
                {
                    var rightPanel = window.FindControl<HooksPanelView>("RightHooksPanel");
                    var toggleButton = window.FindControl<Button>("HooksPanelToggleButton");
                    Assert.NotNull(rightPanel);
                    Assert.NotNull(toggleButton);
                    Assert.False(vm.IsHooksPanelOpen);
                    Assert.False(rightPanel.IsVisible);
                    Assert.True(double.IsPositiveInfinity(rightPanel.MaxWidth));
                    Assert.Equal(HorizontalAlignment.Stretch, rightPanel.HorizontalAlignment);
                    Assert.Equal(VerticalAlignment.Stretch, rightPanel.VerticalAlignment);

                    var now = DateTime.Now;
                    vm.HooksPanel.AppendRecord(new HookEventRecord(
                        1, now, "input", "allow", false, "sess-1", "«Привет»", """{"user_input": "Привет"}""", "⚑ hook input"));
                    vm.HooksPanel.AppendRecord(new HookEventRecord(
                        2, now.AddMilliseconds(50), "pre_model_call", "allow", false, "sess-1", "qwen-test (2 сообщ.)", """{"model": "qwen-test", "messages": 2}""", "⚑ hook pre_model_call"));
                    vm.HooksPanel.AppendRecord(new HookEventRecord(
                        3, now.AddMilliseconds(100), "pre_tool_call", "allow", false, "sess-1", "bash (ls)", """{"tool_name": "bash", "tool_input": {"command": "ls"}}""", "⚑ hook pre_tool_call"));

                    Dispatcher.UIThread.RunJobs();

                    Assert.Equal(3, vm.HooksPanel.TotalCount);
                    Assert.Equal("Хуки (3)", vm.HooksPanel.HeaderBadgeText);
                    Assert.False(rightPanel.IsVisible);
                    toggleButton.Command!.Execute(null);
                    Dispatcher.UIThread.RunJobs();
                    Assert.True(vm.IsHooksPanelOpen);
                    Assert.True(rightPanel.IsVisible);
                    Assert.Equal(3, vm.HooksPanel.FilteredHooks.Count);

                    // Фильтрация по категории «Инструменты».
                    vm.HooksPanel.SelectedCategory = "Инструменты";
                    Assert.Single(vm.HooksPanel.FilteredHooks);
                    var toolHook = vm.HooksPanel.FilteredHooks[0];
                    Assert.Equal("pre_tool_call", toolHook.Point);

                    // Выбор хука открывает подробности и JSON.
                    vm.HooksPanel.SelectedHook = toolHook;
                    Dispatcher.UIThread.RunJobs();
                    Assert.True(vm.HooksPanel.HasSelectedHook);
                    Assert.Contains("\"tool_name\": \"bash\"", vm.HooksPanel.SelectedHook.PayloadJson);

                    var payloadBox = rightPanel.FindControl<TextBox>("HookPayloadBox");
                    Assert.NotNull(payloadBox);
                    Assert.Contains("\"tool_name\": \"bash\"", payloadBox.Text);

                    // Скрытие и повторное открытие правой панели хуков.
                    vm.ToggleHooksPanelCommand.Execute(null);
                    Dispatcher.UIThread.RunJobs();
                    Assert.False(vm.IsHooksPanelOpen);
                    Assert.False(rightPanel.IsVisible);

                    vm.ToggleHooksPanelCommand.Execute(null);
                    Dispatcher.UIThread.RunJobs();
                    Assert.True(vm.IsHooksPanelOpen);
                    Assert.True(rightPanel.IsVisible);

                    // Очистка списка хуков.
                    vm.HooksPanel.ClearCommand.Execute(null);
                    Assert.Equal(0, vm.HooksPanel.TotalCount);
                    Assert.False(vm.HooksPanel.HasSelectedHook);
                }
                finally
                {
                    window.Close();
                    Dispatcher.UIThread.RunJobs();
                }

                return true;
            },
            TestContext.Current.CancellationToken);

        Assert.True(ok);
    }

    [Fact]
    public async Task ChatOutput_DoesNotShowHookMessages_WhileRightHooksPanelCollectsThem()
    {
        var ok = await Session.Dispatch(
            async () =>
            {
                using var ws = new IsolatedWorkspace();
                var options = new FreehandStartupOptions
                {
                    WorkingDirectory = ws.Workdir,
                    NoMcp = true,
                    NoMemory = true,
                    NoHooks = false,
                };

                await using var vm = new MainWindowViewModel(
                    options,
                    ws.ConfigDir,
                    chatClientFactory: _ => new EchoScriptedClient(),
                    enableVoice: false,
                    dispatchOverride: action => action());
                await vm.InitializeAsync();

                await vm.Chat.SubmitPromptAsync("Проверка чистоты вывода");

                // Хуки собраны в правой панели, но в основной ленте сообщений чата записей типа Hook быть не должно.
                Assert.True(vm.HooksPanel.TotalCount > 0);
                Assert.DoesNotContain(vm.Chat.Messages, m => m.Kind == ChatMessageKind.Hook);
                Assert.Contains(vm.Chat.Messages, m => m.Kind == ChatMessageKind.Assistant && m.Body.Contains("Echo: Проверка чистоты вывода"));

                return true;
            },
            TestContext.Current.CancellationToken);

        Assert.True(ok);
    }

    [Fact]
    public async Task SkillsInstaller_DiscoversAndInstallsIntoSystemDirectory_FromUiAndSlashCommand()
    {
        var ok = await Session.Dispatch(
            async () =>
            {
                using var ws = new IsolatedWorkspace();
                var repoA = Path.Combine(ws.Workdir, "external-skills-a");
                var skillADir = Path.Combine(repoA, "skills", "ui-pack-skill");
                Directory.CreateDirectory(skillADir);
                File.WriteAllText(
                    Path.Combine(skillADir, "SKILL.md"),
                    """
                    ---
                    name: ui-pack-skill
                    description: Скилл, установленный через UI установщика
                    category: ui
                    ---
                    Инструкции UI-скилла.
                    """);

                var repoB = Path.Combine(ws.Workdir, "external-skills-b");
                var skillBDir = Path.Combine(repoB, "cli-pack-skill");
                Directory.CreateDirectory(skillBDir);
                File.WriteAllText(
                    Path.Combine(skillBDir, "SKILL.md"),
                    """
                    ---
                    name: cli-pack-skill
                    description: Скилл, установленный через slash-команду
                    category: cli
                    ---
                    Инструкции CLI-скилла.
                    """);

                var options = new FreehandStartupOptions
                {
                    WorkingDirectory = ws.Workdir,
                    NoMcp = true,
                    NoMemory = true,
                    NoHooks = true,
                };

                await using var vm = new MainWindowViewModel(
                    options,
                    ws.ConfigDir,
                    chatClientFactory: _ => new EchoScriptedClient(),
                    enableVoice: false,
                    dispatchOverride: action => action());
                await vm.InitializeAsync();
                Assert.NotNull(vm.Runtime);

                // 1. Установка через UI-раздел «Скиллы».
                vm.Skills.ToggleInstallerCommand.Execute(null);
                Assert.True(vm.Skills.IsInstallerOpen);
                vm.Skills.InstallSourceInput = repoA;
                await vm.Skills.DiscoverSkillsCommand.ExecuteAsync(null);
                Assert.Single(vm.Skills.DiscoveredSkills);
                Assert.Equal("ui-pack-skill", vm.Skills.DiscoveredSkills[0].Name);

                await vm.Skills.InstallSelectedSkillsCommand.ExecuteAsync(null);
                Assert.Contains(vm.Skills.Skills, s => s.Name == "ui-pack-skill");
                Assert.True(File.Exists(Path.Combine(vm.Runtime.SystemSkillsDirectory, "ui-pack-skill", "SKILL.md")));

                // 2. Установка через slash-команду /skills install <папка>.
                await vm.Chat.SubmitPromptAsync($"/skills install \"{repoB}\"");
                Assert.Contains(vm.Skills.Skills, s => s.Name == "cli-pack-skill");
                Assert.True(File.Exists(Path.Combine(vm.Runtime.SystemSkillsDirectory, "cli-pack-skill", "SKILL.md")));

                return true;
            },
            TestContext.Current.CancellationToken);

        Assert.True(ok);
    }

    private sealed class IsolatedWorkspace : IDisposable
    {
        private readonly string? previousHome;
        private readonly string root;

        public IsolatedWorkspace()
        {
            this.previousHome = Environment.GetEnvironmentVariable("FREEHAND_HOME");
            this.root = Path.Combine(Path.GetTempPath(), "freehand-av-sess-" + Guid.NewGuid().ToString("N")[..8]);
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

    private sealed class EchoScriptedClient : IChatClient
    {
        public Task<ChatResponse> GetResponseAsync(
            IEnumerable<ChatMessage> messages,
            ChatOptions? options = null,
            CancellationToken cancellationToken = default)
        {
            var lastUser = messages.LastOrDefault(m => m.Role == ChatRole.User)?.Text ?? string.Empty;
            return Task.FromResult(new ChatResponse(new ChatMessage(ChatRole.Assistant, $"Echo: {lastUser}"))
            {
                FinishReason = ChatFinishReason.Stop,
            });
        }

        public async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(
            IEnumerable<ChatMessage> messages,
            ChatOptions? options = null,
            [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            var lastUser = messages.LastOrDefault(m => m.Role == ChatRole.User)?.Text ?? string.Empty;
            await Task.Yield();
            yield return new ChatResponseUpdate(ChatRole.Assistant, $"Echo: {lastUser}")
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
