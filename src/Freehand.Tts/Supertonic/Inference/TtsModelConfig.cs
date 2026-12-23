using System.Text.Json;

namespace Supertonic.Tts.Inference;

/// <summary>Subset of tts.json needed for inference geometry.</summary>
public sealed class TtsModelConfig
{
    public int SampleRate { get; init; }
    public int BaseChunkSize { get; init; }
    public int ChunkCompressFactor { get; init; }
    public int LatentDim { get; init; }

    public static TtsModelConfig Load(string ttsJsonPath)
    {
        var json = File.ReadAllText(ttsJsonPath);
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        var ae = root.GetProperty("ae");
        var ttl = root.GetProperty("ttl");

        return new TtsModelConfig
        {
            SampleRate = ae.GetProperty("sample_rate").GetInt32(),
            BaseChunkSize = ae.GetProperty("base_chunk_size").GetInt32(),
            ChunkCompressFactor = ttl.GetProperty("chunk_compress_factor").GetInt32(),
            LatentDim = ttl.GetProperty("latent_dim").GetInt32()
        };
    }
}
