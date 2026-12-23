using System.Diagnostics;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Headless;
using Avalonia.Interactivity;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Freehand.Agents.Avalonia.Controls;
using Freehand.Agents.Avalonia.Models;
using Freehand.Agents.Avalonia.Services;
using Freehand.Agents.Avalonia.ViewModels;
using Freehand.Agents.Avalonia.Views;
using Freehand.Agents.Host;
using Microsoft.Extensions.AI;
using Xunit;

namespace Freehand.Avalonia.Tests;

/// <summary>
/// Тесты распознавания полных путей и открытия в проводнике по ПКМ без сдвига строки,
/// архивации/восстановления чатов по ПКМ, детализации токенов с круговыми диаграммами (пирог)
/// и корректного завершения приложения без зависания в памяти.
/// </summary>
public sealed class PathsArchiveAndShutdownTests
{
    private static HeadlessUnitTestSession Session =>
        HeadlessUnitTestSession.GetOrStartForAssembly(typeof(PathsArchiveAndShutdownTests).Assembly);

    [Fact]
    public void LocalFilePathService_DetectsOnlyFullPaths_AndBuildsExplorerArguments()
    {
        // Полные пути (диск, прямые слеши, номера строк, UNC, file://) должны определяться.
        Assert.True(LocalFilePathService.TryExtractFullPath(@"C:\Works_AI\Freehand\README.md", out var p1));
        Assert.Equal(@"C:\Works_AI\Freehand\README.md", p1);

        Assert.True(LocalFilePathService.TryExtractFullPath("D:/Docs/report.pdf:42:10", out var p2));
        Assert.Equal(@"D:\Docs\report.pdf", p2);

        Assert.True(LocalFilePathService.TryExtractFullPath(@"C:\app\Program.cs(12,4)", out var p3));
        Assert.Equal(@"C:\app\Program.cs", p3);

        Assert.True(LocalFilePathService.TryExtractFullPath(@"\\fileserver\shared\specs\plan.docx", out var p4));
        Assert.Equal(@"\\fileserver\shared\specs\plan.docx", p4);

        Assert.True(LocalFilePathService.TryExtractFullPath("file:///C:/Works_AI/Freehand/README.md#L10-L20", out var p5));
        Assert.Equal(@"C:\Works_AI\Freehand\README.md", p5);

        // Относительные пути и веб-ссылки НЕ должны считаться полными локальными путями.
        Assert.False(LocalFilePathService.TryExtractFullPath("src/App.axaml.cs", out _));
        Assert.False(LocalFilePathService.TryExtractFullPath(@"src\App.axaml.cs", out _));
        Assert.False(LocalFilePathService.TryExtractFullPath("README.md", out _));
        Assert.False(LocalFilePathService.TryExtractFullPath("https://example.com/docs/index.html", out _));
        Assert.False(LocalFilePathService.TryExtractFullPath("mailto:user@example.com", out _));

        // Разбиение текста с путями, кавычками и пунктуацией.
        var segments = LocalFilePathService.SplitTextWithFullPaths(
            """Смотри файл C:\Works_AI\Freehand\README.md, а также "C:\Program Files\Demo App\config.json" и src\rel.cs.""");
        var detected = segments.Where(s => s.FullPath is not null).Select(s => s.FullPath).ToList();
        Assert.Equal([@"C:\Works_AI\Freehand\README.md", @"C:\Program Files\Demo App\config.json"], detected);

        // Проверка аргументов explorer.exe для существующего файла, папки и несуществующего файла в существующей папке.
        var tempDir = Path.Combine(Path.GetTempPath(), "freehand-explorer-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(tempDir);
        try
        {
            var existingFile = Path.Combine(tempDir, "sample.txt");
            File.WriteAllText(existingFile, "ok");

            var fileStart = LocalFilePathService.BuildExplorerStartInfo(existingFile);
            Assert.Equal("explorer.exe", fileStart.FileName);
            Assert.Equal($"/select,\"{existingFile}\"", fileStart.Arguments);

            var dirStart = LocalFilePathService.BuildExplorerStartInfo(tempDir);
            Assert.Equal("explorer.exe", dirStart.FileName);
            Assert.Equal($"\"{tempDir}\"", dirStart.Arguments);

            var missingFile = Path.Combine(tempDir, "not-created-yet.txt");
            var fallbackStart = LocalFilePathService.BuildExplorerStartInfo(missingFile);
            Assert.Equal($"\"{tempDir}\"", fallbackStart.Arguments);
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public async Task MarkdownAndChatMessages_RenderPathsAsPureRuns_WithWorkingCopyAndOpenInExplorerContextMenu()
    {
        var ok = await Session.Dispatch(
            async () =>
            {
                using var ws = new IsolatedWorkspace();
                var folderWithTrailingSlash = Path.Combine(ws.Workdir, "tetris-1") + Path.DirectorySeparatorChar;
                Directory.CreateDirectory(folderWithTrailingSlash);
                var expectedFolder = Path.TrimEndingDirectorySeparator(Path.GetFullPath(folderWithTrailingSlash));

                var sampleFile = Path.Combine(expectedFolder, "report.txt");
                var codeFile = Path.Combine(expectedFolder, "Program.cs");
                var linkFile = Path.Combine(expectedFolder, "notes.md");
                File.WriteAllText(sampleFile, "data");
                File.WriteAllText(codeFile, "// cs");
                File.WriteAllText(linkFile, "# notes");

                var linkUri = new Uri(linkFile).AbsoluteUri;
                var assistantReply = $"""
                    Создан файл {sampleFile}.
                    Код находится в `{codeFile}:15`, ссылка [notes.md]({linkUri}).
                    Относительный путь `src/relative.cs` и веб-ссылка [сайт](https://example.com) не должны считаться локальным путём.
                    """;

                var openedPaths = new List<string>();
                var copiedTexts = new List<string>();
                LocalFilePathService.OpenInExplorerOverride = openedPaths.Add;
                LocalFilePathService.CopyToClipboardOverride = copiedTexts.Add;
                try
                {
                    await using var vm = await CreateViewModelAsync(ws, new StaticReplyClient(assistantReply));
                    vm.Chat.PlayCompletionBeep = false;

                    var window = new MainWindow { DataContext = vm, Width = 1100, Height = 750 };
                    window.Show();
                    Dispatcher.UIThread.RunJobs();

                    try
                    {
                        // 1. Проверяем смену рабочей папки с хвостовым слешем: уведомление без кавычек «» и без хвостового \.
                        await vm.SwitchWorkingDirectoryAsync(folderWithTrailingSlash);
                        Dispatcher.UIThread.RunJobs();

                        var folderNotice = Assert.Single(vm.Chat.Messages, m => m.Title == "Рабочая папка проекта изменена");
                        Assert.DoesNotContain("«", folderNotice.Body);
                        Assert.DoesNotContain("»", folderNotice.Body);
                        Assert.Contains($"Папка {expectedFolder} привязана к сессии", folderNotice.Body);

                        // Находим LocalPathTextBlock этого уведомления и проверяем:
                        // - чистые Run (без InlineUIContainer -> строка не прыгает вверх и не обрезается);
                        // - ContextFlyout сброшен (null), чтобы не перехватывал ПКМ;
                        // - в ContextMenu есть «Открыть с помощью проводника», «Копировать путь» и «Копировать», и все работают.
                        var noticeTextBlock = Assert.Single(
                            window.GetVisualDescendants().OfType<LocalPathTextBlock>(),
                            tb => tb.IsEffectivelyVisible && tb.SourceText == folderNotice.Body);
                        Assert.Null(noticeTextBlock.ContextFlyout);
                        Assert.DoesNotContain(noticeTextBlock.Inlines!, i => i is InlineUIContainer);
                        var noticeDetected = LocalFilePathService.GetDetectedPaths(noticeTextBlock);
                        Assert.Equal(expectedFolder, Assert.Single(noticeDetected).FullPath);

                        Assert.NotNull(noticeTextBlock.ContextMenu);
                        noticeTextBlock.ContextMenu.Open(noticeTextBlock);
                        Dispatcher.UIThread.RunJobs();

                        var openExplorerItem = Assert.Single(
                            noticeTextBlock.ContextMenu.Items.OfType<MenuItem>(),
                            m => string.Equals(m.Header as string, "Открыть с помощью проводника", StringComparison.Ordinal));
                        var copyPathItem = Assert.Single(
                            noticeTextBlock.ContextMenu.Items.OfType<MenuItem>(),
                            m => string.Equals(m.Header as string, "Копировать путь", StringComparison.Ordinal));
                        var copyItem = Assert.Single(
                            noticeTextBlock.ContextMenu.Items.OfType<MenuItem>(),
                            m => string.Equals(m.Header as string, "Копировать", StringComparison.Ordinal));

                        openExplorerItem.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
                        copyPathItem.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
                        copyItem.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
                        noticeTextBlock.ContextMenu.Close();

                        Assert.Contains(expectedFolder, openedPaths);
                        Assert.Contains(expectedFolder, copiedTexts);
                        Assert.Contains(folderNotice.Body, copiedTexts);

                        // 2. Проверяем Markdown-ответ ассистента с 3 полными путями (текст, inline-код, file:// ссылка).
                        await vm.Chat.SubmitPromptAsync($"Проверь путь {sampleFile}");
                        Dispatcher.UIThread.RunJobs();
                        window.UpdateLayout();

                        var markdownViews = window.GetVisualDescendants().OfType<MarkdownMessageView>().ToList();
                        var assistantView = Assert.Single(markdownViews, v => v.Markdown.Contains("Создан файл"));
                        var allSpans = assistantView.GetVisualDescendants()
                            .OfType<SelectableTextBlock>()
                            .SelectMany(LocalFilePathService.GetDetectedPaths)
                            .ToList();

                        Assert.Equal(3, allSpans.Count);
                        var detectedPaths = allSpans.Select(s => s.FullPath).ToList();
                        Assert.Contains(Path.GetFullPath(sampleFile), detectedPaths);
                        Assert.Contains(Path.GetFullPath(codeFile), detectedPaths);
                        Assert.Contains(Path.GetFullPath(linkFile), detectedPaths);

                        // Проверяем, что в контекстном меню кнопки рабочей папки в шапке есть оба пункта.
                        var workdirBtn = window.FindControl<Button>("WorkingDirectoryButton");
                        Assert.NotNull(workdirBtn);
                        Assert.NotNull(workdirBtn.ContextMenu);
                        workdirBtn.ContextMenu.Open(workdirBtn);
                        Dispatcher.UIThread.RunJobs();
                        var openWorkdirItem = Assert.Single(
                            workdirBtn.ContextMenu.Items.OfType<MenuItem>(),
                            m => string.Equals(m.Header as string, "Открыть с помощью проводника", StringComparison.Ordinal));
                        Assert.True(openWorkdirItem.Command?.CanExecute(null) ?? false);
                        openWorkdirItem.Command!.Execute(null);
                        workdirBtn.ContextMenu.Close();
                        Assert.Contains(expectedFolder, openedPaths);
                    }
                    finally
                    {
                        window.Close();
                        Dispatcher.UIThread.RunJobs();
                    }
                }
                finally
                {
                    LocalFilePathService.OpenInExplorerOverride = null;
                    LocalFilePathService.CopyToClipboardOverride = null;
                }

                return true;
            },
            TestContext.Current.CancellationToken);

        Assert.True(ok);
    }

    [Fact]
    public async Task ChatSessions_RightClickContextMenu_SupportsArchiveRestore_AndTokenDetailsWithPieCharts()
    {
        var ok = await Session.Dispatch(
            async () =>
            {
                using var ws = new IsolatedWorkspace();
                await using var vm = await CreateViewModelAsync(ws, new EchoClient());
                vm.Chat.PlayCompletionBeep = false;

                var firstId = vm.Runtime!.CurrentSessionName;
                await vm.Chat.SubmitPromptAsync("Первый чат с токенами");

                // Записываем отдельный файл журнала с ходами, точными токенами, вызовом скилла и MCP-инструмента
                // в пределах временного окна первой сессии (до старта второй сессии).
                var extraLogFile = Path.Combine(vm.Runtime.LogsDirectory, "freehand-test-tokens.log");
                var firstStart = DateTime.ParseExact(firstId[..15], "yyyyMMdd-HHmmss", System.Globalization.CultureInfo.InvariantCulture);
                var ts1 = firstStart.AddMilliseconds(100).ToString("yyyy-MM-dd HH:mm:ss.fff +05:00", System.Globalization.CultureInfo.InvariantCulture);
                var ts2 = firstStart.AddMilliseconds(200).ToString("yyyy-MM-dd HH:mm:ss.fff +05:00", System.Globalization.CultureInfo.InvariantCulture);
                var ts3 = firstStart.AddMilliseconds(300).ToString("yyyy-MM-dd HH:mm:ss.fff +05:00", System.Globalization.CultureInfo.InvariantCulture);
                File.WriteAllText(
                    extraLogFile,
                    $$"""
                    {{ts1}} [INF] ⚙ load_skill {"name":"code-audit"}
                    {{ts1}} [INF]   [ok, 0.2s]
                    {{ts1}} [INF] [harness] turn 1 | context 1,250 / 128,000 tokens | total in 1,250 (cached 250) out 180 | 0.2 min elapsed
                    {{ts2}} [INF] ⚙ serper_search {"query":"avalonia pie"}
                    {{ts2}} [INF]   [ok, 0.8s]
                    {{ts2}} [INF] [harness] turn 2 | context 2,400 / 128,000 tokens | total in 3,650 (cached 900) out 520 | 0.5 min elapsed
                    {{ts3}} [INF] [harness] turn 3 | context 2,950 / 128,000 tokens | total in 6,600 (cached 2,100) out 910 | 0.8 min elapsed
                    """);

                // Ждём смены секунды, чтобы вторая сессия имела более позднюю временную метку в имени каталога.
                await Task.Delay(1100);
                await vm.NewSessionCommand.ExecuteAsync(null);
                var secondId = vm.Runtime.CurrentSessionName;
                await vm.Chat.SubmitPromptAsync("Второй активный чат");

                var window = new MainWindow { DataContext = vm, Width = 1200, Height = 760 };
                window.Show();
                Dispatcher.UIThread.RunJobs();

                try
                {
                    Assert.Equal(2, vm.ChatSessions.Count);
                    var firstNav = Assert.Single(vm.ChatSessions, s => s.SessionId == firstId);
                    var secondNav = Assert.Single(vm.ChatSessions, s => s.SessionId == secondId);

                    // 1. Проверяем ПКМ-меню на активной сессии в Drawer: «Детализация токенов» и «Архивировать».
                    var chatList = window.GetVisualDescendants().OfType<ItemsControl>().FirstOrDefault(ic => ic.Name == "ChatSessionsList");
                    Assert.NotNull(chatList);
                    var firstButton = Assert.Single(
                        chatList.GetVisualDescendants().OfType<Button>(),
                        b => ReferenceEquals(b.DataContext, firstNav));
                    Assert.NotNull(firstButton.ContextMenu);
                    firstButton.ContextMenu.Open(firstButton);
                    Dispatcher.UIThread.RunJobs();

                    var tokenDetailsMenuItem = Assert.Single(
                        firstButton.ContextMenu.Items.OfType<MenuItem>(),
                        m => string.Equals(m.Header as string, "Детализация токенов", StringComparison.Ordinal));
                    var archiveSingleMenuItem = Assert.Single(
                        firstButton.ContextMenu.Items.OfType<MenuItem>(),
                        m => string.Equals(m.Header as string, "Архивировать", StringComparison.Ordinal));

                    // Открываем детализацию токенов через пункт ПКМ.
                    Assert.True(tokenDetailsMenuItem.Command?.CanExecute(null) ?? false);
                    tokenDetailsMenuItem.Command!.Execute(null);
                    firstButton.ContextMenu.Close();
                    Dispatcher.UIThread.RunJobs();
                    window.UpdateLayout();

                    Assert.Same(vm.Sessions, vm.CurrentSectionViewModel);
                    Assert.Equal(0, vm.Sessions.SelectedTabIndex);
                    Assert.Equal(firstId, vm.Sessions.SelectedSession?.Name);

                    // Проверяем точную детализацию до каждого токена, каждого скилла и каждого MCP.
                    Assert.NotNull(vm.Sessions.SelectedReport);
                    Assert.Equal(6600, vm.Sessions.SelectedReport.Totals.InputTokens);
                    Assert.Equal(2100, vm.Sessions.SelectedReport.Totals.CachedTokens);
                    Assert.Equal(910, vm.Sessions.SelectedReport.Totals.OutputTokens);

                    var skillRow = Assert.Single(vm.Sessions.SkillTokenRows, r => r.Name == "code-audit");
                    Assert.Equal(1250, skillRow.InputTokens);
                    Assert.Equal(180, skillRow.OutputTokens);
                    Assert.Equal(1430, skillRow.TotalTokens);

                    var mcpRow = Assert.Single(vm.Sessions.McpTokenRows, r => r.Name == "serper_search");
                    Assert.Equal(2400, mcpRow.InputTokens);
                    Assert.Equal(340, mcpRow.OutputTokens);
                    Assert.Equal(2740, mcpRow.TotalTokens);

                    // Проверяем обе круговые диаграммы (пирог) и их рендер в PNG-Bitmap.
                    Assert.True(vm.Sessions.HasTokenStructurePie);
                    Assert.True(vm.Sessions.HasBreakdownPie);
                    Assert.Contains("pie showData", vm.Sessions.TokenStructurePieMermaid);
                    Assert.Contains("pie showData", vm.Sessions.BreakdownPieMermaid);
                    Assert.Contains("Скилл · code-audit", vm.Sessions.BreakdownPieMermaid);
                    Assert.Contains("serper_search", vm.Sessions.BreakdownPieMermaid);
                    Assert.NotNull(vm.Sessions.TokenStructurePieBitmap);
                    Assert.True(vm.Sessions.TokenStructurePieBitmap.PixelSize.Width > 0);
                    Assert.NotNull(vm.Sessions.BreakdownPieBitmap);
                    Assert.True(vm.Sessions.BreakdownPieBitmap.PixelSize.Width > 0);

                    // Проверяем перерисовку круговых диаграмм в тёмной теме.
                    vm.SetThemeMode(ThemeMode.Dark);
                    Dispatcher.UIThread.RunJobs();
                    Assert.NotNull(vm.Sessions.TokenStructurePieBitmap);
                    Assert.NotNull(vm.Sessions.BreakdownPieBitmap);

                    // 2. Архивируем одну сессию (firstId) через её пункт ПКМ «Архивировать».
                    Assert.NotNull(archiveSingleMenuItem.Command);
                    archiveSingleMenuItem.Command.Execute(null);
                    await Task.Delay(100);
                    Dispatcher.UIThread.RunJobs();

                    Assert.Single(vm.ChatSessions, s => s.SessionId == secondId);
                    var archivedFirst = Assert.Single(vm.ArchivedChatSessions, s => s.SessionId == firstId);

                    // 3. Раскрываем блок архива и проверяем ПКМ-меню на архивной сессии: «Детализация токенов» и «Восстановить».
                    vm.IsArchivedSessionsExpanded = true;
                    Dispatcher.UIThread.RunJobs();
                    window.UpdateLayout();

                    var archivedList = window.GetVisualDescendants().OfType<ItemsControl>().FirstOrDefault(ic => ic.Name == "ArchivedChatSessionsList");
                    Assert.NotNull(archivedList);
                    var archivedButton = Assert.Single(
                        archivedList.GetVisualDescendants().OfType<Button>(),
                        b => ReferenceEquals(b.DataContext, archivedFirst));
                    Assert.NotNull(archivedButton.ContextMenu);
                    archivedButton.ContextMenu.Open(archivedButton);
                    Dispatcher.UIThread.RunJobs();

                    Assert.Single(
                        archivedButton.ContextMenu.Items.OfType<MenuItem>(),
                        m => string.Equals(m.Header as string, "Детализация токенов", StringComparison.Ordinal));
                    var restoreMenuItem = Assert.Single(
                        archivedButton.ContextMenu.Items.OfType<MenuItem>(),
                        m => string.Equals(m.Header as string, "Восстановить", StringComparison.Ordinal));

                    restoreMenuItem.Command!.Execute(null);
                    archivedButton.ContextMenu.Close();
                    await Task.Delay(100);
                    Dispatcher.UIThread.RunJobs();

                    Assert.Equal(2, vm.ChatSessions.Count);
                    Assert.Empty(vm.ArchivedChatSessions);
                    Assert.Equal(firstId, vm.Runtime.CurrentSessionName);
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
    public async Task ArchiveAllChats_ArchivesFromUiAndSlashCommand_AndRestoresArchivedSession()
    {
        var ok = await Session.Dispatch(
            async () =>
            {
                using var ws = new IsolatedWorkspace();
                await using var vm = await CreateViewModelAsync(ws, new EchoClient());
                vm.Chat.PlayCompletionBeep = false;

                var firstId = vm.Runtime!.CurrentSessionName;
                await vm.Chat.SubmitPromptAsync("Первый чат для архива");

                await vm.NewSessionCommand.ExecuteAsync(null);
                var secondId = vm.Runtime.CurrentSessionName;
                await vm.Chat.SubmitPromptAsync("Второй чат для архива");

                Assert.Equal(2, vm.ChatSessions.Count);
                Assert.Empty(vm.ArchivedChatSessions);
                Assert.True(vm.ArchiveAllChatsCommand.CanExecute(null));

                // 1. Архивируем все чаты через команду кнопки Drawer.
                await vm.ArchiveAllChatsCommand.ExecuteAsync(null);
                Dispatcher.UIThread.RunJobs();

                Assert.Empty(vm.ChatSessions);
                Assert.Equal(2, vm.ArchivedChatSessions.Count);
                Assert.True(vm.HasArchivedChatSessions);
                Assert.Equal("Архив (2)", vm.ArchivedSessionsHeaderText);
                Assert.False(vm.ArchiveAllChatsCommand.CanExecute(null));
                Assert.NotEqual(firstId, vm.Runtime.CurrentSessionName);
                Assert.NotEqual(secondId, vm.Runtime.CurrentSessionName);
                Assert.Contains(vm.Chat.Messages, m => m.Kind == ChatMessageKind.System && m.Body.Contains("В архив перенесено чатов: 2"));

                // 2. Восстанавливаем первый чат из архива и проверяем восстановление его сообщений.
                var archivedFirst = Assert.Single(vm.ArchivedChatSessions, s => s.SessionId == firstId);
                await vm.RestoreArchivedChatSessionCommand.ExecuteAsync(archivedFirst);
                Dispatcher.UIThread.RunJobs();

                Assert.Equal(firstId, vm.Runtime.CurrentSessionName);
                Assert.Single(vm.ChatSessions);
                Assert.Single(vm.ArchivedChatSessions);
                Assert.Contains(vm.Chat.Messages, m => m.Kind == ChatMessageKind.User && m.Body.Contains("Первый чат для архива"));

                // 3. Архивируем снова через slash-команду /archive.
                await vm.Chat.SubmitPromptAsync("/archive");
                Dispatcher.UIThread.RunJobs();

                Assert.Empty(vm.ChatSessions);
                Assert.Equal(2, vm.ArchivedChatSessions.Count);

                return true;
            },
            TestContext.Current.CancellationToken);

        Assert.True(ok);
    }

    [Fact]
    public async Task ShutdownSynchronously_CompletesWithoutUiDeadlock_AndCancelsPendingOperations()
    {
        var ok = await Session.Dispatch(
            async () =>
            {
                using var ws = new IsolatedWorkspace();
                var vm = await CreateViewModelAsync(ws, new EchoClient());
                vm.Chat.PlayCompletionBeep = false;

                // Добавляем ожидающую карточку подтверждения инструмента и убеждаемся, что Shutdown её разблокирует.
                var (approvalItem, approvalTask) = ChatMessageItem.CreateApprovalRequest("bash", "{\"command\":\"sleep 10\"}");
                vm.Chat.Messages.Add(approvalItem);

                var sw = Stopwatch.StartNew();
                vm.ShutdownSynchronously();
                sw.Stop();

                Assert.True(sw.Elapsed < TimeSpan.FromSeconds(3), $"ShutdownSynchronously занял слишком много времени: {sw.Elapsed}");
                Assert.Null(vm.Runtime);
                Assert.True(approvalTask.IsCompleted);
                Assert.False(await approvalTask);

                // Повторный вызов ShutdownSynchronously и DisposeAsync идемпотентен и не бросает исключений.
                vm.ShutdownSynchronously();
                await vm.DisposeAsync();
                return true;
            },
            TestContext.Current.CancellationToken);

        Assert.True(ok);
    }

    private static async Task<MainWindowViewModel> CreateViewModelAsync(IsolatedWorkspace ws, IChatClient client)
    {
        var options = new FreehandStartupOptions
        {
            WorkingDirectory = ws.Workdir,
            NoMcp = true,
            NoMemory = true,
            NoHooks = true,
        };
        var vm = new MainWindowViewModel(
            options,
            ws.ConfigDir,
            chatClientFactory: _ => client,
            enableVoice: false,
            dispatchOverride: action => action());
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
            this.root = Path.Combine(Path.GetTempPath(), "freehand-av-new-" + Guid.NewGuid().ToString("N")[..8]);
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

    private sealed class StaticReplyClient(string replyText) : IChatClient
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

    private sealed class EchoClient : IChatClient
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
