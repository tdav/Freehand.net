using System.Text.Json;
using Freehand.Core.Workflows;
using Microsoft.Data.Sqlite;

namespace Freehand.Agents.Host;

public sealed record WorkflowChoice(string Label, string Command);
public sealed record WorkflowAnswer(string Key, string Question, string Value);
public sealed record WorkflowSnapshot(string RunId, string RequestId, string Stage, string Role,
    string Text, IReadOnlyList<WorkflowChoice> Options, bool Completed = false, bool IsBuilder = false,
    int StageNumber = 0, string? DisplayText = null, IReadOnlyList<WorkflowAnswer>? EditableAnswers = null,
    string? SpeechText = null, bool IsQuestion = false);

internal enum WaitFor { Running, Question, Review, Approval, Failed, Paused, Finished }
internal sealed class WorkflowRun
{
    public string Id { get; init; } = Guid.NewGuid().ToString("N");
    public string Session { get; init; } = Guid.NewGuid().ToString("N");
    public string Request { get; set; } = "";
    public string ProjectPrompt { get; set; } = "";
    public string Token { get; set; } = "";
    public int Revision { get; set; }
    public int Stage { get; set; } = 1;
    public WaitFor Wait { get; set; }
    public WaitFor BeforePause { get; set; }
    public string? Builder { get; set; }
    public string? BuilderToken { get; set; }
    public string? Interview { get; set; }
    public SkillSetSnapshot? Skills { get; set; }
    public string? Feedback { get; set; }
    public string? Error { get; set; }
    public bool Passed { get; set; } = true;
    public Dictionary<int, string> Documents { get; set; } = [];
    public Dictionary<int, int> Versions { get; set; } = [];
    public string? Prepared { get; set; }
    public string? Baseline { get; set; }
    public string? Observations { get; set; }
    public bool VerificationStarted { get; set; }
    public bool TestsPassed { get; set; }
    public string? Diagnostic { get; set; }
    public string? LastDecision { get; set; }
    public string ActiveToken => BuilderToken ?? Token;
    public WorkflowStage Step => StagePolicy.At(Stage);
    public string Document(int stage) => Documents.GetValueOrDefault(stage, "");
    public void Rewind(int target)
    {
        if (target is < 1 || target > Stage)
            throw new ArgumentException("Укажите номер текущего или предыдущего этапа.");
        foreach (int i in Documents.Keys.Where(i => i >= target).ToArray())
        {
            Documents.Remove(i);
            Versions.Remove(i);
        }
        Stage = target;
        if (target <= 8) { Prepared = null; Baseline = null; }
        Observations = null;
        VerificationStarted = false;
        TestsPassed = false;
        Passed = true;
    }
}

/// <summary>Снимок хранит актуальные ссылки и ответы. Старые версии остаются в журнале.</summary>
internal sealed class WorkflowStore
{
    private readonly string connection;
    private readonly string project;
    private readonly string home;
    internal string DirectoryPath { get; }
    internal string LoadProjectPrompt() => ProjectPromptStore.Load(home, project);
    internal WorkflowStore(string home, string root)
    {
        this.home = home;
        project = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
        if (OperatingSystem.IsWindows()) project = project.ToUpperInvariant();
        DirectoryPath = Path.Combine(home, "workflows");
        Directory.CreateDirectory(DirectoryPath);
        connection = new SqliteConnectionStringBuilder { DataSource = Path.Combine(home, "details.db"), ForeignKeys = true }.ToString();
        using var db = Open();
        using var tx = db.BeginTransaction();
        using var cmd = db.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = """
            CREATE TABLE IF NOT EXISTS wf_schema(version INTEGER PRIMARY KEY);
            INSERT OR IGNORE INTO wf_schema VALUES(1);
            CREATE TABLE IF NOT EXISTS wf_runs(
              id TEXT PRIMARY KEY, project TEXT NOT NULL, session TEXT NOT NULL, revision INTEGER NOT NULL,
              active INTEGER NOT NULL, updated INTEGER NOT NULL, state TEXT NOT NULL);
            CREATE INDEX IF NOT EXISTS wf_runs_project ON wf_runs(project,updated DESC);
            CREATE TABLE IF NOT EXISTS wf_events(
              run TEXT REFERENCES wf_runs(id), revision INTEGER, at TEXT, stage INTEGER, action TEXT, body TEXT,
              PRIMARY KEY(run,revision));
            CREATE TABLE IF NOT EXISTS wf_messages(
              id TEXT PRIMARY KEY, run TEXT REFERENCES wf_runs(id), version INTEGER, sender TEXT, recipient TEXT,
              kind TEXT, body TEXT, reply TEXT, operation TEXT, at TEXT, delivered TEXT, resolved TEXT,
              UNIQUE(run,sender,operation));
            CREATE INDEX IF NOT EXISTS wf_inbox ON wf_messages(run,recipient,resolved);
            CREATE TABLE IF NOT EXISTS wf_effects(
              run TEXT REFERENCES wf_runs(id), operation TEXT, before_hash TEXT, after_hash TEXT, done INTEGER,
              PRIMARY KEY(run,operation));
            CREATE TABLE IF NOT EXISTS wf_work(
              run TEXT REFERENCES wf_runs(id), operation TEXT, result TEXT, PRIMARY KEY(run,operation));
            """;
        cmd.ExecuteNonQuery();
        tx.Commit();
    }

    internal SqliteConnection Open()
    {
        var db = new SqliteConnection(connection);
        db.Open();
        return db;
    }

