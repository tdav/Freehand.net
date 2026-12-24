using System.Security.Cryptography;

namespace Freehand.Tts;

/// <summary>Downloads only the published Supertonic 3 inference files, voice presets and license.</summary>
public static class SupertonicModelInstaller
{
    private const string Source = "https://huggingface.co/Supertone/supertonic-3/resolve/3cadd1ee6394adea1bd021217a0e650ede09a323/";
    private static readonly HttpClient Client = new();

    internal sealed record Asset(string Name, long Size, string Sha256);

    internal static readonly Asset[] Files =
    [
        new("LICENSE", 15007, "0d944a9110fed9a9602d60e0423a272903e7bd21ab060490774efc77c2275e9f"),
        new("onnx/duration_predictor.onnx", 3700147, "c3eb91414d5ff8a7a239b7fe9e34e7e2bf8a8140d8375ffb14718b1c639325db"),
        new("onnx/text_encoder.onnx", 36416150, "c7befd5ea8c3119769e8a6c1486c4edc6a3bc8365c67621c881bbb774b9902ff"),
        new("onnx/tts.json", 8253, "42078d3aef1cd43ab43021f3c54f47d2d75ceb4e75f627f118890128b06a0d09"),
        new("onnx/unicode_indexer.json", 277676, "9bf7346e43883a81f8645c81224f786d43c5b57f3641f6e7671a7d6c493cb24f"),
        new("onnx/vector_estimator.onnx", 256534781, "883ac868ea0275ef0e991524dc64f16b3c0376efd7c320af6b53f5b780d7c61c"),
        new("onnx/vocoder.onnx", 101424195, "085de76dd8e8d5836d6ca66826601f615939218f90e519f70ee8a36ed2a4c4ba"),
        new("voice_styles/F1.json", 292046, "bbdec6ee00231c2c742ad05483df5334cab3b52fda3ba38e6a07059c4563dbc2"),
        new("voice_styles/F2.json", 292423, "7c722c6a72707b1a77f035d67f0d1351ba187738e06f7683e8c72b1df3477fc6"),
        new("voice_styles/F3.json", 290794, "12f6ef2573baa2defa1128069cb59f203e3ab67c92af77b42df8a0e3a2f7c6ab"),
        new("voice_styles/F4.json", 291808, "c2fa764c1225a76dfc3e2c73e8aa4f70d9ee48793860eb34c295fff01c2e032b"),
        new("voice_styles/F5.json", 291479, "45966e73316415626cf41a7d1c6f3b4c70dbc1ba2bee5c1978ef0ce33244fc8d"),
        new("voice_styles/M1.json", 291748, "e35604687f5d23694b8e91593a93eec0e4eca6c0b02bb8ed69139ab2ea6b0a5b"),
        new("voice_styles/M2.json", 292055, "b76cbf62bac707c710cf0ae5aba5e31eea1a6339a9734bfae33ab98499534a50"),
        new("voice_styles/M3.json", 290198, "ea1ac35ccb91b0d7ecad533a2fbd0eec10c91513d8951e3b25fbba99954e159b"),
        new("voice_styles/M4.json", 291522, "ca8eefad4fcd989c9379032ff3e50738adc547eeb5e221b82593a6d7b3bac303"),
        new("voice_styles/M5.json", 291469, "dd22b92740314321f8ae11c5e87f8dd60d060f15dd3a632b5adf77f471f77af2"),
    ];

    public static long DownloadSize => Files.Sum(file => file.Size);

    // A manual checkout may have different line endings in JSON files. Full SHA-256
    // verification belongs to the explicit installation/repair operation.
    internal static bool HasModelFiles(string directory) => Files.All(file =>
    {
        if (file.Name == "LICENSE") return true;
        var info = new FileInfo(Path.Combine(directory, file.Name));
        return info.Exists && (file.Name.EndsWith(".json", StringComparison.Ordinal)
            ? info.Length > 0
            : info.Length == file.Size);
    });

