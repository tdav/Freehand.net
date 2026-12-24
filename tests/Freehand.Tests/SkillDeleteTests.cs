using System.Collections;
using System.Diagnostics;
using Freehand.Agents.Host;
using Freehand.Core;
using Xunit;

namespace Freehand.Tests;

/// <summary>Тесты <see cref="FreehandRuntime.DeleteSkill"/>: что удаляется с диска и в чём отказано.</summary>
[Collection("FreehandHome")]
public sealed class SkillDeleteTests : IDisposable
{
    private readonly string directory = Directory.CreateTempSubdirectory("freehand-skill-delete-").FullName;
    private readonly string? previousHome = Environment.GetEnvironmentVariable("FREEHAND_HOME");

    public void Dispose()
    {
        Environment.SetEnvironmentVariable("FREEHAND_HOME", this.previousHome);
        try
        {
            Directory.Delete(this.directory, recursive: true);
        }
        catch
        {
            // Временные файлы логов могут освобождаться чуть позже на Windows.
        }
    }

    [Fact]
    public async Task DeleteSkill_RemovesFolderOrSingleFileAndRewritesIndex()
    {
        await using var runtime = await this.CreateRuntimeAsync();
        var folder = WriteSkill(Path.Combine(runtime.SystemSkillsDirectory, "folder-skill", "SKILL.md"), "folder-skill");
        Directory.CreateDirectory(Path.Combine(folder, "scripts"));
        File.WriteAllText(Path.Combine(folder, "scripts", "run.py"), "print(1)");
        WriteSkill(Path.Combine(runtime.ProjectSkillsDirectory, "single.md"), "single");
        WriteSkill(Path.Combine(runtime.ProjectSkillsDirectory, "keep", "SKILL.md"), "keep");
        runtime.ReloadSkills();

        Assert.True(runtime.Skills.TryGet("folder-skill", out var folderSkill));
        runtime.DeleteSkill(folderSkill!);
        Assert.False(Directory.Exists(folder));
        Assert.False(runtime.Skills.TryGet("folder-skill", out _));
        Assert.DoesNotContain("folder-skill", File.ReadAllText(Path.Combine(runtime.SystemSkillsDirectory, "index.json")));

        Assert.True(runtime.Skills.TryGet("single", out var single));
        runtime.DeleteSkill(single!);
        Assert.False(File.Exists(single!.FilePath));
        Assert.True(File.Exists(Path.Combine(runtime.ProjectSkillsDirectory, "keep", "SKILL.md")));
        var index = File.ReadAllText(Path.Combine(runtime.ProjectSkillsDirectory, "index.json"));
        Assert.DoesNotContain("single", index);
        Assert.Contains("keep", index);
    }

    [Fact]
    public async Task DeleteSkill_RefusesExternalFolderAndPathsOutsideRoots()
    {
        await using var runtime = await this.CreateRuntimeAsync();
        var external = WriteSkill(Path.Combine(runtime.WorkingDirectory, ".claude", "skills", "external", "SKILL.md"), "external");
        var outside = WriteSkill(Path.Combine(this.directory, "outside", "SKILL.md"), "outside");
        Directory.CreateDirectory(runtime.SystemSkillsDirectory);
        runtime.ReloadSkills();

        Assert.True(runtime.Skills.TryGet("external", out var externalSkill));
        Assert.Throws<InvalidOperationException>(() => runtime.DeleteSkill(externalSkill!));
        Assert.True(File.Exists(Path.Combine(external, "SKILL.md")));

        // Путь, выходящий из корня через «..», и файл вне корней.
        var escaping = Path.Combine(runtime.SystemSkillsDirectory, "..", "..", "outside", "SKILL.md");
        foreach (var path in new[] { escaping, Path.Combine(outside, "SKILL.md") })
        {
            var skill = new SkillDefinition("outside", string.Empty, path, Path.GetDirectoryName(path)!);
            Assert.Throws<InvalidOperationException>(() => runtime.DeleteSkill(skill));
        }

        Assert.True(File.Exists(Path.Combine(outside, "SKILL.md")));

        // SKILL.md прямо в корне: уходит только файл, корень и соседи остаются.
        var rootFile = Path.Combine(runtime.SystemSkillsDirectory, "SKILL.md");
        WriteSkill(rootFile, "at-root");
        runtime.DeleteSkill(new SkillDefinition("at-root", string.Empty, rootFile, runtime.SystemSkillsDirectory));
        Assert.False(File.Exists(rootFile));
        Assert.True(Directory.Exists(runtime.SystemSkillsDirectory));
    }

    [Fact]
    public async Task DeleteSkill_LinkedFolderRemovesLinkAndKeepsTarget()
    {
        await using var runtime = await this.CreateRuntimeAsync();
        var target = WriteSkill(Path.Combine(this.directory, "linked-target", "SKILL.md"), "linked");
        Directory.CreateDirectory(runtime.SystemSkillsDirectory);
        var link = Path.Combine(runtime.SystemSkillsDirectory, "linked");
        try
        {
            Directory.CreateSymbolicLink(link, target);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Assert.Skip("Нет права создавать символические ссылки: " + ex.Message);
        }

        runtime.ReloadSkills();
        Assert.True(runtime.Skills.TryGet("linked", out var skill));
        runtime.DeleteSkill(skill!);

        Assert.False(Directory.Exists(link));
        Assert.True(File.Exists(Path.Combine(target, "SKILL.md")));
    }

