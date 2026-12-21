using System.Globalization;
using Microsoft.Data.Sqlite;

namespace Freehand.Agents.Host;

/// <summary>Запись дочерней сессии чата с собственной рабочей папкой агента в таблице <c>chat_sessions</c>.</summary>
public sealed record ChatSessionRecord(
    string SessionId,
    string Title,
    string DirectoryPath,
    string WorkingDirectory,
    DateTime CreatedAt,
    DateTime UpdatedAt,
    DateTime? ArchivedAt = null)
{
    /// <summary>Перенесена ли сессия чата в архив.</summary>
    public bool IsArchived => this.ArchivedAt is not null;
}

/// <summary>Сообщение, восстановленное из <c>context.json</c> сохранённой сессии.</summary>
public sealed record StoredChatMessage(string Role, string Text, string? Thinking = null);

/// <summary>
/// Хранилище дочерних сессий чата в отдельной таблице SQLite <c>chat_sessions</c> (база <c>~/.freehand/details.db</c>).
/// Позволяет переключаться между предыдущими сессиями и сохранять за каждой сессией свою рабочую папку проекта.
/// </summary>
public sealed class ChatSessionStore
{
    private const string TimestampFormat = "yyyy-MM-dd HH:mm:ss.fff";

    private const string Schema = """
        CREATE TABLE IF NOT EXISTS chat_sessions (
            session_id        TEXT PRIMARY KEY,
            title             TEXT NOT NULL,
            directory_path    TEXT NOT NULL,
            working_directory TEXT NOT NULL,
            created_at        TEXT NOT NULL,
            updated_at        TEXT NOT NULL,
            archived_at       TEXT NULL
        );
        CREATE INDEX IF NOT EXISTS idx_chat_sessions_updated_at
            ON chat_sessions (updated_at DESC);
        """;

    private readonly string connectionString;

