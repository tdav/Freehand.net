using System.Text.Json;
using Freehand.Agents.Host;
using Freehand.Tests;
using Xunit;

namespace Freehand.Tests;

/// <summary>Модульные тесты хранения, импорта и горячей перезагрузки кастомных MCP-серверов.</summary>
[Collection("FreehandHome")]
public sealed class McpConfigStoreTests
{
    [Fact]
    public void SaveAndDelete_GlobalAndProjectScopes_RoundTripAndPreserveOtherFields()
    {
        var tempRoot = CreateTempDirectory();
        try
        {
            var homeDir = Path.Combine(tempRoot, "home");
            var workDir = Path.Combine(tempRoot, "project");
            Directory.CreateDirectory(homeDir);
            Directory.CreateDirectory(workDir);

            var globalPath = McpConfigStore.GetFilePath(McpConfigScope.Global, homeDir, workDir);
            var projectPath = McpConfigStore.GetFilePath(McpConfigScope.Project, homeDir, workDir);

            // Предзаполняем файл посторонним ключом — он должен сохраниться при записи.
            File.WriteAllText(globalPath, """{"customMeta": "keep-me", "mcpServers": {}}""");

            McpConfigStore.SaveServer(globalPath, "my-stdio", new McpServerSettings
            {
                Transport = "stdio",
                Command = "npx",
                Args = ["-y", "@modelcontextprotocol/server-memory"],
                Env = new Dictionary<string, string?> { ["LOG_LEVEL"] = "debug" },
                WorkingDirectory = "tools",
                TimeoutSeconds = 45,
                Enabled = true,
            });

            McpConfigStore.SaveServer(projectPath, "my-http", new McpServerSettings
            {
                Transport = "http",
                Url = "https://mcp.example.com/sse",
                Headers = new Dictionary<string, string> { ["Authorization"] = "Bearer token" },
                TimeoutSeconds = 15,
                Enabled = false,
            });

            using (var doc = JsonDocument.Parse(File.ReadAllText(globalPath)))
            {
                Assert.Equal("keep-me", doc.RootElement.GetProperty("customMeta").GetString());
            }

            var configured = McpConfigStore.ListConfiguredServers(null, workDir, homeDir);
            Assert.Equal(2, configured.Count);

            var globalEntry = Assert.Single(configured, s => s.Name == "my-stdio");
            Assert.Equal(McpConfigSource.Global, globalEntry.Source);
            Assert.True(globalEntry.IsEditable);
            Assert.Equal("npx", globalEntry.Settings.Command);
            Assert.Equal(["-y", "@modelcontextprotocol/server-memory"], globalEntry.Settings.Args);
            Assert.Equal("debug", globalEntry.Settings.Env["LOG_LEVEL"]);
            Assert.Equal(45, globalEntry.Settings.TimeoutSeconds);

            var projectEntry = Assert.Single(configured, s => s.Name == "my-http");
            Assert.Equal(McpConfigSource.Project, projectEntry.Source);
            Assert.True(projectEntry.IsEditable);
            Assert.Equal("https://mcp.example.com/sse", projectEntry.Settings.Url);
            Assert.Equal("Bearer token", projectEntry.Settings.Headers["Authorization"]);
            Assert.False(projectEntry.Settings.Enabled);
            Assert.Equal(15, projectEntry.Settings.TimeoutSeconds);

            Assert.True(McpConfigStore.DeleteServer(globalPath, "MY-STDIO"));
            Assert.False(McpConfigStore.DeleteServer(globalPath, "my-stdio"));
            Assert.Single(McpConfigStore.ListConfiguredServers(null, workDir, homeDir));
        }
        finally
        {
            Directory.Delete(tempRoot, recursive: true);
        }
    }

    [Fact]
    public void ParseImportJson_SupportsWrappedDirectAndSingleObjectFormats()
    {
        var wrapped = McpConfigStore.ParseImportJson("""
            {
              "mcpServers": {
                "memory": {
                  "command": "npx",
                  "args": ["-y", "@modelcontextprotocol/server-memory"]
                },
                "remote": {
                  "url": "https://api.example.com/mcp",
                  "headers": { "X-Key": "secret" }
                }
              }
            }
            """);
        Assert.Equal(2, wrapped.Count);
        Assert.Equal("npx", wrapped["memory"].Command);
        Assert.Equal("https://api.example.com/mcp", wrapped["remote"].Url);

        var direct = McpConfigStore.ParseImportJson("""
            {
              "fs": {
                "command": "node",
                "args": ["server.js"]
              }
            }
            """);
        Assert.Single(direct);
        Assert.Equal("node", direct["fs"].Command);

        var single = McpConfigStore.ParseImportJson("""
            {
              "name": "docs",
              "url": "https://docs.example.com/mcp"
            }
            """);
        Assert.Single(single);
        Assert.Equal("https://docs.example.com/mcp", single["docs"].Url);
    }

