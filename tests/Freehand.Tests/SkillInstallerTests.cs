using System.IO.Compression;
using System.Net;
using System.Text;
using Freehand.Agents.Host;
using Microsoft.Extensions.AI;
using Xunit;

namespace Freehand.Tests;

/// <summary>Тесты установщика скиллов <see cref="SkillInstaller"/> из GitHub-репозиториев и локальных папок.</summary>
[Collection("FreehandHome")]
public sealed class SkillInstallerTests
{
    [Theory]
    [InlineData("owner/repo", "owner", "repo", null, null)]
    [InlineData("https://github.com/owner/repo", "owner", "repo", null, null)]
    [InlineData("https://github.com/owner/repo.git", "owner", "repo", null, null)]
    [InlineData("github.com/owner/repo", "owner", "repo", null, null)]
    [InlineData("git@github.com:owner/repo.git", "owner", "repo", null, null)]
    [InlineData("https://github.com/owner/repo/tree/main", "owner", "repo", "main", null)]
    [InlineData("https://github.com/owner/repo/tree/dev/skills/pack", "owner", "repo", "dev", "skills/pack")]
    [InlineData("https://github.com/owner/repo/blob/main/skills/my-skill/SKILL.md", "owner", "repo", "main", "skills/my-skill")]
    public void TryParseGitHubSource_ParsesSupportedFormats(
        string input,
        string expectedOwner,
        string expectedRepo,
        string? expectedBranch,
        string? expectedSubPath)
    {
        var ok = SkillInstaller.TryParseGitHubSource(input, out var spec);
        Assert.True(ok);
        Assert.NotNull(spec);
        Assert.Equal(expectedOwner, spec.Owner);
        Assert.Equal(expectedRepo, spec.Repo);
        Assert.Equal(expectedBranch, spec.Branch);
        Assert.Equal(expectedSubPath, spec.SubPath);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData(@"C:\Works_AI\Freehand")]
    [InlineData("https://gitlab.com/owner/repo")]
    [InlineData("just-one-word")]
    public void TryParseGitHubSource_RejectsNonGitHubSources(string input)
    {
        Assert.False(SkillInstaller.TryParseGitHubSource(input, out _));
    }