    /// <summary>Открывает (и при необходимости создаёт таблицу <c>chat_sessions</c>) в базе <paramref name="databasePath"/>.</summary>
    public ChatSessionStore(string databasePath)
    {
        this.DatabasePath = databasePath;
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(databasePath))!);
        this.connectionString = new SqliteConnectionStringBuilder { DataSource = databasePath }.ToString();
        using var connection = this.Open();
        using (var command = connection.CreateCommand())
        {
            command.CommandText = Schema;
            command.ExecuteNonQuery();
        }

        // Миграция существующих баз данных, созданных до появления столбца archived_at.
        var hasArchivedColumn = false;
        using (var pragma = connection.CreateCommand())
        {
            pragma.CommandText = "PRAGMA table_info(chat_sessions);";
            using var reader = pragma.ExecuteReader();
            while (reader.Read())
            {
                if (string.Equals(reader.GetString(1), "archived_at", StringComparison.OrdinalIgnoreCase))
                {
                    hasArchivedColumn = true;
                    break;
                }
            }
        }

        if (!hasArchivedColumn)
        {
            using var alter = connection.CreateCommand();
            alter.CommandText = "ALTER TABLE chat_sessions ADD COLUMN archived_at TEXT NULL;";
            alter.ExecuteNonQuery();
        }

        using (var idx = connection.CreateCommand())
        {
            idx.CommandText = "CREATE INDEX IF NOT EXISTS idx_chat_sessions_archived_updated ON chat_sessions (archived_at, updated_at DESC);";
            idx.ExecuteNonQuery();
        }
    }

    /// <summary>Путь к файлу базы SQLite.</summary>
    public string DatabasePath { get; }

    /// <summary>Добавляет или обновляет запись дочерней сессии чата.</summary>
    public void Upsert(ChatSessionRecord record)
    {
        using var connection = this.Open();
        using var command = connection.CreateCommand();
        command.CommandText = """
            INSERT INTO chat_sessions (session_id, title, directory_path, working_directory, created_at, updated_at, archived_at)
            VALUES ($id, $title, $dir, $workdir, $created, $updated, $archived)
            ON CONFLICT(session_id) DO UPDATE SET
                title             = excluded.title,
                directory_path    = excluded.directory_path,
                working_directory = excluded.working_directory,
                updated_at        = excluded.updated_at,
                archived_at       = excluded.archived_at;
            """;
        command.Parameters.AddWithValue("$id", record.SessionId);
        command.Parameters.AddWithValue("$title", record.Title);
        command.Parameters.AddWithValue("$dir", record.DirectoryPath);
        command.Parameters.AddWithValue("$workdir", record.WorkingDirectory);
        command.Parameters.AddWithValue("$created", record.CreatedAt.ToString(TimestampFormat, CultureInfo.InvariantCulture));
        command.Parameters.AddWithValue("$updated", record.UpdatedAt.ToString(TimestampFormat, CultureInfo.InvariantCulture));
        command.Parameters.AddWithValue("$archived", record.ArchivedAt is { } archivedAt
            ? archivedAt.ToString(TimestampFormat, CultureInfo.InvariantCulture)
            : DBNull.Value);
        command.ExecuteNonQuery();
    }

    /// <summary>Возвращает запись дочерней сессии по её идентификатору или <see langword="null"/>.</summary>
    public ChatSessionRecord? Get(string sessionId)
    {
        using var connection = this.Open();
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT session_id, title, directory_path, working_directory, created_at, updated_at, archived_at
            FROM chat_sessions
            WHERE session_id = $id
            LIMIT 1;
            """;
        command.Parameters.AddWithValue("$id", sessionId);
        using var reader = command.ExecuteReader();
        return reader.Read() ? ReadRecord(reader) : null;
    }

    /// <summary>Возвращает сохранённые дочерние сессии в порядке последнего обновления (по умолчанию только активные, без архива).</summary>
    public List<ChatSessionRecord> ListAll(bool includeArchived = false)
    {
        using var connection = this.Open();
        using var command = connection.CreateCommand();
        command.CommandText = includeArchived
            ? """
              SELECT session_id, title, directory_path, working_directory, created_at, updated_at, archived_at
              FROM chat_sessions
              ORDER BY updated_at DESC, created_at DESC;
              """
            : """
              SELECT session_id, title, directory_path, working_directory, created_at, updated_at, archived_at
              FROM chat_sessions
              WHERE archived_at IS NULL
              ORDER BY updated_at DESC, created_at DESC;
              """;
        using var reader = command.ExecuteReader();
        var list = new List<ChatSessionRecord>();
        while (reader.Read())
        {
            list.Add(ReadRecord(reader));
        }

        return list;
    }

    /// <summary>Возвращает архивные дочерние сессии чата (новые архивированные сверху).</summary>
    public List<ChatSessionRecord> ListArchived()
    {
        using var connection = this.Open();
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT session_id, title, directory_path, working_directory, created_at, updated_at, archived_at
            FROM chat_sessions
            WHERE archived_at IS NOT NULL
            ORDER BY archived_at DESC, updated_at DESC;
            """;
        using var reader = command.ExecuteReader();
        var list = new List<ChatSessionRecord>();
        while (reader.Read())
        {
            list.Add(ReadRecord(reader));
        }

        return list;
    }

    /// <summary>Переносит в архив все активные чаты (кроме <paramref name="excludeSessionId"/>, если указан) и возвращает их количество.</summary>
    public int ArchiveAll(DateTime archivedAt, string? excludeSessionId = null)
    {
        using var connection = this.Open();
        using var command = connection.CreateCommand();
        if (string.IsNullOrWhiteSpace(excludeSessionId))
        {
            command.CommandText = """
                UPDATE chat_sessions
                SET archived_at = $archived
                WHERE archived_at IS NULL;
                """;
        }
        else
        {
            command.CommandText = """
                UPDATE chat_sessions
                SET archived_at = $archived
                WHERE archived_at IS NULL AND session_id <> $exclude;
                """;
            command.Parameters.AddWithValue("$exclude", excludeSessionId);
        }

        command.Parameters.AddWithValue("$archived", archivedAt.ToString(TimestampFormat, CultureInfo.InvariantCulture));
        return command.ExecuteNonQuery();
    }

    /// <summary>Переносит указанный чат в архив.</summary>
    public bool Archive(string sessionId, DateTime archivedAt)
    {
        using var connection = this.Open();
        using var command = connection.CreateCommand();
        command.CommandText = """
            UPDATE chat_sessions
            SET archived_at = $archived
            WHERE session_id = $id AND archived_at IS NULL;
            """;
        command.Parameters.AddWithValue("$id", sessionId);
        command.Parameters.AddWithValue("$archived", archivedAt.ToString(TimestampFormat, CultureInfo.InvariantCulture));
        return command.ExecuteNonQuery() > 0;
    }

    /// <summary>Восстанавливает указанный чат из архива в список активных чатов.</summary>
    public bool Unarchive(string sessionId, DateTime updatedAt)
    {
        using var connection = this.Open();
        using var command = connection.CreateCommand();
        command.CommandText = """
            UPDATE chat_sessions
            SET archived_at = NULL, updated_at = $updated
            WHERE session_id = $id AND archived_at IS NOT NULL;
            """;
        command.Parameters.AddWithValue("$id", sessionId);
        command.Parameters.AddWithValue("$updated", updatedAt.ToString(TimestampFormat, CultureInfo.InvariantCulture));
        return command.ExecuteNonQuery() > 0;
    }

    /// <summary>Обновляет рабочую папку для указанной дочерней сессии.</summary>
    public void UpdateWorkingDirectory(string sessionId, string workingDirectory, DateTime updatedAt)
    {
        using var connection = this.Open();
        using var command = connection.CreateCommand();
        command.CommandText = """
            UPDATE chat_sessions
            SET working_directory = $workdir, updated_at = $updated
            WHERE session_id = $id;
            """;
        command.Parameters.AddWithValue("$id", sessionId);
        command.Parameters.AddWithValue("$workdir", workingDirectory);
        command.Parameters.AddWithValue("$updated", updatedAt.ToString(TimestampFormat, CultureInfo.InvariantCulture));
        command.ExecuteNonQuery();
    }

    /// <summary>Обновляет заголовок указанной дочерней сессии.</summary>
    public void UpdateTitle(string sessionId, string title, DateTime updatedAt)
    {
        using var connection = this.Open();
        using var command = connection.CreateCommand();
        command.CommandText = """
            UPDATE chat_sessions
            SET title = $title, updated_at = $updated
            WHERE session_id = $id;
            """;
        command.Parameters.AddWithValue("$id", sessionId);
        command.Parameters.AddWithValue("$title", title);
        command.Parameters.AddWithValue("$updated", updatedAt.ToString(TimestampFormat, CultureInfo.InvariantCulture));
        command.ExecuteNonQuery();
    }

    /// <summary>Обновляет время последней активности сессии.</summary>
    public void Touch(string sessionId, DateTime updatedAt)
    {
        using var connection = this.Open();
        using var command = connection.CreateCommand();
        command.CommandText = """
            UPDATE chat_sessions
            SET updated_at = $updated
            WHERE session_id = $id;
            """;
        command.Parameters.AddWithValue("$id", sessionId);
        command.Parameters.AddWithValue("$updated", updatedAt.ToString(TimestampFormat, CultureInfo.InvariantCulture));
        command.ExecuteNonQuery();
    }

    /// <summary>Удаляет запись дочерней сессии из таблицы <c>chat_sessions</c>.</summary>
    public bool Delete(string sessionId)
    {
        using var connection = this.Open();
        using var command = connection.CreateCommand();
        command.CommandText = "DELETE FROM chat_sessions WHERE session_id = $id;";
        command.Parameters.AddWithValue("$id", sessionId);
        return command.ExecuteNonQuery() > 0;
    }

    private static ChatSessionRecord ReadRecord(SqliteDataReader reader) => new(
        SessionId: reader.GetString(0),
        Title: reader.GetString(1),
        DirectoryPath: reader.GetString(2),
        WorkingDirectory: reader.GetString(3),
        CreatedAt: ParseTimestamp(reader.GetString(4)),
        UpdatedAt: ParseTimestamp(reader.GetString(5)),
        ArchivedAt: reader.IsDBNull(6) ? null : ParseTimestamp(reader.GetString(6)));

    private static DateTime ParseTimestamp(string text) =>
        DateTime.TryParseExact(text, TimestampFormat, CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsed)
            ? parsed
            : DateTime.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.None, out var fallback)
                ? fallback
                : DateTime.Now;

    private SqliteConnection Open()
    {
        var connection = new SqliteConnection(this.connectionString);
        connection.Open();
        return connection;
    }
}