    [Fact]
    public void Validate_RejectsInvalidServerDefinitions()
    {
        Assert.NotNull(McpConfigStore.Validate("   ", new McpServerSettings { Command = "npx" }));
        Assert.NotNull(McpConfigStore.Validate("bad\nname", new McpServerSettings { Command = "npx" }));
        Assert.NotNull(McpConfigStore.Validate("stdio-empty", new McpServerSettings { Transport = "stdio", Command = "" }));
        Assert.NotNull(McpConfigStore.Validate("http-bad", new McpServerSettings { Transport = "http", Url = "ftp://example.com" }));
        Assert.NotNull(McpConfigStore.Validate("timeout-bad", new McpServerSettings { Command = "npx", TimeoutSeconds = 999 }));
        Assert.Null(McpConfigStore.Validate("ok-stdio", new McpServerSettings { Command = "npx", TimeoutSeconds = 30 }));
        Assert.Null(McpConfigStore.Validate("ok-http", new McpServerSettings { Transport = "http", Url = "https://example.com/mcp" }));
    }

    [Fact]
    public async Task FreehandRuntime_SaveImportToggleAndDeleteCustomMcp_ReloadsAndTrustsProjectServer()
    {
        var tempRoot = CreateTempDirectory();
        var prevHome = Environment.GetEnvironmentVariable("FREEHAND_HOME");
        try
        {
            var homeDir = Path.Combine(tempRoot, "home");
            var configDir = Path.Combine(tempRoot, "config");
            var workDir = Path.Combine(tempRoot, "work");
            Directory.CreateDirectory(homeDir);
            Directory.CreateDirectory(configDir);
            Directory.CreateDirectory(workDir);
            Environment.SetEnvironmentVariable("FREEHAND_HOME", homeDir);

            File.WriteAllText(
                Path.Combine(configDir, "appsettings.json"),
                """
                {
                  "Freehand": {
                    "Provider": "local",
                    "Model": "test-model",
                    "Providers": {
                      "local": {
                        "Type": "OpenAI",
                        "Name": "Local",
                        "BaseUrl": "http://localhost:1234/v1",
                        "ApiKey": "test",
                        "Models": [{ "Id": "test-model", "Name": "Test Model" }]
                      }
                    }
                  }
                }
                """);

            var fakeClient = new FakeChatClient();
            var options = new FreehandStartupOptions
            {
                WorkingDirectory = workDir,
                NoMcp = false,
                NoHooks = true,
            };

            var ct = TestContext.Current.CancellationToken;
            await using var runtime = await FreehandRuntime.CreateAsync(
                options,
                configDir,
                askTrustAsync: _ => Task.FromResult(false), // Недоверенные проектные отклоняем — добавленный пользователем должен пройти автоматически.
                chatClientFactory: _ => fakeClient,
                enableVoice: false,
                cancellationToken: ct);

            Assert.Empty(runtime.Mcp.Statuses);

            // Добавляем проектный MCP с несуществующей командой (мгновенно проверяется без запуска процесса).
            await runtime.SaveCustomMcpServerAsync(
                "proj-custom",
                new McpServerSettings
                {
                    Transport = "stdio",
                    Command = "nonexistent-freehand-mcp-binary-12345",
                    Args = ["--probe"],
                    TimeoutSeconds = 5,
                    Enabled = true,
                },
                McpConfigScope.Project,
                ct);

            // Сервер должен быть автоматически доверен (не попасть в Untrusted) и отобразиться в статусах и списке.
            Assert.Empty(runtime.Mcp.Untrusted);
            Assert.Contains(runtime.Mcp.Statuses, s => s.Name == "proj-custom");
            Assert.Contains(runtime.ListConfiguredMcpServers(), s => s.Name == "proj-custom" && s.Source == McpConfigSource.Project);

            // Отключаем сервер — он исчезает из активных статусов, но остаётся в списке конфигураций.
            Assert.True(await runtime.SetCustomMcpServerEnabledAsync("proj-custom", McpConfigScope.Project, enabled: false, ct));
            Assert.DoesNotContain(runtime.Mcp.Statuses, s => s.Name == "proj-custom");
            Assert.Contains(runtime.ListConfiguredMcpServers(), s => s.Name == "proj-custom" && !s.Settings.Enabled);

            // Импортируем глобальный сервер из JSON.
            var imported = await runtime.ImportCustomMcpServersFromJsonAsync(
                """
                {
                  "mcpServers": {
                    "global-imported": {
                      "command": "nonexistent-freehand-mcp-binary-67890",
                      "enabled": false
                    }
                  }
                }
                """,
                McpConfigScope.Global,
                ct);
            Assert.Equal(["global-imported"], imported);
            Assert.Contains(runtime.ListConfiguredMcpServers(), s => s.Name == "global-imported" && s.Source == McpConfigSource.Global);

            // Удаляем оба сервера.
            Assert.True(await runtime.DeleteCustomMcpServerAsync("proj-custom", McpConfigScope.Project, ct));
            Assert.True(await runtime.DeleteCustomMcpServerAsync("global-imported", McpConfigScope.Global, ct));
            Assert.Empty(runtime.ListConfiguredMcpServers());
        }
        finally
        {
            Environment.SetEnvironmentVariable("FREEHAND_HOME", prevHome);
            try
            {
                Directory.Delete(tempRoot, recursive: true);
            }
            catch
            {
                // Игнорируем возможную блокировку лог-файла на Windows.
            }
        }
    }

    private static string CreateTempDirectory()
    {
        var path = Path.Combine(Path.GetTempPath(), "freehand-mcp-tests-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(path);
        return path;
    }
}
