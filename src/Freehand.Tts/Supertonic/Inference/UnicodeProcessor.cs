using System.Text.Json;

namespace Supertonic.Tts.Inference;

/// <summary>Maps normalized, language-tagged text to model token ids.</summary>
public sealed class UnicodeProcessor
{
    private readonly long[] indexer;

    public UnicodeProcessor(long[] indexer)
    {
        this.indexer = indexer;
    }

    public static UnicodeProcessor FromFile(string unicodeIndexerPath)
    {
        var json = File.ReadAllText(unicodeIndexerPath);
        var indexerArray = JsonSerializer.Deserialize<long[]>(json)
            ?? throw new InvalidOperationException("Failed to load unicode indexer");
        return new UnicodeProcessor(indexerArray);
    }

    /// <summary>Returns token ids and a [1][1][len] text mask for a single utterance.</summary>
    public (long[] textIds, float[][][] textMask) Encode(string text, string lang)
    {
        var normalized = TextNormalizer.Normalize(text, lang);
        var ids = new long[normalized.Length];
        for (int j = 0; j < normalized.Length; j++)
        {
            int code = normalized[j];
            if (code >= 0 && code < this.indexer.Length)
            {
                ids[j] = this.indexer[code];
            }
        }

        var mask = TensorHelpers.LengthToMask(new long[] { normalized.Length });
        return (ids, mask);
    }
}
