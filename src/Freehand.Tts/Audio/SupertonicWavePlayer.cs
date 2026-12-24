using System.Buffers.Binary;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace Freehand.Tts.Audio;

internal static class SupertonicWavePlayer
{
    private const uint WaveMapper = uint.MaxValue;
    private const uint CallbackEvent = 0x50000;
    private const uint HeaderDone = 0x00000001;
    private const int HeaderLength = 44;

    internal static Task PlayAsync(byte[] wave, CancellationToken ct) => Task.Run(() =>
    {
        if (OperatingSystem.IsMacOS()) MacWavePlayer.Play(wave, ct);
        else if (OperatingSystem.IsWindows()) Play(wave, ct);
        else throw new PlatformNotSupportedException("Озвучка доступна в macOS и Windows.");
    }, ct);

    internal static uint ReadSampleRate(ReadOnlySpan<byte> wav)
    {
        if (wav.Length <= HeaderLength || wav.Length % 2 != 0 ||
            !wav[..4].SequenceEqual("RIFF"u8) || !wav[8..16].SequenceEqual("WAVEfmt "u8) ||
            BinaryPrimitives.ReadUInt32LittleEndian(wav[16..]) != 16 ||
            BinaryPrimitives.ReadUInt16LittleEndian(wav[20..]) != 1 ||
            BinaryPrimitives.ReadUInt16LittleEndian(wav[22..]) != 1 ||
            BinaryPrimitives.ReadUInt16LittleEndian(wav[34..]) != 16 ||
            !wav[36..40].SequenceEqual("data"u8) ||
            BinaryPrimitives.ReadUInt32LittleEndian(wav[40..]) != wav.Length - HeaderLength)
            throw new InvalidDataException("Supertonic вернул неверный формат WAV. Требуется моно PCM 16 бит.");
        return BinaryPrimitives.ReadUInt32LittleEndian(wav[24..]);
    }

    private static void Play(byte[] wave, CancellationToken ct)
    {
        var rate = ReadSampleRate(wave);
        if (waveOutGetNumDevs() == 0)
            throw new InvalidOperationException("В Windows нет доступного устройства вывода. Подключите наушники или динамики и повторите озвучку.");
        var format = new WaveFormat
        {
            FormatTag = 1, Channels = 1, SamplesPerSecond = rate, BytesPerSecond = checked(rate * 2),
            BlockAlign = 2, BitsPerSample = 16,
        };
        using var completed = new AutoResetEvent(false);
        Check(waveOutOpen(out var device, WaveMapper, ref format, completed.SafeWaitHandle, 0, CallbackEvent));
        var samples = GCHandle.Alloc(wave, GCHandleType.Pinned);
        try
        {
            // WinMM retains both pointers until the header is unprepared. No file or PCM copy is needed.
            var headers = GC.AllocateArray<WaveHeader>(1, pinned: true);
            ref var header = ref headers[0];
            header.Data = samples.AddrOfPinnedObject() + HeaderLength;
            header.BufferLength = (uint)(wave.Length - HeaderLength);
            var size = (uint)Marshal.SizeOf<WaveHeader>();
            Check(waveOutPrepareHeader(device, ref header, size));
            try
            {
                ct.ThrowIfCancellationRequested();
                Check(waveOutWrite(device, ref header, size));
                WaitHandle[] events = [completed, ct.WaitHandle];
                // CALLBACK_EVENT also signals device open. Only WHDR_DONE marks a completed buffer.
                while ((Volatile.Read(ref header.Flags) & HeaderDone) == 0)
                {
                    WaitHandle.WaitAny(events);
                    ct.ThrowIfCancellationRequested();
                }
            }
            finally
            {
                if ((header.Flags & HeaderDone) == 0) waveOutReset(device);
                Check(waveOutUnprepareHeader(device, ref header, size));
            }
        }
        finally
        {
            waveOutClose(device);
            samples.Free();
        }
    }

    private static void Check(uint error)
    {
        if (error != 0)
            throw new InvalidOperationException($"Не удалось воспроизвести речь. Проверьте устройство вывода Windows (WinMM {error}).");
    }

    [StructLayout(LayoutKind.Sequential, Pack = 2)]
    private struct WaveFormat
    {
        public ushort FormatTag, Channels;
        public uint SamplesPerSecond, BytesPerSecond;
        public ushort BlockAlign, BitsPerSample, ExtraSize;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct WaveHeader
    {
        public nint Data;
        public uint BufferLength, BytesRecorded;
        public nuint User;
        public uint Flags, Loops;
        public nint Next, Reserved;
    }

    [DllImport("winmm.dll", ExactSpelling = true)]
    private static extern uint waveOutGetNumDevs();

    [DllImport("winmm.dll", ExactSpelling = true)]
    private static extern uint waveOutOpen(out nint device, uint id, ref WaveFormat format, SafeWaitHandle callback, nuint instance, uint flags);

    [DllImport("winmm.dll", ExactSpelling = true)]
    private static extern uint waveOutPrepareHeader(nint device, ref WaveHeader header, uint size);

    [DllImport("winmm.dll", ExactSpelling = true)]
    private static extern uint waveOutWrite(nint device, ref WaveHeader header, uint size);

    [DllImport("winmm.dll", ExactSpelling = true)]
    private static extern uint waveOutReset(nint device);

    [DllImport("winmm.dll", ExactSpelling = true)]
    private static extern uint waveOutUnprepareHeader(nint device, ref WaveHeader header, uint size);

    [DllImport("winmm.dll", ExactSpelling = true)]
    private static extern uint waveOutClose(nint device);
}
