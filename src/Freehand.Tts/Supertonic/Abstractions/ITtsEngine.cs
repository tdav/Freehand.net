using Supertonic.Tts.Voices;

namespace Supertonic.Tts.Abstractions;

public interface ITtsEngine
{
    bool IsReady { get; }
    int SampleRate { get; }
    IReadOnlyList<VoiceDescriptor> Voices { get; }

    /// <summary>Loads model sessions and voices from the given directory. Call once at startup.</summary>
    void Initialize(string modelsPath);

    /// <summary>Synthesizes mono float PCM at <see cref="SampleRate"/>.</summary>
    Task<float[]> SynthesizeAsync(string text, string voice, string language, float speed, CancellationToken ct);
}
