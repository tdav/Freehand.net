namespace Freehand.Tts.Audio;

public interface ISpeechOutput
{
    Task SpeakAsync(string text, CancellationToken cancellationToken);
}

/// <summary>Встроенный синтез речи. Одновременно играет один фрагмент и готовится следующий.</summary>
public sealed class SupertonicSpeechOutput : ISpeechOutput
{
    private const int MaxCacheBytes = 8 * 1024 * 1024;
    private readonly SemaphoreSlim gate = new(1, 1);
    private readonly Func<string, CancellationToken, IAsyncEnumerable<byte[]>> synthesize;
    private readonly Func<byte[], CancellationToken, Task> play;
    private (string Text, byte[] Wave)? last;

    public SupertonicSpeechOutput()
        : this(SupertonicSynthesis.GenerateAsync, SupertonicWavePlayer.PlayAsync)
    {
    }

    internal SupertonicSpeechOutput(Func<string, CancellationToken, IAsyncEnumerable<byte[]>> synthesize,
        Func<byte[], CancellationToken, Task> play)
    {
        this.synthesize = synthesize;
        this.play = play;
    }

    public Task SpeakAsync(string text, CancellationToken cancellationToken) =>
        Task.Run(() => this.SpeakCoreAsync(text, cancellationToken), cancellationToken);

    private async Task SpeakCoreAsync(string text, CancellationToken ct)
    {
        var message = SupertonicText.Prepare(text);
        if (message.Length == 0)
            throw new InvalidOperationException("В сообщении нет текста для озвучки.");

        await this.gate.WaitAsync(ct);
        try
        {
            using var session = CancellationTokenSource.CreateLinkedTokenSource(ct);
            if (this.last is { } cached && cached.Text == message)
            {
                await this.play(cached.Wave, session.Token);
                return;
            }

            this.last = null;
            Task? playing = null;
            byte[]? single = null;
            try
            {
                await foreach (var wave in this.synthesize(message, session.Token))
                {
                    // Do not request a third buffer until the first has finished playing.
                    if (playing != null) await playing;
                    session.Token.ThrowIfCancellationRequested();
                    single = playing == null && wave.Length <= MaxCacheBytes ? wave : null;
                    playing = PlayChunkAsync(wave);
                }
                session.Token.ThrowIfCancellationRequested();
                if (playing == null) throw new InvalidOperationException("Supertonic не вернул звуковые данные.");
                await playing;
                if (single != null) this.last = (message, single);
            }
            catch
            {
                await session.CancelAsync();
                if (playing != null)
                {
                    try { await playing; }
                    catch (OperationCanceledException) { }
                }
                throw;
            }

            async Task PlayChunkAsync(byte[] wave)
            {
                try { await this.play(wave, session.Token); }
                catch
                {
                    await session.CancelAsync();
                    throw;
                }
            }
        }
        finally
        {
            this.gate.Release();
        }
    }
}
