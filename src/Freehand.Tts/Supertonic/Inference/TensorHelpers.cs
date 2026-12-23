namespace Supertonic.Tts.Inference;

/// <summary>Mask helpers ported from the official example.</summary>
public static class TensorHelpers
{
    public static float[][][] LengthToMask(long[] lengths, long maxLen = -1)
    {
        if (maxLen == -1) maxLen = lengths.Max();

        var mask = new float[lengths.Length][][];
        for (int i = 0; i < lengths.Length; i++)
        {
            mask[i] = new float[1][];
            mask[i][0] = new float[maxLen];
            for (int j = 0; j < maxLen; j++)
            {
                mask[i][0][j] = j < lengths[i] ? 1.0f : 0.0f;
            }
        }
        return mask;
    }

    public static float[][][] GetLatentMask(long[] wavLengths, int baseChunkSize, int chunkCompressFactor)
    {
        int latentSize = baseChunkSize * chunkCompressFactor;
        var latentLengths = wavLengths.Select(len => (len + latentSize - 1) / latentSize).ToArray();
        return LengthToMask(latentLengths);
    }
}
