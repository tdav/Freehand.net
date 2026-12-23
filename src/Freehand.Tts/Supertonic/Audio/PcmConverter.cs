namespace Supertonic.Tts.Audio;

public static class PcmConverter
{
    /// <summary>Converts float samples in [-1,1] to little-endian 16-bit PCM bytes.</summary>
    public static byte[] FloatTo16BitPcm(float[] samples)
    {
        var bytes = new byte[samples.Length * 2];
        for (int i = 0; i < samples.Length; i++)
        {
            float clamped = Math.Max(-1.0f, Math.Min(1.0f, samples[i]));
            short value = (short)(clamped * 32767);
            bytes[i * 2] = (byte)(value & 0xFF);
            bytes[i * 2 + 1] = (byte)((value >> 8) & 0xFF);
        }
        return bytes;
    }
}
