using Avalonia.Headless;
using Freehand.Agents.Avalonia.ViewModels;
using Freehand.Agents.Host;
using Microsoft.Extensions.AI;
using Xunit;

namespace Freehand.Avalonia.Tests;

public sealed class ProjectPromptTests
{
    private static HeadlessUnitTestSession Session =>
        HeadlessUnitTestSession.GetOrStartForAssembly(typeof(ProjectPromptTests).Assembly);

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ProjectPrompt_IsAppliedOnlyOnSaveAndStaysInItsProject(bool harness)
    {
        await Session.Dispatch(
            async () =>
            {
                using var ws = new TestWorkspace();
                var client = new ScriptedChatClient();
                var options = new FreehandStartupOptions
                {
                    WorkingDirectory = ws.Workdir, NoMcp = true, NoHooks = true, NoMemory = true, UseHarness = harness,
                };
                await using var vm = new MainWindowViewModel(
                    options, ws.ConfigDir, chatClientFactory: _ => client, enableVoice: false);
                await vm.InitializeAsync();
                var runtime = vm.Runtime!;
                var form = vm.Environment;
                Assert.False(form.HasChanges);
                form.ProjectPrompt = "Черновик";
                form.WorkflowEnabled = true;
                form.CancelChangesCommand.Execute(null);
                Assert.False(form.WorkflowEnabled);
                Assert.Empty(form.ProjectPrompt);
                Assert.False(form.HasChanges);

                const string prompt = "Приводи размеры в миллиметрах.";
                form.ProjectPrompt = prompt;
                Assert.Equal("Применить", form.ApplyButtonText);
                Assert.True(form.ApplyAndRestartCommand.CanExecute(null));
                await form.ApplyAndRestartCommand.ExecuteAsync(null);
                Assert.Same(runtime, vm.Runtime);
                Assert.False(form.HasChanges);
                Assert.Equal(prompt, ProjectPromptStore.Load(ws.Home, ws.Workdir + Path.DirectorySeparatorChar));

                Assert.True(await runtime.ExecuteTaskAsync("Размеры", _ => { }));
                var messages = client.Requests[^1];
                Assert.Single(messages, m => m.Role == ChatRole.System && m.Text.Contains(prompt));
                Assert.Contains(messages, m => m.Role == ChatRole.User && m.Text == "Размеры");
                Assert.DoesNotContain(messages, m => m.Role == ChatRole.User && m.Text.Contains(prompt));

                form.ProjectPrompt = "Неприменённая правка";
                Directory.CreateDirectory(Path.Combine(ws.AltWorkdir, ".freehand"));
                File.WriteAllText(Path.Combine(ws.AltWorkdir, ".freehand", "PROMPT.md"), "Чужая инструкция");
                await vm.SwitchWorkingDirectoryAsync(ws.AltWorkdir);
                Assert.Empty(form.ProjectPrompt);
                Assert.False(form.HasChanges);
                Assert.True(await runtime.ExecuteTaskAsync("Размеры другой детали", _ => { }));
                Assert.DoesNotContain(client.Requests[^1], m => m.Text.Contains(prompt) || m.Text.Contains("Чужая инструкция"));

                await vm.SwitchWorkingDirectoryAsync(ws.Workdir);
                Assert.Equal(prompt, form.ProjectPrompt);
                form.ProjectPrompt = string.Empty;
                await form.ApplyAndRestartCommand.ExecuteAsync(null);
                Assert.Empty(ProjectPromptStore.Load(ws.Home, ws.Workdir));
                Assert.True(await runtime.ExecuteTaskAsync("Размеры после удаления инструкции", _ => { }));
                Assert.DoesNotContain(client.Requests[^1], m => m.Text.Contains(prompt));
                return true;
            },
            TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task Workflow_PreservesSavedPromptForExistingStagesAfterProjectPromptChanges()
    {
        await Session.Dispatch(
            async () =>
            {
                using var ws = new TestWorkspace();
                var client = new ScriptedChatClient();
                var options = new FreehandStartupOptions { WorkingDirectory = ws.Workdir, NoMcp = true, NoHooks = true };
                await using var vm = new MainWindowViewModel(
                    options, ws.ConfigDir, chatClientFactory: _ => client, enableVoice: false);
                await vm.InitializeAsync();
                var form = vm.Environment;
                const string initial = "Используй графитовую палитру.";
                const string edited = "Используй акварельную палитру.";
                form.ProjectPrompt = initial;
                form.WorkflowEnabled = true;
                Assert.Equal("Применить и перезапустить", form.ApplyButtonText);
                await form.ApplyAndRestartCommand.ExecuteAsync(null);
                Assert.True(vm.Runtime!.Settings.Workflow.Enabled);
                Assert.Equal(initial, form.ProjectPrompt);
                Assert.False(form.HasChanges);

                var coordinator = vm.Runtime.Workflow;
                client.EnqueueReply("Начальный план");
                var plan = await coordinator.HandleAsync("Сделай игру про клетки.");
                Assert.Equal(1, plan.StageNumber);
                Assert.Contains(client.Requests[^1], m => m.Text.Contains(initial));
                form.ProjectPrompt = edited;
                await form.ApplyAndRestartCommand.ExecuteAsync(null);
                client.EnqueueReply("Какие действия нужны игроку?");
                var previousCount = client.Requests.Count;
                var interview = await coordinator.HandleAsync("/approve", plan.RequestId);
                Assert.Equal(2, interview.StageNumber);
                Assert.True(client.Requests.Count > previousCount);
                Assert.Contains(client.Requests[^1], m => m.Text.Contains(initial));
                Assert.DoesNotContain(client.Requests[^1], m => m.Text.Contains(edited));
                await coordinator.HandleAsync("/new-task Построй график результатов.");
                Assert.Contains(client.Requests[^1], m => m.Text.Contains(edited));
                Assert.DoesNotContain(client.Requests[^1], m => m.Text.Contains(initial));
                return true;
            },
            TestContext.Current.CancellationToken);
    }
}
