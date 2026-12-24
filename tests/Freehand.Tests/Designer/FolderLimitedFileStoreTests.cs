#pragma warning disable MAAI001

using Freehand.Agents;
using Xunit;

namespace Freehand.Tests.Designer;

/// <summary>Границы файлового хранилища узла: разрешены только папки из списка, обходы пути отклоняются.</summary>
public sealed class FolderLimitedFileStoreTests : IDisposable
{
    private readonly string temp = Directory.CreateTempSubdirectory("freehand-folders-").FullName;
    private readonly string root;

    public FolderLimitedFileStoreTests()
    {
        this.root = Path.Combine(this.temp, "wd");
        this.Put("src/a.txt", "alpha");
        this.Put("src/deep/b.txt", "alpha deep");
        this.Put("srcx/c.txt", "alpha sibling");
        this.Put("other/secret.txt", "alpha secret");
        this.Put("root.txt", "alpha root");
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public void Dispose()
    {
        // Сначала сами ссылки: рекурсивное удаление не должно идти сквозь них.
        foreach (var link in Directory.GetDirectories(this.temp, "link*", SearchOption.AllDirectories))
        {
            Directory.Delete(link);
        }

        Directory.Delete(this.temp, recursive: true);
    }

    private void Put(string path, string text)
    {
        var full = Path.Combine(this.root, path);
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        File.WriteAllText(full, text);
    }

    private FolderLimitedFileStore Store(params string[] folders) => new(this.root, folders);

    [Fact]
    public async Task Read_InsideFolder_Ok()
    {
        Assert.Equal("alpha", await this.Store("src").ReadAsync("src/a.txt", Ct));
        Assert.Equal("alpha deep", await this.Store("src/deep/").ReadAsync("src/deep/b.txt", Ct));
        Assert.Equal("alpha", await this.Store(Path.Combine(this.root, "src")).ReadAsync("src/a.txt", Ct));
    }

    [Theory]
    [InlineData("other/secret.txt")]
    [InlineData("root.txt")]
    [InlineData("srcx/c.txt")]   // общее начало имени — не вложенность
    public async Task Read_Outside_Refused(string path)
    {
        var refusal = await Assert.ThrowsAsync<UnauthorizedAccessException>(() => this.Store("src").ReadAsync(path, Ct));

        Assert.Contains("вне разрешённых папок: src", refusal.Message);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => this.Store("src").FileExistsAsync(path, Ct));
    }

    [Fact]
    public async Task Read_DotDotEscape_Refused()
    {
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => this.Store("src").ReadAsync("src/../other/secret.txt", Ct));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => this.Store("src").ListChildrenAsync("src/../other", Ct));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => this.Store().ReadAsync("../outside.txt", Ct));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => this.Store().ListChildrenAsync("..", Ct));
    }

    [Fact]
    public async Task Read_AbsoluteOutside_Refused()
    {
        var outside = Path.Combine(this.temp, "outside.txt");
        await File.WriteAllTextAsync(outside, "secret", Ct);

        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => this.Store("src").ReadAsync(outside, Ct));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => this.Store().ReadAsync(outside, Ct));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => this.Store("src").ReadAsync(Path.Combine(this.root, "root.txt"), Ct));
    }

    [Fact]
    public async Task Read_ThroughLink_Refused()
    {
        await AgentStoreTests.LinkAsync(Path.Combine(this.root, "src", "link"), Path.Combine(this.root, "other"));
        var store = this.Store("src");

        var refusal = await Assert.ThrowsAsync<UnauthorizedAccessException>(() => store.ReadAsync("src/link/secret.txt", Ct));

        Assert.Contains("ссылку", refusal.Message);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => store.WriteAsync("src/link/new.txt", "x", Ct));
        Assert.DoesNotContain(await store.SearchAsync("src", "secret", recursive: true, cancellationToken: Ct), r => r.FileName.Contains("link"));
    }

    [Fact]
    public async Task Write_Outside_Refused()
    {
        var store = this.Store("src");

        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => store.WriteAsync("other/new.txt", "x", Ct));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => store.WriteAsync("new.txt", "x", Ct));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => store.DeleteAsync("other/secret.txt", Ct));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => store.CreateDirectoryAsync("other/dir", Ct));
        Assert.True(File.Exists(Path.Combine(this.root, "other", "secret.txt")));
        Assert.False(File.Exists(Path.Combine(this.root, "other", "new.txt")));

        await store.WriteAsync("src/new.txt", "x", Ct);
        Assert.Equal("x", await File.ReadAllTextAsync(Path.Combine(this.root, "src", "new.txt"), Ct));
    }

    [Fact]
    public async Task EmptyFolders_WholeWorkingDirectory()
    {
        var store = this.Store();

        Assert.Equal("alpha root", await store.ReadAsync("root.txt", Ct));
        Assert.Equal(["other", "root.txt", "src", "srcx"], (await store.ListChildrenAsync(string.Empty, Ct)).Select(e => e.Name).Order(StringComparer.Ordinal));
        Assert.Equal(5, (await store.SearchAsync(string.Empty, "alpha", recursive: true, cancellationToken: Ct)).Count);
    }

    /// <summary>Инструменты <c>ls</c> и <c>grep</c> без папки приходят с пустым путём: корень виден, чужое в нём — нет.</summary>
    [Fact]
    public async Task Root_ListAndSearch_ShowOnlyAllowed()
    {
        var store = this.Store("src/deep", "other");

        Assert.Equal(["other", "src"], (await store.ListChildrenAsync(string.Empty, Ct)).Select(e => e.Name).Order(StringComparer.Ordinal));
        Assert.Equal(["deep"], (await store.ListChildrenAsync("src", Ct)).Select(e => e.Name));
        Assert.Equal(["other/secret.txt", "src/deep/b.txt"],
            (await store.SearchAsync(string.Empty, "alpha", recursive: true, cancellationToken: Ct)).Select(r => r.FileName).Order(StringComparer.Ordinal));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => store.ListChildrenAsync("srcx", Ct));
    }

    [Fact]
    public async Task Folder_OutsideOrLinked_NotAccepted()
    {
        await AgentStoreTests.LinkAsync(Path.Combine(this.root, "link"), Directory.CreateDirectory(Path.Combine(this.temp, "elsewhere")).FullName);

        Assert.Throws<InvalidOperationException>(() => this.Store("../elsewhere"));
        Assert.Throws<InvalidOperationException>(() => this.Store("src", this.temp));
        Assert.Contains("ссылку", Assert.Throws<InvalidOperationException>(() => this.Store("link/sub")).Message);
    }
}
