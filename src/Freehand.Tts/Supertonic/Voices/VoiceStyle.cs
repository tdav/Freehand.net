using System.Text.Json;

namespace Supertonic.Tts.Voices;

/// <summary>A single preset voice embedding (style_ttl + style_dp), batch size 1.</summary>
public sealed class VoiceStyle
{
    public float[] Ttl { get; }
    public int[] TtlShape { get; }
    public float[] Dp { get; }
    public int[] DpShape { get; }

    public VoiceStyle(float[] ttl, int[] ttlShape, float[] dp, int[] dpShape)
    {
        Ttl = ttl;
        TtlShape = ttlShape;
        Dp = dp;
        DpShape = dpShape;
    }

    public static VoiceStyle FromFile(string path)
    {
        var json = File.ReadAllText(path);
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        var (ttl, ttlShape) = ParseField(root.GetProperty("style_ttl"));
        var (dp, dpShape) = ParseField(root.GetProperty("style_dp"));
        return new VoiceStyle(ttl, ttlShape, dp, dpShape);
    }

    private static (float[] data, int[] shape) ParseField(JsonElement field)
    {
        var shape = field.GetProperty("dims").EnumerateArray()
            .Select(d => (int)d.GetInt64()).ToArray();

        var flat = new List<float>();
        foreach (var batch in field.GetProperty("data").EnumerateArray())
        {
            foreach (var row in batch.EnumerateArray())
            {
                foreach (var value in row.EnumerateArray())
                {
                    flat.Add(value.GetSingle());
                }
            }
        }
        return (flat.ToArray(), shape);
    }
}