    internal static SqliteCommand Sql(SqliteConnection db, string query, params object?[] args)
    {
        var cmd = db.CreateCommand();
        cmd.CommandText = query;
        for (var i = 0; i < args.Length; i++) cmd.Parameters.AddWithValue("$p" + i, args[i] ?? DBNull.Value);
        return cmd;
    }

    internal WorkflowRun? Load(string? id = null, string? session = null, bool includeClosed = false)
    {
        using var db = Open();
        using var cmd = Sql(db, """
            SELECT state FROM wf_runs WHERE project=$p0 AND ($p1 IS NULL OR id=$p1)
            AND ($p2 IS NULL OR session=$p2) AND (active=1 OR $p3) ORDER BY updated DESC LIMIT 1
            """, project, id, session, includeClosed);
        return cmd.ExecuteScalar() is string data ? JsonSerializer.Deserialize<WorkflowRun>(data) : null;
    }

    // OS releases the handle on crash. The revision check additionally guards competing clients.
    internal FileStream Lock(string id) => new(Path.Combine(DirectoryPath, id + ".lock"),
        FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);

    internal void Save(WorkflowRun run, string action, int? approvedStage = null)
    {
        using var db = Open();
        using var tx = db.BeginTransaction();
        var previous = run.Revision++;
        var data = JsonSerializer.Serialize(run);
        using var cmd = Sql(db, previous == 0
            ? "INSERT INTO wf_runs VALUES($p0,$p1,$p2,$p3,$p4,$p5,$p6)"
            : """
              UPDATE wf_runs SET revision=$p3,active=$p4,updated=$p5,state=$p6
              WHERE id=$p0 AND project=$p1 AND session=$p2 AND revision=$p3-1
              """, run.Id, project, run.Session, run.Revision, run.Wait != WaitFor.Finished || run.Builder != null,
                DateTime.UtcNow.Ticks, data);
        cmd.Transaction = tx;
        if (cmd.ExecuteNonQuery() != 1)
            throw new InvalidOperationException("Задача уже изменилась. Обновите её через /status.");
        using var ev = Sql(db, "INSERT INTO wf_events VALUES($p0,$p1,$p2,$p3,$p4,$p5)",
            run.Id, run.Revision, DateTime.UtcNow.ToString("O"), run.Stage, action, data);
        ev.Transaction = tx;
        ev.ExecuteNonQuery();
        // Deliver a reference, never the author's private conversation. Decision and
        // handoff commit together, even if the next worker has not started yet.
        if (approvedStage is int from && from < 9)
        {
            using var handoff = Sql(db, """
                INSERT INTO wf_messages(id,run,version,sender,recipient,kind,body,operation,at)
                VALUES($p0,$p1,$p2,$p3,$p4,'result',$p5,$p6,$p7)
                """, Guid.NewGuid().ToString("N"), run.Id, run.Versions[from], StagePolicy.At(from).Role, run.Step.Role,
                $"Принят документ этапа {from}. Получить через read_document({from}).",
                $"handoff/{from}/{run.Versions[from]}", DateTime.UtcNow.ToString("O"));
            handoff.Transaction = tx;
            handoff.ExecuteNonQuery();
        }
        tx.Commit();
    }

    internal IEnumerable<(DateTime Time, string Action, WorkflowRun State)> ChatEvents(string session, string? currentRun)
    {
        using var db = Open();
        using var cmd = Sql(db, """
            SELECT e.at,e.action,e.body FROM wf_events e JOIN wf_runs r ON e.run=r.id
            WHERE r.project=$p0 AND (r.session=$p1 OR r.id=$p2) ORDER BY e.at,e.revision
            """, project, session, currentRun);
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            var run = JsonSerializer.Deserialize<WorkflowRun>(reader.GetString(2));
            if (run != null) yield return (reader.GetDateTime(0).ToLocalTime(), reader.GetString(1), run);
        }
    }

    internal string History(WorkflowRun run, int? revision = null)
    {
        using var db = Open();
        using var cmd = Sql(db, """
            SELECT revision,stage,action,at,body FROM wf_events WHERE run=$p0 AND ($p1 IS NULL OR revision=$p1)
            ORDER BY revision
            """, run.Id, revision);
        using var reader = cmd.ExecuteReader();
        var rows = new List<string>();
        while (reader.Read())
        {
            rows.Add($"№{reader.GetInt32(0)} · {reader.GetString(3)} · этап {reader.GetInt32(1)} · {reader.GetString(2)}");
            if (revision != null)
            {
                var old = JsonSerializer.Deserialize<WorkflowRun>(reader.GetString(4))!;
                rows.Add(old.Request + "\n" + string.Join("\n\n", old.Documents.Values));
                rows.Add(old.Skills?.Describe() ?? "");
            }
        }
        return string.Join('\n', rows);
    }

    internal string List()
    {
        using var db = Open();
        using var cmd = Sql(db, """
            SELECT id,active,COALESCE(NULLIF(json_extract(state,'$.Request'),''),'Конструктор навыков')
            FROM wf_runs WHERE project=$p0 AND (active=1 OR json_extract(state,'$.Request')<>'')
            ORDER BY updated DESC
            """, project);
        using var reader = cmd.ExecuteReader();
        var rows = new List<string>();
        while (reader.Read())
            rows.Add($"{reader.GetString(0)} · {(reader.GetBoolean(1) ? "открыта" : "закрыта")} · {reader.GetString(2)}");
        return string.Join('\n', rows);
    }
}
