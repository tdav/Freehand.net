using System.Runtime.CompilerServices;
using Freehand.Tts;
using Freehand.Tts.Audio;
using Xunit;

namespace Freehand.Tests;

public sealed class SupertonicSpeechOutputTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public void Prepare_ReadsQuestionOptionsAndSummary_WithoutCodeOrTechnicalMarkup()
    {
        var text = """
            [gameplay] Какие **действия** нужны?
            1. Запуск
            2. Пауза
            ## Итог
            - Откройте [описание](https://example.org/item) и *проверьте* результат.
            https://example.org/about
            ```cs
            Console.WriteLine("ОТЛАДКА");
            ```
            Таблица | Метрики
            --- | :---:
            Видео | 42

            <b>Готово</b> на 100%.
            """;
        Assert.Equal("Какие действия нужны?\n1. Запуск\n2. Пауза\nИтог\nОткройте описание и проверьте результат.\nГотово на 100%.",
            SupertonicText.Prepare(text));
        Assert.Equal("Сначала затем конец", SupertonicText.Prepare("Сначала\0затем\t`var x=1;` конец"));
    }

    [Fact]
    public async Task Speak_ReusesOnlyLastShortMessage_AfterCleaningText()
    {
        List<string> messages = [];
        List<byte[]> played = [];
        async IAsyncEnumerable<byte[]> Generate(string text, [EnumeratorCancellation] CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            messages.Add(text);
            await Task.Yield();
            yield return [1, 2, 3];
        }

        var speech = new SupertonicSpeechOutput(Generate, (wave, _) =>
        {
            played.Add(wave);
            return Task.CompletedTask;
        });
        await speech.SpeakAsync("[platform] Где запустить игру?", Ct);
        await speech.SpeakAsync("Где **запустить** игру?", Ct);
        await speech.SpeakAsync("Какая механика нужна?", Ct);
        Assert.Equal(["Где запустить игру?", "Какая механика нужна?"], messages);
        Assert.Equal(3, played.Count);
        Assert.Same(played[0], played[1]);
        Assert.NotSame(played[1], played[2]);
    }

    [Fact]
    public async Task Speak_GeneratesOneChunkAhead_WhilePlayingInOrder()
    {
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var second = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var finished = false;
        List<byte> played = [];
        async IAsyncEnumerable<byte[]> Generate(string text, [EnumeratorCancellation] CancellationToken ct)
        {
            yield return [1];
            await started.Task.WaitAsync(TimeSpan.FromSeconds(5), ct);
            second.SetResult();
            yield return [2];
            Assert.True(finished);
            yield return [3];
        }
        var speech = new SupertonicSpeechOutput(Generate, async (wave, ct) =>
        {
            played.Add(wave[0]);
            if (wave[0] == 1)
            {
                started.SetResult();
                await second.Task.WaitAsync(TimeSpan.FromSeconds(5), ct);
                finished = true;
            }
        });
        await speech.SpeakAsync("Итоги", Ct);
        Assert.Equal(new byte[] { 1, 2, 3 }, played);
    }

    [Fact]
    public async Task Stop_CancelsPlaybackAndNextSynthesis_AndAllowsNewQuestion()
    {
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        var active = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var stopped = false;
        var disposed = false;
        async IAsyncEnumerable<byte[]> Generate(string text, [EnumeratorCancellation] CancellationToken ct)
        {
            yield return [1];
            if (text == "Второй вопрос") yield break;
            try
            {
                active.SetResult();
                await Task.Delay(Timeout.Infinite, ct);
            }
            finally { disposed = true; }
        }

        var speech = new SupertonicSpeechOutput(Generate, async (_, ct) =>
        {
            if (stopped) return;
            try { await Task.Delay(Timeout.Infinite, ct); }
            finally { stopped = true; }
        });
        var playback = speech.SpeakAsync("Первый вопрос", cancel.Token);
        await active.Task.WaitAsync(TimeSpan.FromSeconds(5), Ct);
        cancel.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => playback);
        Assert.True(disposed);
        Assert.True(stopped);
        await speech.SpeakAsync("Второй вопрос", Ct);
    }

    [Fact]
    public async Task Speak_PlaybackErrorCancelsSynthesis_AndInvalidInputDoesNotStartSynthesis()
    {
        var attempts = 0;
        async IAsyncEnumerable<byte[]> Generate(string text, [EnumeratorCancellation] CancellationToken ct)
        {
            attempts++;
            yield return [1];
            await Task.Delay(Timeout.Infinite, ct);
        }
        var speech = new SupertonicSpeechOutput(Generate, (_, _) => throw new InvalidOperationException("Нет звука"));
        await Assert.ThrowsAsync<InvalidOperationException>(() => speech.SpeakAsync("```\nне читать\n```", Ct));
        Assert.Equal(0, attempts);
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => speech.SpeakAsync("Вопрос", Ct));
        Assert.Equal("Нет звука", error.Message);
        Assert.Equal(1, attempts);
    }

    [Fact]
    public void Player_RequiresPcmMonoWavAndReadsItsSampleRate()
    {
        var wave = SupertonicSynthesis.EncodeWave([0.0f, -0.5f, 1.0f], 32000);
        Assert.Equal(32000u, SupertonicWavePlayer.ReadSampleRate(wave));
        wave[22] = 2;
        Assert.Throws<InvalidDataException>(() => SupertonicWavePlayer.ReadSampleRate(wave));
        Assert.Throws<InvalidDataException>(() => SupertonicWavePlayer.ReadSampleRate(wave.AsSpan(0, 30)));
    }

    [Fact]
    public async Task Speak_MissingModelUsesCleanTextAndRetriesModelAfterInstallation()
    {
        List<string> spoken = [];
        var installed = false;
        async IAsyncEnumerable<byte[]> Generate(string text, [EnumeratorCancellation] CancellationToken ct)
        {
            await Task.Yield();
            ct.ThrowIfCancellationRequested();
            if (!installed) throw new DirectoryNotFoundException("/private/models");
            yield return [1];
        }

        var speech = new SupertonicSpeechOutput(Generate, (_, _) =>
        {
            spoken.Add("Supertonic");
            return Task.CompletedTask;
        }, (text, _) =>
        {
            spoken.Add(text);
            return Task.CompletedTask;
        });

        await Assert.ThrowsAsync<InvalidOperationException>(() => speech.SpeakAsync("`только код`", Ct));
        await speech.SpeakAsync("[meta] **Привет** `код` https://example.org\n```\nсекрет\n```", Ct);
        installed = true;
        await speech.SpeakAsync("Привет", Ct);
        Assert.Equal(["Привет", "Supertonic"], spoken);
    }

    [Fact]
    public async Task Speak_StopsSystemVoiceAndDoesNotRestartAfterCancellation()
    {
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        var active = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var attempts = 0;
        var speech = new SupertonicSpeechOutput((_, _) => throw new DirectoryNotFoundException(),
            (_, _) => throw new InvalidOperationException(), async (_, ct) =>
            {
                attempts++;
                active.SetResult();
                await Task.Delay(Timeout.Infinite, ct);
            });
        var reading = speech.SpeakAsync("Вопрос", stop.Token);
        await active.Task.WaitAsync(TimeSpan.FromSeconds(5), Ct);
        stop.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => reading);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => speech.SpeakAsync("Вопрос", stop.Token));
        Assert.Equal(1, attempts);
    }

    [Fact]
    public async Task Speak_FailedPlaybackAndFallbackShowOnlyLocalizedError()
    {
        async IAsyncEnumerable<byte[]> Generate(string text, [EnumeratorCancellation] CancellationToken ct)
        {
            yield return [1];
            await Task.Delay(Timeout.Infinite, ct);
        }
        var speech = new SupertonicSpeechOutput(Generate, (_, _) => throw new InvalidOperationException("WinMM"),
            (_, _) => throw new IOException("/usr/bin/say"));
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => speech.SpeakAsync("Вопрос", Ct));
        Assert.Equal("Проверьте системный голос и устройство вывода звука.", error.Message);
    }

    [Fact]
    public async Task Speak_DoesNotRepeatCompletedChunksOnLateFailure()
    {
        async IAsyncEnumerable<byte[]> Generate(string text, [EnumeratorCancellation] CancellationToken ct)
        {
            yield return [1];
            await Task.Yield();
            ct.ThrowIfCancellationRequested();
            throw new InvalidDataException();
        }

        var fallback = false;
        var speech = new SupertonicSpeechOutput(Generate, (_, _) => Task.CompletedTask, (_, _) =>
        {
            fallback = true;
            return Task.CompletedTask;
        });
        await Assert.ThrowsAsync<InvalidOperationException>(() => speech.SpeakAsync("Вопрос", Ct));
        Assert.False(fallback);
    }

    [Fact(Explicit = true)]
    public async Task MacSystemVoice_RendersToFileAndCanBeCancelled()
    {
        if (!OperatingSystem.IsMacOS()) return;

        var directory = Directory.CreateTempSubdirectory();
        try
        {
            var file = Path.Combine(directory.FullName, "voice test.aiff");
            await SystemSpeech.SayAsync("Проверка синтеза речи.", true, Ct, file);
            Assert.True(new FileInfo(file).Length > 4096);

            using var stop = CancellationTokenSource.CreateLinkedTokenSource(Ct);
            stop.CancelAfter(200);
            var longText = string.Concat(Enumerable.Repeat("Проверка остановки. ", 1000));
            var synthesis = SystemSpeech.SayAsync(longText, true, stop.Token, Path.Combine(directory.FullName, "cancel.aiff"));
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => synthesis);
        }
        finally
        {
            directory.Delete(true);
        }
    }

    [Fact(Explicit = true)]
    public async Task NativePlayer_PlaysSilenceAndCanBeCancelled()
    {
        if (!OperatingSystem.IsMacOS() && !OperatingSystem.IsWindows()) return;

        await SupertonicWavePlayer.PlayAsync(SupertonicSynthesis.EncodeWave(new float[6400], 32000), Ct);
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        stop.CancelAfter(200);
        var playback = SupertonicWavePlayer.PlayAsync(SupertonicSynthesis.EncodeWave(new float[160000], 32000), stop.Token);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => playback);
    }
}