    [Theory]
    [InlineData(".freehand")]
    [InlineData(".freehand/skills")]
    public async Task DeleteSkill_RefusesWhenProjectSkillsFolderIsLink(string linked)
    {
        await using var runtime = await this.CreateRuntimeAsync();
        var target = Path.Combine(this.directory, "elsewhere");
        var link = Path.Combine([runtime.WorkingDirectory, .. linked.Split('/')]);
        var skills = linked == ".freehand" ? Path.Combine(target, "skills") : target;
        var real = WriteSkill(Path.Combine(skills, "victim", "SKILL.md"), "victim");

        // Приложение уже могло завести свою .freehand — на её месте должна оказаться ссылка.
        if (Directory.Exists(link))
        {
            Directory.Delete(link, recursive: true);
        }

        Directory.CreateDirectory(Path.GetDirectoryName(link)!);
        if (OperatingSystem.IsWindows())
        {
            // Junction, в отличие от символической ссылки, не требует прав.
            using var mklink = Process.Start(new ProcessStartInfo("cmd.exe", $"/c mklink /J \"{link}\" \"{target}\"")
            {
                CreateNoWindow = true,
                RedirectStandardOutput = true,
            })!;
            await mklink.WaitForExitAsync(TestContext.Current.CancellationToken);
            Assert.Equal(0, mklink.ExitCode);
        }
        else
        {
            Directory.CreateSymbolicLink(link, target);
        }

        try
        {
            runtime.ReloadSkills();
            Assert.True(runtime.Skills.TryGet("victim", out var skill));
            var removal = SkillRegistry.GetRemovalTarget(skill!, runtime.SystemSkillsDirectory, runtime.ProjectSkillsDirectory);
            Assert.Null(removal.Path);
            Assert.Contains("ссылка", removal.Refusal);
            Assert.Throws<InvalidOperationException>(() => runtime.DeleteSkill(skill!));
            Assert.True(File.Exists(Path.Combine(real, "SKILL.md")));
        }
        finally
        {
            // Убирается только ссылка, чтобы очистка временной папки не шла по ней.
            Directory.Delete(link);
        }
    }

    [Fact]
    public async Task DeleteSkill_BusyFileFailsAndSkillStays()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Занятый файл не мешает удалению вне Windows.");
        await using var runtime = await this.CreateRuntimeAsync();
        var folder = WriteSkill(Path.Combine(runtime.SystemSkillsDirectory, "busy", "SKILL.md"), "busy");
        runtime.ReloadSkills();
        Assert.True(runtime.Skills.TryGet("busy", out var skill));

        using (new FileStream(Path.Combine(folder, "data.bin"), FileMode.Create, FileAccess.Write, FileShare.None))
        {
            Assert.ThrowsAny<IOException>(() => runtime.DeleteSkill(skill!));
        }

        Assert.True(File.Exists(Path.Combine(folder, "SKILL.md")));
    }

    private static string WriteSkill(string file, string name)
    {
        var folder = Path.GetDirectoryName(file)!;
        Directory.CreateDirectory(folder);
        File.WriteAllText(file, $"---\nname: {name}\ndescription: тест\n---\nШаги.\n");
        return folder;
    }

    private async Task<FreehandRuntime> CreateRuntimeAsync()
    {
        var home = Path.Combine(this.directory, "home");
        var workdir = Path.Combine(this.directory, "work");
        var cfgDir = Path.Combine(this.directory, "cfg");
        Directory.CreateDirectory(home);
        Directory.CreateDirectory(workdir);
        Directory.CreateDirectory(cfgDir);
        Environment.SetEnvironmentVariable("FREEHAND_HOME", home);
        File.WriteAllText(Path.Combine(cfgDir, "appsettings.json"), """
            {
              "Freehand": {
                "Provider": "local-a",
                "Model": "model-1",
                "Providers": {
                  "local-a": {
                    "Type": "OpenAI",
                    "Name": "Local A",
                    "BaseUrl": "http://localhost:11434/v1",
                    "Models": [ { "Id": "model-1", "Name": "Model One", "ContextLimit": 32000, "OutputLimit": 4096 } ]
                  }
                },
                "Hooks": { "Enabled": false },
                "Voice": { "Enabled": false }
              }
            }
            """);

        return await FreehandRuntime.CreateAsync(
            new FreehandStartupOptions { WorkingDirectory = workdir, NoMcp = true, NoHooks = true },
            cfgDir,
            chatClientFactory: _ => new FakeChatClient(),
            environment: new Hashtable(),
            enableVoice: false,
            cancellationToken: TestContext.Current.CancellationToken);
    }
}
