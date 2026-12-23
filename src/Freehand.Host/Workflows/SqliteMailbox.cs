using static Freehand.Agents.Host.WorkflowStore;

namespace Freehand.Agents.Host;

internal sealed record Mail(string Id, int Version, string Sender, string Recipient, string Kind, string Body,
    string? ReplyTo, bool Delivered, bool Resolved);

internal sealed record MailReceipt(string Id, int Version, string Sender, string Recipient, string Kind,
    string? ReplyTo, bool Delivered, bool Resolved);

/// <summary>Переписка принадлежит задаче. Прочтение не даёт разрешения и не закрывает поручение.</summary>
internal sealed class SqliteMailbox(WorkflowStore store, string run)
{
    private static readonly string[] Roles = ["planner", "interviewer", "researcher", "specifier", "verifier", "coder"];

    internal string Send(int version, string sender, string recipient, string kind, string body,
        string operation, string? replyTo = null)
    {
        if (!Roles.Contains(recipient.Split('/')[0]) || string.IsNullOrWhiteSpace(body)
            || kind is not ("note" or "question" or "request" or "answer" or "decision" or "result" or "assignment"))
            throw new ArgumentException("Некорректный адресат, вид или тело сообщения.");
        using var db = store.Open();
        using var tx = db.BeginTransaction();
        if (replyTo != null)
        {
            using var original = Sql(db, "SELECT sender,recipient,version FROM wf_messages WHERE run=$p0 AND id=$p1", run, replyTo);
            original.Transaction = tx;
            using var reader = original.ExecuteReader();
            if (!reader.Read() || reader.GetString(0) != recipient || reader.GetInt32(2) != version ||
                (reader.GetString(1) != sender && reader.GetString(1) != sender.Split('/')[0]))
                throw new ArgumentException("Ответ относится к другой задаче, версии или адресату.");
        }
        using var insert = Sql(db, """
            INSERT INTO wf_messages(id,run,version,sender,recipient,kind,body,operation,reply,at)
            VALUES($p0,$p1,$p2,$p3,$p4,$p5,$p6,$p7,$p8,$p9)
            ON CONFLICT(run,sender,operation) DO NOTHING
            """, Guid.NewGuid().ToString("N"), run, version, sender, recipient, kind, body, operation, replyTo, DateTime.UtcNow.ToString("O"));
        insert.Transaction = tx;
        if (insert.ExecuteNonQuery() == 1 && replyTo != null)
        {
            using var ack = Sql(db, "UPDATE wf_messages SET resolved=$p0 WHERE id=$p1 AND run=$p2", DateTime.UtcNow.ToString("O"), replyTo, run);
            ack.Transaction = tx;
            ack.ExecuteNonQuery();
        }
        using var read = Sql(db, "SELECT id FROM wf_messages WHERE run=$p0 AND sender=$p1 AND operation=$p2", run, sender, operation);
        read.Transaction = tx;
        var id = (string)read.ExecuteScalar()!;
        tx.Commit();
        return id;
    }

    // A synchronous research call delivers only its own answer, not unrelated pending mail.
    internal string? ReceiveAnswer(string recipient, string questionId)
    {
        using var db = store.Open();
        using var cmd = Sql(db, """
            UPDATE wf_messages SET delivered=COALESCE(delivered,$p0)
            WHERE run=$p1 AND recipient=$p2 AND reply=$p3 AND kind='answer' AND sender='researcher'
            RETURNING body
            """, DateTime.UtcNow.ToString("O"), run, recipient, questionId);
        return cmd.ExecuteScalar() as string;
    }

