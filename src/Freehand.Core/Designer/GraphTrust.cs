using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Freehand.Core.Designer;

/// <summary>
/// Доверие к графам и агентам из рабочей папки. Она может быть чужим репозиторием, поэтому согласие человека
/// запоминается по содержимому: изменился граф или его проектный агент — отпечаток другой, спросим снова.
/// </summary>
public static class GraphTrust
{
    /// <summary>
    /// Отпечаток того, что будет исполнено: имя графа, его узлы и связи и полное содержимое проектных агентов,
    /// стоящих в его узлах. Координаты узлов и агенты из домашней папки (они доверенные) в него не входят.
    /// </summary>
    public static string Fingerprint(WorkflowGraph graph, IReadOnlyList<AgentDefinition> agents)
    {
        var used = graph.Nodes.Select(n => n.Agent).ToHashSet(StringComparer.Ordinal);
        // JSON, а не склейка строк: иначе разные наборы полей могли бы дать один и тот же текст.
        var canonical = JsonSerializer.Serialize(new object[]
        {
            graph.Name,
            graph.Nodes.OrderBy(n => n.Id, StringComparer.Ordinal).Select(n => new[] { n.Id, n.Agent }),
            graph.Edges
                .Select(e => new[] { e.From, e.To, e.Condition?.Kind.ToString(), e.Condition?.Text, e.MaxRepeats?.ToString(CultureInfo.InvariantCulture) })
                .OrderBy(e => JsonSerializer.Serialize(e), StringComparer.Ordinal),
            agents
                .Where(a => a.IsProject && used.Contains(a.Name))
                .OrderBy(a => a.Name, StringComparer.Ordinal)
                .Select(a => new[] { a.Name, AgentStore.Format(a), a.Error }),
        });
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(canonical)));
    }

    /// <summary>Отпечаток уже одобрен. Файл согласий не читается — значит, не одобрен.</summary>
    public static bool IsTrusted(string freehandHome, string fingerprint)
    {
        try
        {
            var file = Path.Combine(freehandHome, "trusted-graphs.txt");
            return File.Exists(file) && File.ReadLines(file).Contains(fingerprint, StringComparer.Ordinal);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>Запоминает согласие: строка с отпечатком в <c>&lt;FREEHAND_HOME&gt;/trusted-graphs.txt</c>.</summary>
    public static void Trust(string freehandHome, string fingerprint)
    {
        if (!IsTrusted(freehandHome, fingerprint))
        {
            Directory.CreateDirectory(freehandHome);
            File.AppendAllLines(Path.Combine(freehandHome, "trusted-graphs.txt"), [fingerprint]);
        }
    }
}
