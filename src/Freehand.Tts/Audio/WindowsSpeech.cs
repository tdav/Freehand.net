using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace Freehand.Tts.Audio;

/// <summary>SAPI on the speech worker. COM calls and cleanup stay on the same MTA thread.</summary>
[SupportedOSPlatform("windows")]
internal static class WindowsSpeech
{
    private const uint Async = 1, PurgeBeforeSpeak = 2, IsNotXml = 16;
    private static readonly Guid SpVoice = new("96749377-3391-11D2-9EE3-00C04F797396");
    private static readonly Guid ISpVoice = new("6C44DF74-72B9-4992-A1EC-EF996E0422D4");
    private static readonly Guid SpCategory = new("A910187F-0C7A-45AC-92CC-59EDAFB77B53");
    private static readonly Guid ISpCategory = new("2D3D3845-39AF-4850-BBF9-40B49780011D");

    internal static void Speak(string text, bool russian, CancellationToken ct)
    {
        Marshal.ThrowExceptionForHR(CoInitializeEx(0, 0));
        nint voice = 0;
        try
        {
            Marshal.ThrowExceptionForHR(CoCreateInstance(in SpVoice, 0, 1, in ISpVoice, out voice));
            if (russian) PreferRussianVoice(voice);
            var speak = Method<SpeakText>(voice, 20);
            var wait = Method<WaitUntilDone>(voice, 32);
            ct.ThrowIfCancellationRequested();
            Marshal.ThrowExceptionForHR(speak(voice, text, Async | IsNotXml, 0));
            while (!ct.IsCancellationRequested)
            {
                var result = wait(voice, 25);
                Marshal.ThrowExceptionForHR(result);
                if (result == 0) return; // S_FALSE indicates a timeout.
            }
            speak(voice, null, PurgeBeforeSpeak, 0);
            ct.ThrowIfCancellationRequested();
        }
        finally
        {
            if (voice != 0) Marshal.Release(voice);
            CoUninitialize();
        }
    }

    private static void PreferRussianVoice(nint voice)
    {
        // Keep the default voice if the Russian language pack is missing.
        const string voices = @"HKEY_LOCAL_MACHINE\SOFTWARE\Microsoft\Speech\Voices";
        nint category = 0, tokens = 0, token = 0;
        try
        {
            if (CoCreateInstance(in SpCategory, 0, 1, in ISpCategory, out category) < 0 ||
                Method<SetId>(category, 15)(category, voices, 0) < 0 ||
                Method<EnumTokens>(category, 18)(category, "Language=419", 0, out tokens) < 0 ||
                Method<Item>(tokens, 7)(tokens, 0, out token) != 0) return;
            Method<SetVoice>(voice, 18)(voice, token);
        }
        finally
        {
            if (token != 0) Marshal.Release(token);
            if (tokens != 0) Marshal.Release(tokens);
            if (category != 0) Marshal.Release(category);
        }
    }

    // Slot indices include inherited methods from IUnknown, ISpNotifySource etc. (sapi.h).
    private static T Method<T>(nint instance, int slot) where T : Delegate =>
        Marshal.GetDelegateForFunctionPointer<T>(Marshal.ReadIntPtr(Marshal.ReadIntPtr(instance), slot * IntPtr.Size));

    private delegate int SpeakText(nint voice, [MarshalAs(UnmanagedType.LPWStr)] string? text, uint flags, nint stream);
    private delegate int WaitUntilDone(nint voice, uint milliseconds);
    private delegate int SetId(nint category, [MarshalAs(UnmanagedType.LPWStr)] string key, int create);
    private delegate int EnumTokens(nint category, [MarshalAs(UnmanagedType.LPWStr)] string filter, nint optional, out nint tokens);
    private delegate int Item(nint tokens, uint index, out nint token);
    private delegate int SetVoice(nint voice, nint token);

    [DllImport("ole32.dll")]
    private static extern int CoInitializeEx(nint reserved, uint flags);

    [DllImport("ole32.dll")]
    private static extern void CoUninitialize();

    [DllImport("ole32.dll")]
    private static extern int CoCreateInstance(in Guid clsid, nint outer, uint context, in Guid iid, out nint instance);
}
