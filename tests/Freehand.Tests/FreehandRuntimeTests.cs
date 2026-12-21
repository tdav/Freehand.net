using System.Collections;
using Freehand.Agents.Host;
using Freehand.Core;
using Microsoft.Extensions.AI;
using Serilog.Events;
using Xunit;

namespace Freehand.Tests;

/// <summary>Модульные тесты <see cref="FreehandStartupOptions"/>, <see cref="McpTrust.ResolveAsync"/> и <see cref="FreehandRuntime"/>.</summary>
[Collection("FreehandHome")]
public sealed class FreehandRuntimeTests : IDisposable
{
    private readonly string directory = Directory.CreateTempSubdirectory("freehand-runtime-").FullName;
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
    public void StartupOptions_ParsesAllFlagsAndKvSubcommand()
    {
        var parsed = FreehandStartupOptions.Parse(
        [
            "-p", "привет",
            "--provider", "openai",
            "-m", "gpt-5",
            "--base-url", "http://localhost:11434/v1",
            "-C", this.directory,
            "--timeout", "45",
            "--context-window", "32000",
            "--thinking", "high",
            "--no-mcp",
            "--trust-project-mcp",
            "--no-memory",
            "--harness",
            "--hyperlight",
            "--hyperlight-backend", "js",
            "--mcp-skills",
            "--auto-approve",
            "--no-hooks",
        ]);

        Assert.Equal("привет", parsed.InitialPrompt);
        Assert.Equal("openai", parsed.Provider);
        Assert.Equal("gpt-5", parsed.Model);
        Assert.Equal("http://localhost:11434/v1", parsed.BaseUrl);
        Assert.Equal(this.directory, parsed.WorkingDirectory);
        Assert.Equal(45, parsed.TimeoutSeconds);
        Assert.Equal(32000, parsed.ContextWindow);
        Assert.Equal("high", parsed.Thinking);
        Assert.True(parsed.NoMcp);
        Assert.True(parsed.TrustProjectMcp);
        Assert.True(parsed.NoMemory);
        Assert.True(parsed.UseHarness);
        Assert.True(parsed.UseHyperlight);
        Assert.Equal("js", parsed.HyperlightBackend);
        Assert.True(parsed.UseMcpSkills);
        Assert.True(parsed.AutoApprove);
        Assert.True(parsed.NoHooks);

        var kv = FreehandStartupOptions.Parse(["kv", "list"]);
        Assert.True(kv.IsKvCommand);
        Assert.Equal(["list"], kv.KvArguments);
    }

    [Fact]
    public async Task McpTrust_ResolveAsync_PassesStructuredPromptAndPersistsApproval()
    {
        var workdir = Path.Combine(this.directory, "repo");
        var home = Path.Combine(this.directory, "home");
        Directory.CreateDirectory(workdir);
        Directory.CreateDirectory(home);
        File.WriteAllText(Path.Combine(workdir, ".mcp.json"), """
            {
              "mcpServers": {
                "demo": {
                  "url": "https://example.local/mcp",
                  "headers": { "X-Test": "1" }
                }
              }
            }
            """);

        McpTrustPrompt? captured = null;
        var logs = new List<string>();
        var first = await McpTrust.ResolveAsync(
            fromSettings: null,
            workingDirectory: workdir,
            freehandHome: home,
            trustProject: false,
            askAsync: prompt =>
            {
                captured = prompt;
                return Task.FromResult(true);
            },
            log: (_, msg) => logs.Add(msg));

        Assert.NotNull(captured);
        Assert.Equal("demo", captured.ServerName);
        Assert.Equal("https://example.local/mcp", captured.Url);
        Assert.Single(captured.Headers);
        Assert.True(first.Configs.ContainsKey("demo"));
        Assert.Empty(first.Untrusted);

        // Повторный вызов доверяет уже сохранённому хешу без повторного вопроса.
        var askedAgain = false;
        var second = await McpTrust.ResolveAsync(
            fromSettings: null,
            workingDirectory: workdir,
            freehandHome: home,
            trustProject: false,
            askAsync: _ =>
            {
                askedAgain = true;
                return Task.FromResult(false);
            },
            log: (_, msg) => logs.Add(msg));

        Assert.False(askedAgain);
        Assert.True(second.Configs.ContainsKey("demo"));
    }

