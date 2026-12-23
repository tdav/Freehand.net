using Avalonia.Headless;
using Freehand.Agents.Avalonia.Models;
using Freehand.Agents.Avalonia.ViewModels;
using Freehand.Agents.Host;
using Freehand.Voice;
using Freehand.Voice.Audio;
using Freehand.Voice.Models;
using Xunit;

namespace Freehand.Avalonia.Tests;

public sealed class VoiceStartupTests
{
    [Fact]
    public async Task MicrophonesAndModelsAreRefreshedOffUiThreadOnOpeningVoice()
    {
        var session = HeadlessUnitTestSession.GetOrStartForAssembly(typeof(VoiceStartupTests).Assembly);
        var ct = TestContext.Current.CancellationToken;
        await session.Dispatch(async () =>
        {
            using var ws = new TestWorkspace();
            var mic = new CountingMicrophone();
            using var voice = new VoiceInputSession(new VoiceInputOptions(ws.Root, TermsEnabled: false), mic);
            await using var vm = new MainWindowViewModel(
                new FreehandStartupOptions { WorkingDirectory = ws.Workdir, NoMcp = true, NoHooks = true },
                ws.ConfigDir, chatClientFactory: _ => new ScriptedChatClient(), voiceOverride: voice);
            await vm.InitializeAsync(ct);
            Assert.False(vm.HasInitializationError);
            Assert.True(vm.Voice.IsAvailable);
            Assert.Equal(1, mic.Enumerations); // Only the initial device selection.
            Assert.Empty(vm.Voice.Models);

            var uiThread = Environment.CurrentManagedThreadId;
            vm.SelectSection(DrawerSection.Voice);
            await vm.Voice.RefreshCommand.ExecutionTask!.WaitAsync(TimeSpan.FromSeconds(5), ct);
            Assert.Equal(2, mic.Enumerations);
            Assert.NotEqual(uiThread, mic.LastThread);
            Assert.True(Assert.Single(vm.Voice.Microphones).IsCurrent);
            Assert.Equal(ModelCatalog.All.Select(m => m.Id), vm.Voice.Models.Select(m => m.Id));
            return true;
        }, ct);
    }

    private sealed class CountingMicrophone : IMicCapture
    {
        internal int Enumerations { get; private set; }
        internal int LastThread { get; private set; }
        public double CurrentRmsDb => -100;
        public IReadOnlyList<DeviceInfo> EnumerateDevices()
        {
            this.Enumerations++;
            this.LastThread = Environment.CurrentManagedThreadId;
            return [new DeviceInfo("test", "Тестовый микрофон")];
        }

        public void Start(string deviceId) => throw new NotSupportedException();
        public float[] StopAndDrain() => [];
        public void Dispose() { }
    }
}
