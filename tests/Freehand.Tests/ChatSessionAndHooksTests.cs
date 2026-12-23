using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using System.Text.Json;
using Freehand.Agents;
using Freehand.Agents.Host;
using Microsoft.Extensions.AI;
using Xunit;

namespace Freehand.Tests;

/// <summary>Тесты форматирования короткого пути проекта, таблицы дочерних сессий <c>chat_sessions</c> и структурированных событий хуков.</summary>
[Collection("FreehandHome")]
public sealed class ChatSessionAndHooksTests
{
    [Theory]
    [InlineData(@"C:\", @"C:\")]
    [InlineData(@"D:\", @"D:\")]
    [InlineData(@"C:\Works_AI", @"C:\Works_AI")]
    [InlineData(@"D:\Projects\", @"D:\Projects")]
    [InlineData(@"C:\Works_AI\Freehand", @"Works_AI\Freehand")]
    [InlineData(@"C:\Works_AI\Freehand\src\Freehand.Agents.Avalonia\bin\Debug\net11.0", @"Debug\net11.0")]
    [InlineData("/", "/")]
    [InlineData("/projects", "/projects")]
    [InlineData("/home/user/repo/app", "repo/app")]
    [InlineData("", "")]
    public void FormatShortProjectPath_FormatsRootOneLevelAndTwoLevelsCorrectly(string input, string expected)
    {
        var actual = FreehandRuntime.FormatShortProjectPath(input);
        Assert.Equal(expected, actual);
    }

    [Fact]
    public void ChatSessionStore_PersistsUpdatesOrdersAndCoexistsWithSessionDetailsStore()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), "freehand-chat-sessions-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(tempRoot);
        try
        {
            var dbPath = Path.Combine(tempRoot, "details.db");
            var chatStore = new ChatSessionStore(dbPath);

            var t1 = new DateTime(2026, 12, 20, 10, 0, 0);
            var t2 = new DateTime(2026, 12, 20, 10, 5, 0);
            var t3 = new DateTime(2026, 12, 20, 10, 10, 0);

            chatStore.Upsert(new ChatSessionRecord("sess-1", "Первая", Path.Combine(tempRoot, "s1"), @"C:\Works_AI\ProjA", t1, t1));
            chatStore.Upsert(new ChatSessionRecord("sess-2", "Вторая", Path.Combine(tempRoot, "s2"), @"D:\ProjB", t2, t2));

            // Инициализация SessionDetailsStore на той же базе не должна удалять таблицу chat_sessions.
            var detailsStore = new SessionDetailsStore(dbPath);
            Assert.NotNull(detailsStore);

            var list = chatStore.ListAll();
            Assert.Equal(2, list.Count);
            Assert.Equal("sess-2", list[0].SessionId);
            Assert.Equal("sess-1", list[1].SessionId);

            chatStore.UpdateWorkingDirectory("sess-1", @"C:\Works_AI\ProjA\Sub\Net", t3);
            chatStore.UpdateTitle("sess-1", "Обновлённая первая", t3);

            var updated = chatStore.Get("sess-1");
            Assert.NotNull(updated);
            Assert.Equal("Обновлённая первая", updated.Title);
            Assert.Equal(@"C:\Works_AI\ProjA\Sub\Net", updated.WorkingDirectory);

            Assert.Equal(t3, updated.UpdatedAt);
            Assert.Equal("sess-2", chatStore.ListAll()[0].SessionId);

            Assert.True(chatStore.Delete("sess-2"));
            Assert.Null(chatStore.Get("sess-2"));
            Assert.Single(chatStore.ListAll());
        }
        finally
        {
            try
            {
                Directory.Delete(tempRoot, recursive: true);
            }
            catch
            {
                // Игнорируем возможную блокировку SQLite на Windows.
            }
        }
    }

    [Fact]
    public void ChatSessionStore_ArchivesAllChats_RestoresSingle_AndMigratesLegacySchema()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), "freehand-chat-archive-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(tempRoot);
        try
        {
            var dbPath = Path.Combine(tempRoot, "legacy.db");
            // Создаём старую схему таблицы без столбца archived_at и проверяем автоматическую миграцию.
            using (var conn = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={dbPath}"))
            {
                conn.Open();
                using var cmd = conn.CreateCommand();
                cmd.CommandText = """
                    CREATE TABLE chat_sessions (
                        session_id        TEXT PRIMARY KEY,
                        title             TEXT NOT NULL,
                        directory_path    TEXT NOT NULL,
                        working_directory TEXT NOT NULL,
                        created_at        TEXT NOT NULL,
                        updated_at        TEXT NOT NULL
                    );
                    INSERT INTO chat_sessions (session_id, title, directory_path, working_directory, created_at, updated_at)
                    VALUES ('legacy-1', 'Старый чат', 'C:\tmp\legacy-1', 'C:\tmp', '2026-12-20 10:00:00.000', '2026-12-20 10:00:00.000');
                    """;
                cmd.ExecuteNonQuery();
            }

            var store = new ChatSessionStore(dbPath);
            var t2 = new DateTime(2026, 12, 20, 11, 0, 0);
            store.Upsert(new ChatSessionRecord("sess-2", "Второй чат", Path.Combine(tempRoot, "s2"), tempRoot, t2, t2));

            Assert.Equal(2, store.ListAll().Count);
            Assert.Empty(store.ListArchived());

            var archiveTime = new DateTime(2026, 12, 20, 12, 0, 0);
            var archivedCount = store.ArchiveAll(archiveTime);
            Assert.Equal(2, archivedCount);
            Assert.Empty(store.ListAll());
            Assert.Equal(2, store.ListAll(includeArchived: true).Count);
            Assert.Equal(2, store.ListArchived().Count);
            Assert.All(store.ListArchived(), r => Assert.True(r.IsArchived));

            // Повторное архивирование при пустом активном списке возвращает 0.
            Assert.Equal(0, store.ArchiveAll(archiveTime.AddMinutes(1)));

            // Восстанавливаем один чат из архива.
            Assert.True(store.Unarchive("legacy-1", archiveTime.AddMinutes(2)));
            var active = store.ListAll();
            var restored = Assert.Single(active);
            Assert.Equal("legacy-1", restored.SessionId);
            Assert.False(restored.IsArchived);
            Assert.Single(store.ListArchived());
        }
        finally
        {
            try
            {
                Directory.Delete(tempRoot, recursive: true);
            }
            catch
            {
                // Игнорируем возможную блокировку SQLite на Windows.
            }
        }
    }

    [Fact]
    public async Task FreehandRuntime_EmitsStructuredHookRecordsWithMaskedSecretsInPrettyJson()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), "freehand-hooks-rec-" + Guid.NewGuid().ToString("N")[..8]);
        var homeDir = Path.Combine(tempRoot, "home");
        var configDir = Path.Combine(tempRoot, "config");
        var workDir = Path.Combine(tempRoot, "work");
        Directory.CreateDirectory(homeDir);
        Directory.CreateDirectory(configDir);
        Directory.CreateDirectory(workDir);

        var secretKey = "sk-secret-value-9876543210";
        File.WriteAllText(
            Path.Combine(configDir, "appsettings.json"),
            $$"""
            {
              "Freehand": {
                "Provider": "local",
                "Model": "qwen-test",
                "Providers": {
                  "local": {
                    "Type": "OpenAI",
                    "Name": "Local",
                    "BaseUrl": "http://localhost:1234/v1",
                    "ApiKey": "{{secretKey}}",
                    "Models": [{ "Id": "qwen-test", "Name": "Qwen Test" }]
                  }
                }
              }
            }
            """);

        var previousHome = Environment.GetEnvironmentVariable("FREEHAND_HOME");
        Environment.SetEnvironmentVariable("FREEHAND_HOME", homeDir);
        try
        {
            var records = new ConcurrentQueue<HookEventRecord>();
            var options = new FreehandStartupOptions
            {
                WorkingDirectory = workDir,
                NoMcp = true,
                NoMemory = true,
                NoHooks = false,
            };

            await using var runtime = await FreehandRuntime.CreateAsync(
                options,
                configDir,
                chatClientFactory: _ => new StaticReplyClient("Готово"),
                enableVoice: false,
                onHookRecord: records.Enqueue,
                cancellationToken: TestContext.Current.CancellationToken);

            Assert.NotNull(runtime.Hooks);

            var succeeded = await runtime.ExecuteTaskAsync(
                $"Проверь токен {secretKey} и Authorization: Bearer mysecrettoken123456",
                _ => { },
                cancellationToken: TestContext.Current.CancellationToken);

            Assert.True(succeeded);
            var list = records.ToList();
            Assert.Contains(list, r => r.Point == "agent_startup");
            Assert.Contains(list, r => r.Point == "input");
            Assert.Contains(list, r => r.Point == "pre_model_call");
            Assert.Contains(list, r => r.Point == "post_model_call");
            Assert.Contains(list, r => r.Point == "output");
            Assert.Contains(list, r => r.Point == "agent_shutdown");

            var inputRecord = list.First(r => r.Point == "input");
            Assert.Equal("allow", inputRecord.Verdict);
            Assert.DoesNotContain(secretKey, inputRecord.Summary);
            Assert.DoesNotContain(secretKey, inputRecord.PayloadJson);
            Assert.DoesNotContain("mysecrettoken123456", inputRecord.PayloadJson);
            Assert.Contains("***", inputRecord.PayloadJson);

            // Проверяем, что PayloadJson является валидным JSON.
            using var parsed = JsonDocument.Parse(inputRecord.PayloadJson);
            Assert.Equal(JsonValueKind.Object, parsed.RootElement.ValueKind);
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
                // Игнорируем возможную блокировку лог-файла на Windows.
            }
        }
    }

    private sealed class StaticReplyClient(string replyText) : IChatClient
    {
        public Task<ChatResponse> GetResponseAsync(
            IEnumerable<ChatMessage> messages,
            ChatOptions? options = null,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(new ChatResponse(new ChatMessage(ChatRole.Assistant, replyText))
            {
                FinishReason = ChatFinishReason.Stop,
            });

        public async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(
            IEnumerable<ChatMessage> messages,
            ChatOptions? options = null,
            [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            await Task.Yield();
            yield return new ChatResponseUpdate(ChatRole.Assistant, replyText)
            {
                FinishReason = ChatFinishReason.Stop,
            };
        }

        public object? GetService(Type serviceType, object? serviceKey = null) => null;

        public void Dispose()
        {
        }
    }
}