    [Fact]
    public async Task Runtime_ExecutesTaskSwitchesModelAndManagesReasoning()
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
                    "Models": [
                      { "Id": "model-1", "Name": "Model One", "ContextLimit": 32000, "OutputLimit": 4096 },
                      { "Id": "model-2", "Name": "Model Two", "ContextLimit": 64000, "OutputLimit": 8192 }
                    ]
                  }
                },
                "Hooks": { "Enabled": false },
                "Voice": { "Enabled": false }
              }
            }
            """);

        var ct = TestContext.Current.CancellationToken;
        var fakeClient = new FakeChatClient();
        fakeClient.Script.Enqueue(_ => new ChatResponse(new ChatMessage(ChatRole.Assistant, "Готово из FreehandRuntime!")));

        var options = new FreehandStartupOptions
        {
            WorkingDirectory = workdir,
            NoMcp = true,
            NoHooks = true,
        };

        await using var runtime = await FreehandRuntime.CreateAsync(
            options,
            cfgDir,
            chatClientFactory: _ => fakeClient,
            environment: new Hashtable(),
            enableVoice: false,
            cancellationToken: ct);

        var events = new List<RuntimeStreamEvent>();
        var ok = await runtime.ExecuteTaskAsync("Скажи привет", ev => events.Add(ev), cancellationToken: ct);

        Assert.True(ok);
        Assert.Contains(events, e => e is RuntimeTextEvent t && t.Text.Contains("Готово из FreehandRuntime!"));

        var switched = runtime.SwitchModelByQuery("model-2");
        Assert.NotNull(switched);
        Assert.Equal("model-2", runtime.CurrentSelection.Connection.Model);
        Assert.Equal(64000, runtime.CurrentSelection.ContextLimit);

        var reasoning = runtime.SetReasoning("high");
        Assert.NotNull(reasoning);
        Assert.Equal(ReasoningEffort.High, reasoning.Effort);

        var beforeReset = runtime.CurrentSessionName;
        var afterReset = await runtime.ResetSessionAsync(ct);
        Assert.NotEqual(beforeReset, afterReset);
    }

    [Fact]
    public async Task Runtime_ExecuteTaskFailure_WritesDetailedErrorReportToErrorsLog()
    {
        var home = Path.Combine(this.directory, "home-err");
        var workdir = Path.Combine(this.directory, "work-err");
        var cfgDir = Path.Combine(this.directory, "cfg-err");
        Directory.CreateDirectory(home);
        Directory.CreateDirectory(workdir);
        Directory.CreateDirectory(cfgDir);
        Environment.SetEnvironmentVariable("FREEHAND_HOME", home);

        File.WriteAllText(Path.Combine(cfgDir, "appsettings.json"), """
            {
              "Freehand": {
                "Provider": "local-omlx",
                "Model": "qwen4-35b",
                "Providers": {
                  "local-omlx": {
                    "Type": "OpenAI",
                    "Name": "oMLX",
                    "BaseUrl": "http://localhost:38000/v1",
                    "Models": [
                      { "Id": "qwen4-35b", "Name": "Qwen4 35B", "ContextLimit": 65536, "OutputLimit": 16384 }
                    ]
                  }
                },
                "Hooks": { "Enabled": false },
                "Voice": { "Enabled": false }
              }
            }
            """);

        var ct = TestContext.Current.CancellationToken;
        var fakeClient = new FakeChatClient();
        fakeClient.Script.Enqueue(_ => throw new InvalidOperationException("HTTP 400 (invalid_request_error: prefill_memory_exceeded)"));

        var options = new FreehandStartupOptions
        {
            WorkingDirectory = workdir,
            NoMcp = true,
            NoHooks = true,
        };

        string errorLogPath;
        string errorId;
        await using (var runtime = await FreehandRuntime.CreateAsync(
            options,
            cfgDir,
            chatClientFactory: _ => fakeClient,
            environment: new Hashtable(),
            enableVoice: false,
            cancellationToken: ct))
        {
            var events = new List<RuntimeStreamEvent>();
            var ok = await runtime.ExecuteTaskAsync("Сделай задачу", ev => events.Add(ev), cancellationToken: ct);

            Assert.False(ok);
            Assert.NotNull(runtime.LastErrorReport);
            errorId = runtime.LastErrorReport.ErrorId;
            errorLogPath = runtime.ErrorLogFilePath;

            var notice = Assert.Single(events.OfType<RuntimeNoticeEvent>(), e => e.IsError);
            Assert.Contains(errorId, notice.Message);
            Assert.Contains(errorLogPath, notice.Message);
        }

        Assert.True(File.Exists(errorLogPath));
        var fileContent = File.ReadAllText(errorLogPath);
        Assert.Contains(errorId, fileContent);
        Assert.Contains("prefill_memory_exceeded", fileContent);
        Assert.Contains("Model: provider=local-omlx (OpenAI), model=qwen4-35b", fileContent);
        Assert.Contains("Endpoint: http://localhost:38000/v1", fileContent);
        Assert.Contains("StackTrace:", fileContent);
    }
}
