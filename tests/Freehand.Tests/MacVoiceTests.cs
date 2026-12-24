using Freehand.Voice;
using Freehand.Voice.Asr;
using Freehand.Voice.Audio;
using Xunit;

namespace Freehand.Tests;

public sealed class MacVoiceTests
{
    [Fact]
    public async Task MacSession_EnumeratesWithoutStartingCapture()
    {
        if (!OperatingSystem.IsMacOS())
        {
            return;
        }

        using var session = new VoiceInputSession(new VoiceInputOptions());
        Assert.Equal(AsrState.Idle, session.State);
        Assert.All(session.EnumerateMicrophones(), device =>
        {
            Assert.False(string.IsNullOrWhiteSpace(device.Id));
            Assert.False(string.IsNullOrWhiteSpace(device.FriendlyName));
        });

        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => session.StartDictationAsync(cancelled.Token));
        Assert.Equal(AsrState.Idle, session.State);
    }

    [Fact]
    public async Task StartDictationAsync_UsesSelectedDeviceAndRecoversAfterDeniedAccess()
    {
        var mic = new TestMic();
        using var session = new VoiceInputSession(
            new VoiceInputOptions(MicDeviceId: "second", TermsEnabled: false), mic, _ => new TestEngine());
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => session.StartDictationAsync(TestContext.Current.CancellationToken));
        Assert.Equal(AsrState.Idle, session.State);
        mic.Allow = true;
        await session.StartDictationAsync(TestContext.Current.CancellationToken);
        Assert.Equal("second", mic.Device);
        Assert.Equal(AsrState.Recording, session.State);
        Assert.Equal("привет", await session.StopDictationAsync());
        Assert.Equal(AsrState.Idle, session.State);
    }

    private sealed class TestMic : IMicCapture
    {
        public bool Allow { get; set; }
        public string? Device { get; private set; }
        public double CurrentRmsDb => -120;
        public IReadOnlyList<DeviceInfo> EnumerateDevices() => [new("first", "Встроенный"), new("second", "Внешний")];

        public void Start(string deviceId)
        {
            if (!this.Allow)
            {
                throw new UnauthorizedAccessException();
            }

            this.Device = deviceId;
        }

        public float[] StopAndDrain() => new float[8000];
        public void Dispose() { }
    }

    private sealed class TestEngine : IAsrEngine
    {
        public AsrResult Transcribe(ReadOnlySpan<float> pcm16kMono, TimeSpan audioDuration) =>
            new("привет", audioDuration, TimeSpan.Zero);

        public void Dispose() { }
    }
}
