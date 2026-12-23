using System.Collections;
using System.Net;
using System.Net.Sockets;
using Freehand.Agents.Host;
using Microsoft.Data.Sqlite;
using Xunit;

namespace Freehand.Tests;

[Collection("FreehandHome")]
public sealed class RuntimeStartupTests
{
    [Fact]
    public async Task Startup_PreparesLocalStorageWhileWaitingForTrust_AndHonoursCancellation()
    {
        var previousHome = Environment.GetEnvironmentVariable("FREEHAND_HOME");
        var root = Directory.CreateTempSubdirectory("freehand-startup-").FullName;
        var home = Path.Combine(root, "profile");
        var database = Path.Combine(home, "details.db");
        var project = Directory.CreateDirectory(Path.Combine(root, "project")).FullName;
        var pending = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var asked = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(15));
        try
        {
            Environment.SetEnvironmentVariable("FREEHAND_HOME", home);
            File.WriteAllText(Path.Combine(root, "appsettings.json"), """
                {
                  "Freehand": {
                    "Provider": "demo", "Model": "example",
                    "Providers": {
                      "demo": {
                        "Type": "OpenAI", "Name": "Local",
                        "BaseUrl": "http://localhost:11434/v1", "Models": [{"Id": "example"}]
                      }
                    }
                  }
                }
                """);
            File.WriteAllText(Path.Combine(project, ".mcp.json"), """
                {"mcpServers":{"pending":{"url":"http://localhost:12345/mcp"}}}
                """);
            var startup = FreehandRuntime.CreateAsync(
                new FreehandStartupOptions { WorkingDirectory = project, NoHooks = true },
                root,
                askTrustAsync: _ =>
                {
                    asked.TrySetResult();
                    return pending.Task;
                },
                chatClientFactory: _ => throw new InvalidOperationException("Согласование ещё не завершено."),
                environment: new Hashtable(),
                enableVoice: false,
                cancellationToken: timeout.Token);

            await asked.Task.WaitAsync(timeout.Token);
            while (!File.Exists(database))
            {
                await Task.Delay(10, timeout.Token);
            }

            Assert.False(startup.IsCompleted);
            await timeout.CancelAsync();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => startup.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken));
            pending.TrySetResult(true);
            Assert.False(File.Exists(Path.Combine(home, McpTrust.FileName)));
            Assert.Empty(new ChatSessionStore(database).ListAll());
        }
        finally
        {
            pending.TrySetResult(false);
            Environment.SetEnvironmentVariable("FREEHAND_HOME", previousHome);
            using var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = database }.ToString());
            SqliteConnection.ClearPool(connection);
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task Mcp_StartsBothConnectionsBeforeEitherResponds_AndCancelsWithoutPartialResults()
    {
        using var first = new TcpListener(IPAddress.Loopback, 0);
        using var second = new TcpListener(IPAddress.Loopback, 0);
        first.Start();
        second.Start();
        var configs = new Dictionary<string, McpServerSettings>
        {
            ["a"] = new() { Url = $"http://{first.LocalEndpoint}/mcp" },
            ["b"] = new() { Url = $"http://{second.LocalEndpoint}/mcp" },
        };
        await using var manager = new McpManager(configs, Path.GetTempPath());
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(15));
        var connecting = manager.ConnectAllAsync(cancellationToken: timeout.Token);

        // Оба сервера ждут, не отвечая на запрос инициализации. Последовательная
        // реализация никогда не дошла бы до второго сокета до таймаута первого.
        using var a = await first.AcceptTcpClientAsync(timeout.Token);
        using var b = await second.AcceptTcpClientAsync(timeout.Token);
        await timeout.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => connecting.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken));
        Assert.Empty(manager.Clients);
        Assert.Empty(manager.Tools);
        Assert.Empty(manager.Statuses);
    }
}
