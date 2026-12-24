using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace Freehand.Tts.Audio;

/// <summary>AVAudioPlayer reads a copy of the WAV in memory. No chat audio is written to disk.</summary>
[SupportedOSPlatform("macos")]
internal static class MacWavePlayer
{
    private const string ObjC = "/usr/lib/libobjc.A.dylib";

    static MacWavePlayer()
    {
        NativeLibrary.Load("/System/Library/Frameworks/AVFAudio.framework/AVFAudio");
    }

    internal static void Play(byte[] wave, CancellationToken ct)
    {
        SupertonicWavePlayer.ReadSampleRate(wave);
        // This worker thread has no Cocoa event loop. Keep the pool and player on this thread.
        var pool = objc_autoreleasePoolPush();
        nint player = 0;
        try
        {
            var data = CopyBytes(objc_getClass("NSData"), sel_registerName("dataWithBytes:length:"),
                wave, (nuint)wave.Length);
            var allocated = Send(objc_getClass("AVAudioPlayer"), sel_registerName("alloc"));
            player = Init(allocated, sel_registerName("initWithData:error:"), data, 0);
            ct.ThrowIfCancellationRequested();
            if (player == 0 || !SendBool(player, sel_registerName("play")))
                throw new InvalidOperationException("Не удалось запустить воспроизведение в macOS.");

            var isPlaying = sel_registerName("isPlaying");
            while (SendBool(player, isPlaying))
            {
                if (ct.WaitHandle.WaitOne(25)) ct.ThrowIfCancellationRequested();
            }
        }
        finally
        {
            if (player != 0)
            {
                SendVoid(player, sel_registerName("stop"));
                SendVoid(player, sel_registerName("release"));
            }
            objc_autoreleasePoolPop(pool);
        }
    }

    [DllImport(ObjC)]
    private static extern nint objc_autoreleasePoolPush();

    [DllImport(ObjC)]
    private static extern void objc_autoreleasePoolPop(nint pool);

    [DllImport(ObjC)]
    private static extern nint objc_getClass(string name);

    [DllImport(ObjC)]
    private static extern nint sel_registerName(string name);

    [DllImport(ObjC, EntryPoint = "objc_msgSend")]
    private static extern nint CopyBytes(nint receiver, nint selector, byte[] bytes, nuint length);

    [DllImport(ObjC, EntryPoint = "objc_msgSend")]
    private static extern nint Init(nint receiver, nint selector, nint data, nint error);

    [DllImport(ObjC, EntryPoint = "objc_msgSend")]
    private static extern nint Send(nint receiver, nint selector);

    [DllImport(ObjC, EntryPoint = "objc_msgSend")]
    [return: MarshalAs(UnmanagedType.I1)]
    private static extern bool SendBool(nint receiver, nint selector);

    [DllImport(ObjC, EntryPoint = "objc_msgSend")]
    private static extern void SendVoid(nint receiver, nint selector);
}
