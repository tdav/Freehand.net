using System.Globalization;
using System.IO.Enumeration;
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
    public static string Fingerprint(WorkflowGraph graph, IReadOnlyList<AgentDefinition> agents) => Fingerprint(graph, agents, []);

    /// <summary>
    /// То же вместе с проектными скиллами: агент исполняет их как свой промпт, поэтому подменённый скилл — другой отпечаток.
    /// </summary>
    /// <param name="graph">Граф.</param>
    /// <param name="agents">Агенты.</param>
    /// <param name="skills">Скиллы из рабочей папки; учитываются только названные у агентов графа.</param>
    /// <exception cref="IOException">Файл скилла не читается.</exception>
    /// <exception cref="UnauthorizedAccessException">К файлу скилла нет доступа.</exception>
    public static string Fingerprint(WorkflowGraph graph, IReadOnlyList<AgentDefinition> agents, IReadOnlyList<SkillDefinition> skills)
    {
        var used = graph.Nodes.Select(n => n.Agent).ToHashSet(StringComparer.Ordinal);
        var named = agents.Where(a => used.Contains(a.Name)).SelectMany(a => a.Skills).Select(n => n.Trim()).ToHashSet(StringComparer.OrdinalIgnoreCase);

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
            skills.Where(s => named.Contains(s.Name)).OrderBy(s => s.Name, StringComparer.OrdinalIgnoreCase).Select(s => new[] { s.Name, HashSkill(s) }),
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

    /// <summary>
    /// Хеш файла скилла, а у скилла в своей папке — всей папки: <c>load_skill</c> называет агенту и скрипты рядом.
    /// Ссылки внутрь не обходятся (иначе возможен круг), но сами с адресом цели в хеш входят.
    /// </summary>
    private static string HashSkill(SkillDefinition skill)
    {
        if (!Path.GetFileName(skill.FilePath).Equals("SKILL.md", StringComparison.OrdinalIgnoreCase))
        {
            return Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(skill.FilePath)));
        }

        var entries = new FileSystemEnumerable<FileSystemInfo>(
            skill.Directory,
            (ref FileSystemEntry e) => e.ToFileSystemInfo(),
            new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.None, IgnoreInaccessible = false })
        {
            ShouldRecursePredicate = (ref FileSystemEntry e) => !e.Attributes.HasFlag(FileAttributes.ReparsePoint),
        };
        var parts = new List<string[]>();
        foreach (var entry in entries.Where(e => e is FileInfo || e.LinkTarget is not null).OrderBy(e => e.FullName, StringComparer.Ordinal))
        {
            using var content = entry is FileInfo file ? file.OpenRead() : null;
            parts.Add([Path.GetRelativePath(skill.Directory, entry.FullName), entry.LinkTarget ?? "", content is null ? "" : Convert.ToHexString(SHA256.HashData(content))]);
        }

        return JsonSerializer.Serialize(parts);
    }
}
