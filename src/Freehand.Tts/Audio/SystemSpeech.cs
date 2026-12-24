using System.Diagnostics;
using System.Runtime.Versioning;
using System.Text;

namespace Freehand.Tts.Audio;

internal static class SystemSpeech
{
    internal static Task SpeakAsync(string text, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var russian = text.Any(c => c is >= '\u0400' and <= '\u04ff');
        if (OperatingSystem.IsMacOS())
            return SayAsync(text, russian, ct);
        if (OperatingSystem.IsWindows())
        {
            WindowsSpeech.Speak(text, russian, ct);
            return Task.CompletedTask;
        }
        throw new PlatformNotSupportedException("Озвучка доступна в macOS и Windows.");
    }

    [SupportedOSPlatform("macos")]
    internal static async Task SayAsync(string text, bool russian, CancellationToken ct, string? outputFile = null)
    {
        var start = new ProcessStartInfo("/usr/bin/say")
        {
            UseShellExecute = false,
            RedirectStandardInput = true,
            RedirectStandardError = true,
            StandardInputEncoding = new UTF8Encoding(false),
        };
        if (russian)
        {
            start.ArgumentList.Add("-v");
            start.ArgumentList.Add("Milena");
        }
        if (outputFile != null)
        {
            start.ArgumentList.Add("-o");
            start.ArgumentList.Add(outputFile);
        }

        // Keep message contents out of command lines and disable embedded [[speech commands]].
        ct.ThrowIfCancellationRequested();
        using var process = Process.Start(start) ?? throw new InvalidOperationException("Системный голос недоступен.");
        var errors = process.StandardError.ReadToEndAsync(CancellationToken.None);
        try
        {
            await process.StandardInput.WriteAsync(text.Replace('[', ' ').Replace(']', ' ').AsMemory(), ct);
            process.StandardInput.Close();
            await process.WaitForExitAsync(ct);
            if (process.ExitCode != 0) throw new InvalidOperationException("Системный голос недоступен.");
        }
        finally
        {
            if (!process.HasExited)
            {
                process.Kill();
                await process.WaitForExitAsync(CancellationToken.None);
            }
            await errors;
        }
    }
}
