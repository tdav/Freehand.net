using System.Runtime.CompilerServices;
using Supertonic.Tts.Audio;
using Supertonic.Tts.Inference;

namespace Freehand.Tts;

/// <summary>Process-wide CPU inference. The model releases its heavy ONNX sessions while idle.</summary>
public static class SupertonicSynthesis
{
    private static readonly Lock Sync = new();
    private static Task<SupertonicTtsEngine>? loading;
    internal static readonly string BundledDirectory = Path.Combine(AppContext.BaseDirectory, "models", "supertonic-3");

    public static bool IsModelInstalled => SupertonicModelInstaller.HasModelFiles(ModelsDirectory);

    public static string ModelsDirectory
    {
        get
        {
            var configured = Environment.GetEnvironmentVariable("FREEHAND_TTS_MODELS");
            if (!string.IsNullOrWhiteSpace(configured)) return Path.GetFullPath(configured);
            return SupertonicModelInstaller.HasModelFiles(BundledDirectory) ? BundledDirectory : Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "Freehand", "Models", "supertonic-3");
        }
    }

    /// <summary>Each result is independently playable mono PCM in a WAV container.</summary>
    public static async IAsyncEnumerable<byte[]> GenerateAsync(string text,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(text);
        cancellationToken.ThrowIfCancellationRequested();
        Task<SupertonicTtsEngine> ready;
        lock (Sync)
        {
            // Cancellation belongs to the reader. Another reader may still need the same load.
            if (loading is null || loading.IsFaulted) loading = Task.Run(Load);
            ready = loading;
        }
        var engine = await ready.WaitAsync(cancellationToken).ConfigureAwait(false);
        foreach (var chunk in TextChunker.ChunkText(text, 180))
        {
            cancellationToken.ThrowIfCancellationRequested();
            var pcm = await engine.SynthesizeAsync(chunk, "F1", "ru", 1.0f, cancellationToken).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            if (pcm.Length == 0) throw new InvalidDataException("Supertonic вернул пустой фрагмент.");
            yield return EncodeWave(pcm, engine.SampleRate);
        }
    }

    private static SupertonicTtsEngine Load()
    {
        var directory = ModelsDirectory;
        if (!SupertonicModelInstaller.HasModelFiles(directory))
            throw new DirectoryNotFoundException($"Модель Supertonic 3 отсутствует или неполна в {directory}. Установите её в разделе «Голос» или укажите каталог в FREEHAND_TTS_MODELS.");
        var engine = new SupertonicTtsEngine(new TtsEngineSettings(InferenceSteps: 8, MaxConcurrency: 1,
            IntraOpThreads: Math.Clamp(Environment.ProcessorCount / 2, 1, 4), IdleUnload: TimeSpan.FromMinutes(10)));
        try
        {
            engine.Initialize(directory);
            return engine;
        }
        catch
        {
            engine.Dispose();
            throw;
        }
    }

    internal static byte[] EncodeWave(float[] samples, int sampleRate)
    {
        var data = PcmConverter.FloatTo16BitPcm(samples);
        var result = new byte[checked(data.Length + 44)];
        using var stream = new MemoryStream(result);
        using var writer = new BinaryWriter(stream);
        writer.Write("RIFF"u8);
        writer.Write(result.Length - 8);
        writer.Write("WAVEfmt "u8);
        writer.Write(16);
        writer.Write((short)1); // PCM
        writer.Write((short)1); // mono
        writer.Write(sampleRate);
        writer.Write(sampleRate * 2);
        writer.Write((short)2);
        writer.Write((short)16);
        writer.Write("data"u8);
        writer.Write(data.Length);
        writer.Write(data);
        return result;
    }
}