    [Fact]
    public async Task DiscoverAndInstall_FromLocalFolder_FindsSkillsCopiesScriptsAndHandlesOverwrite()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), "freehand-skill-local-" + Guid.NewGuid().ToString("N")[..8]);
        var sourceDir = Path.Combine(tempRoot, "source-repo");
        var targetDir = Path.Combine(tempRoot, "system-skills");
        Directory.CreateDirectory(sourceDir);
        Directory.CreateDirectory(targetDir);

        try
        {
            // Создаём два валидных скилла, README.md (должен игнорироваться) и .git/SKILL.md (должен игнорироваться).
            var alphaDir = Path.Combine(sourceDir, "skills", "alpha");
            var alphaScripts = Path.Combine(alphaDir, "scripts");
            Directory.CreateDirectory(alphaScripts);
            File.WriteAllText(
                Path.Combine(alphaDir, "SKILL.md"),
                """
                ---
                name: alpha-helper
                description: Помощник для локальной проверки
                category: automation
                tags: [local, test]
                ---
                # Alpha Helper
                Запускайте python scripts/run.py
                """,
                new UTF8Encoding(false));
            File.WriteAllText(Path.Combine(alphaScripts, "run.py"), "print('ok')", new UTF8Encoding(false));

            var betaDir = Path.Combine(sourceDir, "nested", "beta");
            Directory.CreateDirectory(betaDir);
            File.WriteAllText(
                Path.Combine(betaDir, "SKILL.md"),
                """
                ---
                name: beta-tool
                description: Второй скилл из вложенной папки
                ---
                Инструкции beta.
                """,
                new UTF8Encoding(false));

            File.WriteAllText(Path.Combine(sourceDir, "README.md"), "# Not a skill", new UTF8Encoding(false));
            var gitDir = Path.Combine(sourceDir, ".git");
            Directory.CreateDirectory(gitDir);
            File.WriteAllText(Path.Combine(gitDir, "SKILL.md"), "# Ignored", new UTF8Encoding(false));

            using var discovery = await SkillInstaller.DiscoverAsync(
                sourceDir,
                targetDir,
                cancellationToken: TestContext.Current.CancellationToken);

            Assert.Equal(2, discovery.Candidates.Count);
            Assert.Contains(discovery.Candidates, c => c.Name == "alpha-helper" && c.Category == "automation" && !c.AlreadyInstalled);
            Assert.Contains(discovery.Candidates, c => c.Name == "beta-tool" && !c.AlreadyInstalled);

            // Первая установка.
            var firstInstall = SkillInstaller.Install(discovery.Candidates, targetDir, overwriteExisting: true);
            Assert.Equal(2, firstInstall.InstalledNames.Count);
            Assert.Empty(firstInstall.UpdatedNames);
            Assert.Empty(firstInstall.SkippedNames);
            Assert.True(File.Exists(Path.Combine(targetDir, "alpha-helper", "SKILL.md")));
            Assert.True(File.Exists(Path.Combine(targetDir, "alpha-helper", "scripts", "run.py")));
            Assert.True(File.Exists(Path.Combine(targetDir, "beta-tool", "SKILL.md")));

            // Повторный поиск должен пометить скиллы как уже установленные.
            using var secondDiscovery = await SkillInstaller.DiscoverAsync(
                sourceDir,
                targetDir,
                cancellationToken: TestContext.Current.CancellationToken);
            Assert.All(secondDiscovery.Candidates, c => Assert.True(c.AlreadyInstalled));

            // Установка без перезаписи пропускает существующие.
            var skipped = SkillInstaller.Install(secondDiscovery.Candidates, targetDir, overwriteExisting: false);
            Assert.Empty(skipped.InstalledNames);
            Assert.Equal(2, skipped.SkippedNames.Count);

            // Установка с перезаписью обновляет существующие.
            var updated = SkillInstaller.Install(secondDiscovery.Candidates, targetDir, overwriteExisting: true);
            Assert.Empty(updated.InstalledNames);
            Assert.Equal(2, updated.UpdatedNames.Count);
        }
        finally
        {
            try
            {
                Directory.Delete(tempRoot, recursive: true);
            }
            catch
            {
                // Игнорируем временную блокировку файлов на Windows.
            }
        }
    }

    [Fact]
    public async Task FreehandRuntime_DiscoversAndInstallsSkillsFromGitHubArchiveIntoSystemDirectory()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), "freehand-skill-gh-" + Guid.NewGuid().ToString("N")[..8]);
        var homeDir = Path.Combine(tempRoot, "home");
        var configDir = Path.Combine(tempRoot, "config");
        var workDir = Path.Combine(tempRoot, "work");
        Directory.CreateDirectory(homeDir);
        Directory.CreateDirectory(configDir);
        Directory.CreateDirectory(workDir);

        File.WriteAllText(
            Path.Combine(configDir, "appsettings.json"),
            """
            {
              "Freehand": {
                "Provider": "local",
                "Model": "qwen-test",
                "Providers": {
                  "local": {
                    "Type": "OpenAI",
                    "Name": "Local",
                    "BaseUrl": "http://localhost:1234/v1",
                    "ApiKey": "test",
                    "Models": [{ "Id": "qwen-test", "Name": "Qwen Test" }]
                  }
                }
              }
            }
            """);

        // Формируем реальный ZIP-архив GitHub-репозитория в памяти.
        var zipBytes = BuildZipArchive(
        [
            ("my-skills-main/README.md", "# Demo repo"),
            ("my-skills-main/skills/code-review/SKILL.md",
                """
                ---
                name: code-review
                description: Проверка PR и качества кода
                category: quality
                tags: [review, pr]
                ---
                Проверьте архитектуру и тесты.
                """),
            ("my-skills-main/skills/code-review/references/checklist.md", "- [ ] Тесты зелёные"),
        ]);

        var previousHome = Environment.GetEnvironmentVariable("FREEHAND_HOME");
        Environment.SetEnvironmentVariable("FREEHAND_HOME", homeDir);
        try
        {
            using var httpClient = new HttpClient(new FakeGitHubHandler(zipBytes));
            var options = new FreehandStartupOptions
            {
                WorkingDirectory = workDir,
                NoMcp = true,
                NoMemory = true,
                NoHooks = true,
            };

            await using var runtime = await FreehandRuntime.CreateAsync(
                options,
                configDir,
                chatClientFactory: _ => new DummyChatClient(),
                enableVoice: false,
                cancellationToken: TestContext.Current.CancellationToken);

            using var discovery = await runtime.DiscoverSkillsFromSourceAsync(
                "https://github.com/acme/my-skills",
                SkillInstallTarget.System,
                httpClient,
                TestContext.Current.CancellationToken);

            Assert.Single(discovery.Candidates);
            Assert.Equal("code-review", discovery.Candidates[0].Name);

            var installResult = runtime.InstallSkills(discovery.Candidates, SkillInstallTarget.System, overwriteExisting: true);
            Assert.Single(installResult.InstalledNames);
            Assert.Equal("code-review", installResult.InstalledNames[0]);
            Assert.Equal(Path.GetFullPath(runtime.SystemSkillsDirectory), installResult.TargetDirectory);

            Assert.True(File.Exists(Path.Combine(runtime.SystemSkillsDirectory, "code-review", "SKILL.md")));
            Assert.True(File.Exists(Path.Combine(runtime.SystemSkillsDirectory, "code-review", "references", "checklist.md")));
            Assert.True(File.Exists(Path.Combine(runtime.SystemSkillsDirectory, "index.json")));

            // Скилл сразу подхватился в runtime.Skills без перезапуска.
            Assert.True(runtime.Skills.TryGet("code-review", out var loaded));
            Assert.NotNull(loaded);
            Assert.Equal("quality", loaded.Category);
        }
        finally
        {
            Environment.SetEnvironmentVariable("FREEHAND_HOME", previousHome);
            try
            {
                Directory.Delete(tempRoot, recursive: true);
            }
            catch
            {
                // Игнорируем блокировку лог-файла на Windows.
            }
        }
    }

    private static byte[] BuildZipArchive((string EntryName, string Content)[] entries)
    {
        using var ms = new MemoryStream();
        using (var archive = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var (name, content) in entries)
            {
                var entry = archive.CreateEntry(name);
                using var writer = new StreamWriter(entry.Open(), new UTF8Encoding(false));
                writer.Write(content);
            }
        }

        return ms.ToArray();
    }

    private sealed class FakeGitHubHandler(byte[] zipBytes) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var url = request.RequestUri?.ToString() ?? string.Empty;
            if (url.Contains("api.github.com/repos/acme/my-skills", StringComparison.OrdinalIgnoreCase))
            {
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent("""{"default_branch":"main"}""", Encoding.UTF8, "application/json"),
                });
            }

            if (url.Contains("codeload.github.com/acme/my-skills/zip/refs/heads/main", StringComparison.OrdinalIgnoreCase))
            {
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new ByteArrayContent(zipBytes),
                });
            }

            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
        }
    }

    private sealed class DummyChatClient : IChatClient
    {
        public Task<ChatResponse> GetResponseAsync(
            IEnumerable<ChatMessage> messages,
            ChatOptions? options = null,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(new ChatResponse(new ChatMessage(ChatRole.Assistant, "ok")));

        public async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(
            IEnumerable<ChatMessage> messages,
            ChatOptions? options = null,
            [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            await Task.Yield();
            yield return new ChatResponseUpdate(ChatRole.Assistant, "ok") { FinishReason = ChatFinishReason.Stop };
        }

        public object? GetService(Type serviceType, object? serviceKey = null) => null;

        public void Dispose()
        {
        }
    }
}
