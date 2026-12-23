namespace Supertonic.Tts.Inference;

/// <summary>Languages supported by the Supertonic 3 model (ported from the official example).</summary>
public static class SupportedLanguages
{
    public static readonly string[] All =
    {
        "en", "ko", "ja", "ar", "bg", "cs", "da", "de", "el", "es", "et", "fi", "fr",
        "hi", "hr", "hu", "id", "it", "lt", "lv", "nl", "pl", "pt", "ro", "ru", "sk",
        "sl", "sv", "tr", "uk", "vi", "na"
    };

    public static bool IsSupported(string lang) => Array.IndexOf(All, lang) >= 0;
}