    public static Task InstallAsync(IProgress<int>? progress, CancellationToken cancellationToken) =>
        InstallAsync(SupertonicSynthesis.ModelsDirectory, Client, Files, progress, cancellationToken);

    internal static async Task InstallAsync(string directory, HttpClient client, Asset[] files,
        IProgress<int>? progress, CancellationToken cancellationToken)
    {
        // Never modify files inside a signed application bundle.
        var bundled = string.Equals(Path.TrimEndingDirectorySeparator(directory),
            SupertonicSynthesis.BundledDirectory, StringComparison.OrdinalIgnoreCase);
        var total = files.Sum(file => file.Size);
        long completed = 0;
        int previous = -1;
        var buffer = new byte[128 * 1024];
        foreach (var file in files)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var path = Path.Combine(directory, file.Name);
            if (file.Name == "LICENSE")
            {
                if (bundled) continue;
                if (File.Exists(path) && !await MatchesAsync(path, file, cancellationToken).ConfigureAwait(false))
                    path += ".supertonic-3";
            }
            if (!await MatchesAsync(path, file, cancellationToken).ConfigureAwait(false))
            {
                if (bundled)
                    throw new InvalidDataException($"Встроенный файл {file.Name} повреждён. Укажите другую папку в FREEHAND_TTS_MODELS.");
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                // Publish only verified files. A retry can reuse every completed file.
                var temporary = path + "." + Guid.NewGuid().ToString("N") + ".part";
                try
                {
                    await DownloadAsync(client, file, temporary, buffer, Report, cancellationToken).ConfigureAwait(false);
                    cancellationToken.ThrowIfCancellationRequested();
                    File.Move(temporary, path, overwrite: true);
                }
                finally
                {
                    File.Delete(temporary);
                }
            }
            completed += file.Size;
            Report(0);
        }
        progress?.Report(100);

        void Report(long bytes)
        {
            var percent = (int)Math.Min(99, (completed + bytes) * 100 / total);
            if (percent == previous) return;
            previous = percent;
            progress?.Report(percent);
        }
    }

    private static async Task<bool> MatchesAsync(string path, Asset file, CancellationToken cancellationToken)
    {
        var info = new FileInfo(path);
        if (!info.Exists || info.Length != file.Size) return false;
        await using var stream = File.OpenRead(path);
        var digest = await SHA256.HashDataAsync(stream, cancellationToken).ConfigureAwait(false);
        return digest.AsSpan().SequenceEqual(Convert.FromHexString(file.Sha256));
    }

    private static async Task DownloadAsync(HttpClient client, Asset file, string path, byte[] buffer,
        Action<long> report, CancellationToken cancellationToken)
    {
        using var response = await client.GetAsync(Source + file.Name, HttpCompletionOption.ResponseHeadersRead,
            cancellationToken).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        if (response.Content.Headers.ContentLength is long length && length != file.Size)
            throw new InvalidDataException($"Неверный размер файла {file.Name}.");

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        await using var input = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        await using var output = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None,
            bufferSize: 4096, useAsync: true);
        long received = 0;
        while (true)
        {
            timeout.CancelAfter(TimeSpan.FromMinutes(1));
            var count = await input.ReadAsync(buffer, timeout.Token).ConfigureAwait(false);
            if (count == 0) break;
            received += count;
            if (received > file.Size) throw new InvalidDataException($"Неверный размер файла {file.Name}.");
            hash.AppendData(buffer, 0, count);
            await output.WriteAsync(buffer.AsMemory(0, count), cancellationToken).ConfigureAwait(false);
            report(received);
        }
        if (received != file.Size || !hash.GetHashAndReset().AsSpan().SequenceEqual(Convert.FromHexString(file.Sha256)))
            throw new InvalidDataException($"Файл {file.Name} не прошёл проверку SHA-256.");
    }
}
