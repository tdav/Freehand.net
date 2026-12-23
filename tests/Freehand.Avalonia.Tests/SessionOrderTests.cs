using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Freehand.Agents.Avalonia.ViewModels;
using Freehand.Agents.Avalonia.Views;
using Freehand.Agents.Host;
using Xunit;

namespace Freehand.Avalonia.Tests;

public sealed class SessionOrderTests
{
    private static HeadlessUnitTestSession Session =>
        HeadlessUnitTestSession.GetOrStartForAssembly(typeof(SessionOrderTests).Assembly);

    private static MainWindowViewModel CreateViewModel(TestWorkspace ws, ScriptedChatClient client) =>
        new(new FreehandStartupOptions { WorkingDirectory = ws.Workdir, NoMcp = true, NoHooks = true },
            ws.ConfigDir, chatClientFactory: _ => client, enableVoice: false);

    [Fact]
    public async Task SelectingAndContinuingAnOlderChat_UpdatesSelectionWithoutRebuildingHistory()
    {
        await Session.Dispatch(
            async () =>
            {
                using var ws = new TestWorkspace();
                var client = new ScriptedChatClient();
                client.EnqueueReply("Ответ");
                await using var vm = CreateViewModel(ws, client);
                await vm.InitializeAsync();
                var first = Assert.Single(vm.ChatSessions);
                await vm.NewSessionCommand.ExecuteAsync(null);
                Dispatcher.UIThread.RunJobs();
                var second = vm.ChatSessions[0];
                Assert.NotEqual(first.SessionId, second.SessionId);
                Assert.Same(first, vm.ChatSessions[1]);

                var mutations = 0;
                vm.ChatSessions.CollectionChanged += (_, _) => mutations++;
                vm.ArchivedChatSessions.CollectionChanged += (_, _) => mutations++;
                await vm.SelectChatSessionCommand.ExecuteAsync(first);
                await vm.Chat.SubmitPromptAsync("Продолжение первой сессии");
                await vm.SwitchWorkingDirectoryAsync(ws.AltWorkdir);
                Dispatcher.UIThread.RunJobs();
                Assert.True(first.IsActive);
                Assert.False(second.IsActive);
                Assert.Equal("Продолжение первой сессии", first.Title);
                Assert.Equal(ws.AltWorkdir, first.Record.WorkingDirectory);
                Assert.Equal(first.Record, vm.Runtime!.ChatSessions.Get(first.SessionId));

                await vm.SelectChatSessionCommand.ExecuteAsync(second);
                await vm.SelectChatSessionCommand.ExecuteAsync(first);
                Dispatcher.UIThread.RunJobs();
                Assert.Equal(0, mutations);
                Assert.Same(second, vm.ChatSessions[0]);
                Assert.Same(first, vm.ChatSessions[1]);
                Assert.Equal(ws.AltWorkdir, vm.Runtime.WorkingDirectory);
                return true;
            },
            TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task MouseClickOnOlderChat_PreservesScrolledPositionAndButton()
    {
        await Session.Dispatch(
            async () =>
            {
                using var ws = new TestWorkspace();
                await using var vm = CreateViewModel(ws, new ScriptedChatClient());
                await vm.InitializeAsync();
                for (var i = 0; i < 18; i++)
                {
                    await vm.Runtime!.CreateNewChatSessionAsync(title: $"Задача {i}");
                }

                await vm.NewSessionCommand.ExecuteAsync(null);
                var window = new MainWindow { DataContext = vm, Width = 1240, Height = 600 };
                window.Show();
                try
                {
                    Dispatcher.UIThread.RunJobs();
                    var list = window.FindControl<ItemsControl>("ChatSessionsList")!;
                    var scroll = list.FindAncestorOfType<ScrollViewer>()!;
                    scroll.ScrollToEnd();
                    Dispatcher.UIThread.RunJobs();
                    var offset = scroll.Offset;
                    Assert.True(offset.Y > 0);
                    var selected = vm.ChatSessions[^2];
                    var button = list.GetVisualDescendants().OfType<Button>().Single(b => b.DataContext == selected);
                    var center = button.TranslatePoint(new Point(button.Bounds.Width / 2, button.Bounds.Height / 2), window)!.Value;
                    window.MouseDown(center, MouseButton.Left);
                    window.MouseUp(center, MouseButton.Left);
                    await (vm.SelectChatSessionCommand.ExecutionTask ?? Task.CompletedTask);
                    Dispatcher.UIThread.RunJobs();

                    Assert.True(selected.IsActive);
                    Assert.Same(selected, vm.ChatSessions[^2]);
                    Assert.Same(button, list.GetVisualDescendants().OfType<Button>().Single(b => b.DataContext == selected));
                    Assert.Equal(offset, scroll.Offset);
                }
                finally
                {
                    window.Close();
                }

                return true;
            },
            TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task ResumingUntrackedSession_UsesOriginalCreationTimeFromFolder()
    {
        await Session.Dispatch(
            async () =>
            {
                using var ws = new TestWorkspace();
                const string id = "20010102-030405-abcdef";
                Directory.CreateDirectory(Path.Combine(ws.Home, "sessions", id));
                await using var vm = CreateViewModel(ws, new ScriptedChatClient());
                await vm.InitializeAsync();
                var newest = Assert.Single(vm.ChatSessions);
                vm.Sessions.Refresh();
                vm.Sessions.SelectedSession = vm.Sessions.Sessions.Single(s => s.Name == id);
                vm.Sessions.ResumeSessionCommand.Execute(null);
                Assert.Equal(new DateTime(2001, 1, 2, 3, 4, 5), vm.Runtime!.ChatSessions.Get(id)!.CreatedAt);
                Assert.Same(newest, vm.ChatSessions[0]);
                Assert.Equal(id, vm.ChatSessions[^1].SessionId);
                Assert.True(vm.ChatSessions[^1].IsActive);
                Assert.Equal(id, vm.Sessions.Sessions[^1].Name);
                return true;
            },
            TestContext.Current.CancellationToken);
    }
}
