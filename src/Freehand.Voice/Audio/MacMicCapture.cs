using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace Freehand.Voice.Audio;

/// <summary>AVFoundation преобразует поток выбранного устройства в 16 кГц mono float PCM.</summary>
[SupportedOSPlatform("macos")]
internal sealed unsafe partial class MacMicCapture : ILiveMicCapture
{
    private const string Library = "FreehandMic";
    private readonly RecordingBuffer recording = new();
    private volatile float rmsDb = -120;
    private nint recorder;
    private GCHandle context;

    public double CurrentRmsDb => this.rmsDb;

    public int CapturedSampleCount => this.recording.SampleCount;

    public float[] ReadSamples(int start, int count) => this.recording.ReadSamples(start, count);

    public IReadOnlyList<DeviceInfo> EnumerateDevices()
    {
        var devices = new List<DeviceInfo>();
        var handle = GCHandle.Alloc(devices);
        try
        {
            FreehandMicDevices(GCHandle.ToIntPtr(handle), &AddDevice);
            return devices;
        }
        finally
        {
            handle.Free();
        }
    }

    [UnmanagedCallersOnly]
    private static void AddDevice(nint context, nint uid, nint name)
    {
        var devices = (List<DeviceInfo>)GCHandle.FromIntPtr(context).Target!;
        if (Marshal.PtrToStringUTF8(uid) is { Length: > 0 } id)
        {
            devices.Add(new DeviceInfo(id, Marshal.PtrToStringUTF8(name) ?? id));
        }
    }

    public static Task RequestAccessAsync()
    {
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var handle = GCHandle.Alloc(completion);
        try
        {
            // Запрос может пережить отмену диктовки. Контекст освобождает только ответ macOS.
            FreehandMicRequestAccess(GCHandle.ToIntPtr(handle), &AccessCompleted);
            return completion.Task;
        }
        catch
        {
            handle.Free();
            throw;
        }
    }

    [UnmanagedCallersOnly]
    private static void AccessCompleted(nint context, int granted)
    {
        var handle = GCHandle.FromIntPtr(context);
        var completion = (TaskCompletionSource)handle.Target!;
        handle.Free();
        if (granted == 1)
        {
            completion.SetResult();
            return;
        }

        completion.SetException(new UnauthorizedAccessException(granted < 0
            ? "Для доступа к микрофону запустите Freehand.app."
            : "Разрешите Freehand доступ к микрофону в настройках macOS → Конфиденциальность и безопасность → Микрофон."));
    }

    public void Start(string deviceId)
    {
        if (this.recorder != 0)
        {
            throw new InvalidOperationException("Запись уже запущена.");
        }

        this.recording.Clear();
        this.context = GCHandle.Alloc(this);
        try
        {
            this.recorder = FreehandMicStart(deviceId, GCHandle.ToIntPtr(this.context), &Receive);
            if (this.recorder == 0)
            {
                throw new IOException("Не удалось включить микрофон. Проверьте подключение или выберите другое устройство.");
            }
        }
        catch
        {
            this.context.Free();
            throw;
        }
    }

    [UnmanagedCallersOnly]
    private static void Receive(nint context, float* samples, int count)
    {
        var mic = (MacMicCapture)GCHandle.FromIntPtr(context).Target!;
        var packet = new ReadOnlySpan<float>(samples, count).ToArray();
        double energy = 0;
        foreach (var sample in packet)
        {
            energy += sample * sample;
        }

        mic.rmsDb = (float)(10 * Math.Log10(Math.Max(energy / count, 1e-12)));
        mic.recording.Append(packet);
    }

    public float[] StopAndDrain()
    {
        this.Stop();
        return this.recording.Drain();
    }

    public void Dispose()
    {
        this.Stop();
        this.recording.Clear();
    }

    private void Stop()
    {
        if (Interlocked.Exchange(ref this.recorder, 0) is var handle && handle != 0)
        {
            FreehandMicStop(handle);
            this.context.Free();
            this.rmsDb = -120;
        }
    }

    [LibraryImport(Library)]
    private static partial void FreehandMicDevices(nint context, delegate* unmanaged<nint, nint, nint, void> emit);

    [LibraryImport(Library)]
    private static partial void FreehandMicRequestAccess(nint context, delegate* unmanaged<nint, int, void> done);

    [LibraryImport(Library, StringMarshalling = StringMarshalling.Utf8)]
    private static partial nint FreehandMicStart(string uid, nint context, delegate* unmanaged<nint, float*, int, void> samples);

    [LibraryImport(Library)]
    private static partial void FreehandMicStop(nint recorder);
}