    // Keep receipt inspection separate from delivery. Do not load private bodies or operation keys.
    internal IReadOnlyList<MailReceipt> ReadReceipts()
    {
        using var db = store.Open();
        using var cmd = Sql(db, """
            SELECT id,version,sender,recipient,kind,reply,delivered,resolved
            FROM wf_messages WHERE run=$p0 ORDER BY rowid
            """, run);
        using var reader = cmd.ExecuteReader();
        var receipts = new List<MailReceipt>();
        while (reader.Read())
            receipts.Add(new(reader.GetString(0), reader.GetInt32(1), reader.GetString(2), reader.GetString(3),
                reader.GetString(4), reader.IsDBNull(5) ? null : reader.GetString(5),
                !reader.IsDBNull(6), !reader.IsDBNull(7)));
        return receipts;
    }

    internal IReadOnlyList<Mail> Read(string? recipient = null)
    {
        using var db = store.Open();
        using var tx = db.BeginTransaction();
        using var cmd = Sql(db, """
            SELECT id,version,sender,recipient,kind,body,reply,delivered,resolved FROM wf_messages WHERE run=$p0
            AND ($p1 IS NULL OR recipient=$p1 OR recipient=$p2) ORDER BY rowid
            """, run, recipient, recipient?.Split('/')[0]);
        cmd.Transaction = tx;
        var result = new List<Mail>();
        using (var reader = cmd.ExecuteReader())
        {
            while (reader.Read())
                result.Add(new(reader.GetString(0), reader.GetInt32(1), reader.GetString(2), reader.GetString(3),
                    reader.GetString(4), reader.GetString(5), reader.IsDBNull(6) ? null : reader.GetString(6),
                    !reader.IsDBNull(7), !reader.IsDBNull(8)));
        }
        if (recipient != null)
        {
            using var mark = Sql(db, """
                UPDATE wf_messages SET delivered=$p0 WHERE run=$p1 AND recipient IN ($p2,$p3) AND delivered IS NULL
                """, DateTime.UtcNow.ToString("O"), run, recipient, recipient.Split('/')[0]);
            mark.Transaction = tx;
            mark.ExecuteNonQuery();
        }
        tx.Commit();
        return result;
    }

    internal string Describe(string? address = null) => string.Join('\n', Read(address).Select(m =>
        $"{m.Id} v{m.Version} {m.Sender} → {m.Recipient} [{m.Kind}, " +
        $"{(m.Resolved ? "отвечено" : m.Delivered ? "прочитано" : "доставлено")}] {m.Body}"));

    internal void RequireDecisions(string sender, int version)
    {
        var mail = Read();
        foreach (var request in mail.Where(m => m.Version == version && m.Sender == sender && m.Kind == "request"))
        {
            var decision = mail.LastOrDefault(m => m.ReplyTo == request.Id && m.Kind == "decision");
            if (decision == null || decision.Body.Split(' ', 2)[0] != "AGREE")
                throw new InvalidOperationException($"У {sender} нет согласия от {request.Recipient} по запросу {request.Id}. См. /mail.");
        }
    }

    // Waiting happens outside a model invocation. Cycles and timeouts are explicit, never implicit consent.
    internal async Task<string> WaitAsync(string sender, string id, TimeSpan timeout, CancellationToken ct)
    {
        var deadline = DateTime.UtcNow + timeout;
        while (DateTime.UtcNow < deadline)
        {
            ct.ThrowIfCancellationRequested();
            var mail = Read();
            var original = mail.Single(m => m.Id == id && m.Sender == sender);
            if (mail.FirstOrDefault(m => m.ReplyTo == id && m.Version == original.Version) is { } reply)
                return reply.Body;
            var seen = new HashSet<string>();
            bool ReachesSender(string address) => address == sender || (seen.Add(address) && mail.Any(m =>
                m.Sender == address && m.Kind == "request" && !m.Resolved && m.Version == original.Version && ReachesSender(m.Recipient)));
            if (ReachesSender(original.Recipient)) return "Блокировка: взаимное ожидание. Согласие не получено.";
            await Task.Delay(200, ct);
        }
        return "Тайм-аут. Ответ не получен, согласие отсутствует.";
    }
}
