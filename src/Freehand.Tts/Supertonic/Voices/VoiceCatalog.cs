namespace Supertonic.Tts.Voices;

public sealed record VoiceDescriptor(string Id, string Gender);

/// <summary>The ten preset Supertonic voices.</summary>
public static class VoiceCatalog
{
    public static readonly IReadOnlyList<VoiceDescriptor> All = new[]
    {
        new VoiceDescriptor("M1", "Male"), new VoiceDescriptor("M2", "Male"),
        new VoiceDescriptor("M3", "Male"), new VoiceDescriptor("M4", "Male"),
        new VoiceDescriptor("M5", "Male"), new VoiceDescriptor("F1", "Female"),
        new VoiceDescriptor("F2", "Female"), new VoiceDescriptor("F3", "Female"),
        new VoiceDescriptor("F4", "Female"), new VoiceDescriptor("F5", "Female")
    };

    public static bool IsKnown(string id) => All.Any(v => v.Id == id);
}
