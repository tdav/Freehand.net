using System.Security.Cryptography;
using Freehand.Tts;
using Supertonic.Tts.Voices;
using Xunit;
using static Freehand.Tts.SupertonicModelInstaller;

namespace Freehand.Tests;

public sealed class SupertonicModelInstallerTests : IDisposable
{
    private readonly string root = Directory.CreateTempSubdirectory("freehand-supertonic-").FullName;
    private static readonly byte[] Content = "verified"u8.ToArray();
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public void Dispose() => Directory.Delete(this.root, recursive: true);

    [Fact]
    public void ManifestCoversAllFilesRequiredByTheEngine()
    {
        string[] expected =
        [
            "onnx/tts.json", "onnx/unicode_indexer.json", "onnx/duration_predictor.onnx",
            "onnx/text_encoder.onnx", "onnx/vector_estimator.onnx", "onnx/vocoder.onnx",
            .. VoiceCatalog.All.Select(voice => $"voice_styles/{voice.Id}.json"),
        ];
        Assert.Equal(expected.Order(), Files.Where(f => f.Name != "LICENSE").Select(f => f.Name).Order());
        Assert.All(Files, file => Assert.Equal(32, Convert.FromHexString(file.Sha256).Length));
        Directory.CreateDirectory(Path.Combine(this.root, "onnx"));
        File.WriteAllText(Path.Combine(this.root, "onnx", "tts.json"), "{}");
        Assert.False(HasModelFiles(this.root));
    }

    [Fact]
    public async Task InstallRepairsCorruptFilesAndReusesVerifiedFiles()
    {
        var handler = new ModelHandler(Content);
        using var client = new HttpClient(handler);
        var progress = new List<int>();
        Asset[] files = [TestFile("onnx/test.onnx"), TestFile("voice_styles/F1.json")];
        Directory.CreateDirectory(Path.Combine(this.root, "onnx"));
        var path = Path.Combine(this.root, files[0].Name);
        await File.WriteAllBytesAsync(path, new byte[Content.Length], Ct);

        await InstallAsync(this.root, client, files, new InlineProgress(progress.Add), Ct);
        Assert.Equal(Content, await File.ReadAllBytesAsync(path, Ct));
        Assert.Contains(50, progress);
        Assert.Equal(100, progress[^1]);
        Assert.Equal(progress.Order().Distinct(), progress);
        await InstallAsync(this.root, client, files, null, Ct);
        Assert.Equal(2, handler.Requests);
    }

    [Theory]
    [InlineData("bad-size!")]
    [InlineData("bad-hash")]
    public async Task BadDownloadPreservesExistingFileAndCleansTemporaryFile(string payload)
    {
        using var client = new HttpClient(new ModelHandler(System.Text.Encoding.UTF8.GetBytes(payload)));
        var file = TestFile("test.onnx");
        var path = Path.Combine(this.root, file.Name);
        await File.WriteAllTextAsync(path, "original", Ct);
        await Assert.ThrowsAsync<InvalidDataException>(() => InstallAsync(this.root, client, [file], null, Ct));
        Assert.Equal("original", await File.ReadAllTextAsync(path, Ct));
        Assert.Single(Directory.GetFiles(this.root));
    }

    [Fact]
    public async Task CancellationBeforePublishLeavesNoIncompleteFile()
    {
        using var client = new HttpClient(new ModelHandler(Content));
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        var progress = new InlineProgress(_ => cancellation.Cancel());
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            InstallAsync(this.root, client, [TestFile("test.onnx")], progress, cancellation.Token));
        Assert.Empty(Directory.GetFiles(this.root));
    }

    private static Asset TestFile(string name) => new(name, Content.Length, Convert.ToHexString(SHA256.HashData(Content)));

    private sealed class InlineProgress(Action<int> report) : IProgress<int>
    {
        public void Report(int value) => report(value);
    }

    private sealed class ModelHandler(byte[] bytes) : HttpMessageHandler
    {
        public int Requests { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Assert.StartsWith("https://huggingface.co/Supertone/supertonic-3/resolve/", request.RequestUri!.AbsoluteUri);
            this.Requests++;
            return Task.FromResult(new HttpResponseMessage { Content = new ByteArrayContent(bytes) });
        }
    }
}
