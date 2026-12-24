#pragma warning disable MAAI001

using Freehand.Agents;
using Freehand.Core;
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

    /// <summary>Список пуст или называет саму рабочую папку: <c>.freehand</c> читается, но не меняется.</summary>
    [Theory]
    [InlineData(null)]
    [InlineData(".")]
    public async Task OwnFolder_NotNamed_IsReadOnly(string? folder)
    {
        this.Put(".freehand/agents/coder/AGENT.md", "права");
        var store = folder is null ? this.Store() : this.Store(folder);

        Assert.Equal("права", await store.ReadAsync(".freehand/agents/coder/AGENT.md", Ct));
        Assert.Contains(await store.SearchAsync(string.Empty, "права", recursive: true, cancellationToken: Ct), r => r.FileName.EndsWith("AGENT.md"));
        var refusal = await Assert.ThrowsAsync<UnauthorizedAccessException>(() => store.WriteAsync(".freehand/agents/coder/AGENT.md", "shell", Ct));
        Assert.Contains("только для чтения", refusal.Message);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => store.WriteAsync(".freehand/new.txt", "x", Ct));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => store.DeleteAsync(".freehand/agents/coder/AGENT.md", Ct));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => store.CreateDirectoryAsync(".freehand/skills", Ct));
        Assert.Equal("права", await File.ReadAllTextAsync(Path.Combine(this.root, ".freehand", "agents", "coder", "AGENT.md"), Ct));

        // Похожее имя и одноимённая папка глубже — обычные папки пользователя.
        await store.WriteAsync(".freehand-notes/a.txt", "x", Ct);
        await store.WriteAsync("src/.freehand/a.txt", "x", Ct);
        await store.WriteAsync("top.txt", "x", Ct);
        await store.WriteAsync("top.txt", "y", Ct);
    }

    [Fact]
    public async Task OwnFolder_NamedSubfolder_WritableOnlyThere()
    {
        this.Put(".freehand/agents/coder/AGENT.md", "права");
        foreach (var store in new[] { this.Store(".freehand/skills"), this.Store(".", ".freehand/skills") })
        {
            await store.WriteAsync(".freehand/skills/x/SKILL.md", "скилл", Ct);
            Assert.True(await store.DeleteAsync(".freehand/skills/x/SKILL.md", Ct));
            await Assert.ThrowsAsync<UnauthorizedAccessException>(() => store.WriteAsync(".freehand/agents/coder/AGENT.md", "shell", Ct));
            await Assert.ThrowsAsync<UnauthorizedAccessException>(() => store.WriteAsync(".freehand/skills/../agents/coder/AGENT.md", "shell", Ct));
        }

        await this.Store(".freehand").WriteAsync(".freehand/agents/coder/AGENT.md", "новое", Ct);
        Assert.Equal("новое", await File.ReadAllTextAsync(Path.Combine(this.root, ".freehand", "agents", "coder", "AGENT.md"), Ct));
    }

    [Theory]
    [InlineData("src/../.freehand/agents/x/AGENT.md")]
    [InlineData("./.freehand/x.txt")]
    [InlineData(".FREEHAND/x.txt")]
    [InlineData(".freehand\\x.txt", true)]
    [InlineData(".freehand./x.txt", true)]
    [InlineData(".freehand../x.txt", true)]   // Windows снимает по одной точке за каждый разбор пути
    [InlineData(".freehand.../x.txt", true)]
    [InlineData(".freehand..../x.txt", true)]
    [InlineData(".freehand::$INDEX_ALLOCATION/x.txt", true)]
    [InlineData("FREEHA~1/x.txt", true)]
    [InlineData("src/link/x.txt")]
    public async Task OwnFolder_WriteByOtherName_Refused(string path, bool windowsOnly = false)
    {
        Assert.SkipWhen(windowsOnly && !OperatingSystem.IsWindows(), "Другое имя папки есть только на Windows");
        this.Put(".freehand/MEMORY.md", "память");
        Assert.SkipWhen(path.Contains('~') && !Directory.Exists(Path.Combine(this.root, "FREEHA~1")), "На этом диске нет коротких имён");
        await AgentStoreTests.LinkAsync(Path.Combine(this.root, "src", "link"), Path.Combine(this.root, ".freehand"));

        var refusal = await Assert.ThrowsAsync<UnauthorizedAccessException>(() => this.Store().WriteAsync(path, "x", Ct));

        // Именно наш отказ: то же исключение бросает и сама Windows, когда путь дошёл до диска.
        Assert.Matches("только для чтения|с двоеточием запрещена|ведёт через ссылку|точкой или пробелом в конце", refusal.Message);
        Assert.Equal(["MEMORY.md"], Directory.GetFileSystemEntries(Path.Combine(this.root, ".freehand")).Select(Path.GetFileName));
    }

    /// <summary>Пробел в конце имени папки: файл не должен оказаться в самой <c>.freehand</c>, каким бы ни был ответ.</summary>
    [Theory]
    [InlineData(".freehand /x.txt")]
    [InlineData(".freehand. /x.txt")]
    [InlineData(".freehand ./x.txt")]
    [InlineData("src/.../.freehand/x.txt")]
    [InlineData("src/..../other/x.txt")]
    public async Task OwnFolder_OddSegments_NeverReachIt(string path)
    {
        this.Put(".freehand/MEMORY.md", "память");

        await Record.ExceptionAsync(() => this.Store().WriteAsync(path, "x", Ct));
        await Record.ExceptionAsync(() => this.Store("src").WriteAsync(path, "x", Ct));

        Assert.Equal(["MEMORY.md"], Directory.GetFileSystemEntries(Path.Combine(this.root, ".freehand")).Select(Path.GetFileName));
        Assert.Equal(["secret.txt"], Directory.GetFileSystemEntries(Path.Combine(this.root, "other")).Select(Path.GetFileName));
    }

    /// <summary>Папки ещё нет: другое имя не должно её создать.</summary>
    [Fact]
    public async Task OwnFolder_Missing_IsNotCreated()
    {
        foreach (var path in new[] { ".freehand/x.txt", ".Freehand/x.txt", ".freehand::$INDEX_ALLOCATION/x.txt", ".freehand../x.txt", ".freehand..../x.txt" }.Take(OperatingSystem.IsWindows() ? 5 : 2))
        {
            await Assert.ThrowsAsync<UnauthorizedAccessException>(() => this.Store().WriteAsync(path, "x", Ct));
        }

        Assert.False(Directory.Exists(Path.Combine(this.root, ".freehand")));
    }

    private FolderLimitedFileStore StoreWithSkills(string[] skillDirectories, params string[] folders) => new(this.root, folders, skillDirectories);

    /// <summary>Каждая папка проекта, откуда приложение на самом деле загружает скиллы, читается, но не меняется.</summary>
    [Fact]
    public async Task SkillFolders_NotNamed_AreReadOnly()
    {
        string[] extra = ["team/skills", Path.Combine(this.root, "abs-skills")];
        string[] folders = [".freehand/skills", ".claude/skills", ".agents/skills", "team/skills", "abs-skills"];
        for (var i = 0; i < folders.Length; i++)
        {
            this.Put($"{folders[i]}/skill{i}/SKILL.md", $"---\nname: skill{i}\ndescription: d\n---\nтело");
        }

        var loaded = SkillRegistry.Discover(this.root, extraDirectories: extra).Skills
            .Where(s => s.FilePath.StartsWith(this.root, StringComparison.OrdinalIgnoreCase)).Select(s => Path.GetRelativePath(this.root, s.FilePath)).ToList();
        Assert.Equal(folders.Length, loaded.Count);
        var store = this.StoreWithSkills(extra);
        foreach (var file in loaded)
        {
            Assert.Contains("тело", await store.ReadAsync(file, Ct));
            var refusal = await Assert.ThrowsAsync<UnauthorizedAccessException>(() => store.WriteAsync(file, "x", Ct));
            Assert.Contains("только для чтения", refusal.Message);
            await Assert.ThrowsAsync<UnauthorizedAccessException>(() => store.DeleteAsync(file, Ct));
            await Assert.ThrowsAsync<UnauthorizedAccessException>(() => store.CreateDirectoryAsync(Path.GetDirectoryName(file) + "-new", Ct));
            Assert.Contains("тело", await File.ReadAllTextAsync(Path.Combine(this.root, file), Ct));
        }

        // Соседи — обычные папки: закрыта не вся .claude.
        await store.WriteAsync(".claude/notes.txt", "x", Ct);
        await store.WriteAsync(".claude/skills-draft/a.txt", "x", Ct);
        await store.WriteAsync("team/a.txt", "x", Ct);
    }

    [Fact]
    public async Task SkillFolders_Named_OpensOnlyThatOne()
    {
        var store = this.StoreWithSkills(["team/skills"], ".", ".claude/skills");

        await store.WriteAsync(".claude/skills/x/SKILL.md", "x", Ct);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => store.WriteAsync(".agents/skills/x/SKILL.md", "x", Ct));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => store.WriteAsync(".claude/skills/../../.agents/skills/x/SKILL.md", "x", Ct));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => store.WriteAsync("team/skills/x/SKILL.md", "x", Ct));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => store.WriteAsync(".freehand/x.txt", "x", Ct));
        await this.StoreWithSkills(["team/skills"], "team/skills/x").WriteAsync("team/skills/x/SKILL.md", "x", Ct);

        // .freehand названа целиком: настройка, повторяющая её подпапку, запись не отнимает.
        await this.StoreWithSkills([".freehand/skills"], ".freehand").WriteAsync(".freehand/skills/x/SKILL.md", "x", Ct);
    }

    [Theory]
    [InlineData("src/../.claude/skills/x.md")]
    [InlineData(".CLAUDE/Skills/x.md")]
    [InlineData("TEAM/skills/x.md")]
    [InlineData(".claude/skills../x.md", true)]
    [InlineData(".claude../skills/x.md", true)]
    [InlineData(".claude/skills /x.md", true)]
    [InlineData(".claude/skills::$INDEX_ALLOCATION/x.md", true)]
    [InlineData("CLAUDE~1/skills/x.md", true)]
    [InlineData("src/link/x.md")]
    public async Task SkillFolders_WriteByOtherName_Refused(string path, bool windowsOnly = false)
    {
        Assert.SkipWhen(windowsOnly && !OperatingSystem.IsWindows(), "Другое имя папки есть только на Windows");
        this.Put(".claude/skills/keep.md", "скилл");
        this.Put("team/skills/keep.md", "скилл");
        Assert.SkipWhen(path.Contains('~') && !Directory.Exists(Path.Combine(this.root, "CLAUDE~1")), "На этом диске нет коротких имён");
        await AgentStoreTests.LinkAsync(Path.Combine(this.root, "src", "link"), Path.Combine(this.root, ".claude", "skills"));

        var refusal = await Assert.ThrowsAsync<UnauthorizedAccessException>(() => this.StoreWithSkills(["team/skills"]).WriteAsync(path, "x", Ct));

        Assert.Matches("только для чтения|с двоеточием запрещена|ведёт через ссылку|точкой или пробелом в конце", refusal.Message);
        foreach (var folder in new[] { ".claude", "team" })
        {
            Assert.Equal(["keep.md"], Directory.GetFileSystemEntries(Path.Combine(this.root, folder, "skills")).Select(Path.GetFileName));
        }
    }

    /// <summary>
    /// Скилл подменяется и по настоящему пути: закрыты цели ссылок на папку скиллов, на отдельный скилл и цепочки ссылок,
    /// в том числе когда папка из настроек лежит вне проекта, а ведёт внутрь.
    /// </summary>
    [Fact]
    public async Task SkillFolders_LinkTargets_AreReadOnly()
    {
        this.Put("shared/all/one/SKILL.md", "1");
        this.Put("shared/two/SKILL.md", "2");
        this.Put("shared/three/SKILL.md", "3");
        this.Put("shared/four/skills/x/SKILL.md", "4");
        this.Put("shared/free.txt", "0");
        await AgentStoreTests.LinkAsync(Path.Combine(this.root, ".claude", "skills"), Path.Combine(this.root, "shared", "all"));   // вся папка
        await AgentStoreTests.LinkAsync(Path.Combine(this.root, "shared", "all", "two"), Path.Combine(this.root, "shared", "two"));   // скилл в ней
        await AgentStoreTests.LinkAsync(Path.Combine(this.root, ".agents", "skills", "three"), Path.Combine(this.root, "shared", "three"));
        await AgentStoreTests.LinkAsync(Path.Combine(this.temp, "outside"), Path.Combine(this.root, "shared", "four"));   // ссылка в родителе папки
        await AgentStoreTests.LinkAsync(Path.Combine(this.root, ".agents", "skills", "loop"), Path.Combine(this.root, ".agents"));   // цикл не вешает
        var store = this.StoreWithSkills([Path.Combine(this.temp, "outside", "skills")]);

        foreach (var file in new[] { "shared/all/one/SKILL.md", "shared/two/SKILL.md", "shared/three/SKILL.md", "shared/four/skills/x/SKILL.md" })
        {
            Assert.Single((await store.ReadAsync(file, Ct))!);
            var refusal = await Assert.ThrowsAsync<UnauthorizedAccessException>(() => store.WriteAsync(file, "x", Ct));
            Assert.Contains("только для чтения", refusal.Message);
        }

        await store.WriteAsync("shared/free.txt", "x", Ct);
        await this.Store("shared/two").WriteAsync("shared/two/SKILL.md", "x", Ct);   // названа явно
    }

    /// <summary>Общая папка скиллов вне проекта, а скилл в ней — ссылка внутрь проекта: так скилл держат во время разработки.</summary>
    [Fact]
    public async Task SkillFolders_OutsideWithLinkInside_TargetIsReadOnly()
    {
        this.Put("shared/skill/SKILL.md", "1");
        var outside = Path.Combine(this.temp, "outside");
        await AgentStoreTests.LinkAsync(Path.Combine(outside, "mine"), Path.Combine(this.root, "shared", "skill"));
        await AgentStoreTests.LinkAsync(Path.Combine(outside, "whole"), this.root);   // ссылка на весь проект запись не отнимает
        var store = this.StoreWithSkills([outside]);

        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => store.WriteAsync("shared/skill/SKILL.md", "x", Ct));
        await store.WriteAsync("shared/free.txt", "x", Ct);
        await this.StoreWithSkills([outside], "shared/skill").WriteAsync("shared/skill/SKILL.md", "x", Ct);
    }

    /// <summary>Ссылки чужого проекта ведут друг через друга: хранилище создаётся, а не роняет приложение переполнением стека.</summary>
    [Fact]
    public async Task SkillFolders_LinksThroughEachOther_DoNotHang()
    {
        var skills = Path.Combine(this.root, ".claude", "skills");
        await AgentStoreTests.LinkAsync(Path.Combine(skills, "a"), Path.Combine(skills, "b", "x"));
        await AgentStoreTests.LinkAsync(Path.Combine(skills, "b"), Path.Combine(skills, "a", "y"));

        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => this.Store().WriteAsync(".claude/skills/a/SKILL.md", "x", Ct));
        await this.Store().WriteAsync("src/new.txt", "x", Ct);
    }

    /// <summary>Рабочая папка открыта через ссылку: цели ссылок указывают на её настоящий путь, а не на имя.</summary>
    [Fact]
    public async Task SkillFolders_LinkTargets_WorkingDirectoryIsLink()
    {
        this.Put("shared/skills/x/SKILL.md", "1");
        await AgentStoreTests.LinkAsync(Path.Combine(this.root, ".claude", "skills"), Path.Combine(this.root, "shared", "skills"));
        await AgentStoreTests.LinkAsync(Path.Combine(this.temp, "wd-link"), this.root);
        var store = new FolderLimitedFileStore(Path.Combine(this.temp, "wd-link"), []);

        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => store.WriteAsync("shared/skills/x/SKILL.md", "x", Ct));
        await store.WriteAsync("shared/a.txt", "x", Ct);
    }

    /// <summary>Папка скиллов вне проекта недоступна и так; рабочая папка в этой настройке не лишает агента записи.</summary>
    [Fact]
    public async Task SkillDirectories_OutsideOrRoot_ChangeNothing()
    {
        var outside = Directory.CreateDirectory(Path.Combine(this.temp, "outside")).FullName;
        var store = this.StoreWithSkills([outside, "..", ".", " "]);

        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => store.WriteAsync(Path.Combine(outside, "x.md"), "x", Ct));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => store.WriteAsync("../outside/x.md", "x", Ct));
        Assert.Empty(Directory.GetFileSystemEntries(outside));
        await store.WriteAsync("src/new.txt", "x", Ct);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => store.WriteAsync(".freehand/x.txt", "x", Ct));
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
