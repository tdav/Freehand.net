using Freehand.Agents.Host;
using Microsoft.Data.Sqlite;
using Xunit;

namespace Freehand.Tests;

public sealed class ChatSessionOrderTests
{
    [Fact]
    public void ActiveAndArchivedChats_KeepCreationOrderAcrossUpdatesAndReopens()
    {
        var temp = Directory.CreateTempSubdirectory("freehand-chat-order-");
        var db = Path.Combine(temp.FullName, "details.db");
        try
        {
            var store = new ChatSessionStore(db);
            var start = new DateTime(2026, 12, 20, 10, 0, 0);
            var first = new ChatSessionRecord("first", "Первый", temp.FullName, temp.FullName, start, start);
            store.Upsert(first);
            store.Upsert(first with { SessionId = "z", CreatedAt = start.AddMilliseconds(1) });
            store.Upsert(first with { SessionId = "a", CreatedAt = start.AddMilliseconds(1) });

            // В одной миллисекунде сохраняем обратный порядок создания, независимо от случайной части ID.
            string[] expected = ["a", "z", "first"];
            Assert.Equal(expected, store.ListAll().Select(s => s.SessionId));
            store.Touch("z", start.AddMinutes(1));
            store.Upsert(first with { CreatedAt = start.AddHours(1), UpdatedAt = start.AddHours(1) });
            Assert.Equal(expected, store.ListAll().Select(s => s.SessionId));
            Assert.Equal(start, store.Get("first")!.CreatedAt);

            store.Archive("a", start.AddMinutes(2));
            store.Archive("z", start.AddMinutes(3));
            store.Archive("first", start.AddMinutes(4));
            Assert.Equal(expected, store.ListArchived().Select(s => s.SessionId));
            store.Unarchive("z", start.AddMinutes(5));
            store.Unarchive("first", start.AddMinutes(6));

            var reopened = new ChatSessionStore(db);
            Assert.Equal(expected, reopened.ListAll(includeArchived: true).Select(s => s.SessionId));
            Assert.Equal(["z", "first"], reopened.ListAll().Select(s => s.SessionId));
        }
        finally
        {
            using var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = db }.ToString());
            SqliteConnection.ClearPool(connection);
            temp.Delete(recursive: true);
        }
    }
}
