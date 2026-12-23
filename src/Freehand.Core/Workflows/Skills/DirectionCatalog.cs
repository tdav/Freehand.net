using System.Text.Encodings.Web;
using System.Text.Json;

namespace Freehand.Core.Workflows;

/// <summary>Идентификатор не зависит от названия, языка и алфавита.</summary>
public sealed record Direction(
    Guid Id, int Version, bool Global, string Name, string Author,
    string[] Languages, string[] Architectures, string[] Tasks, string[] Roles,
    string[] Questions, string Design, string Limits, string Result, string Check)
{
    public string Scope => Global ? "все проекты" : "проект";

    public string Conditions => string.Join(" · ", Languages.Concat(Architectures).Concat(Tasks));

    public string Instructions(string role)
    {
        var action = role switch
        {
            "planner" => "Учти ограничения при выборе компонентов. Включи шаги и проверки направления в подробный план.",
            "interviewer" => "Уточни только недостающие решения. " + string.Join(" ", Questions),
            "researcher" => "Проверь применимость на целевых версиях. Найди первичные основания и контрпримеры.",
            "specifier" => "Свяжи проектные решения с требованиями. Опиши исходные условия, действия и критерии приёмки.",
            "verifier" => "Независимо сопоставь с критериями. Приложи наблюдения и укажи непроверенные пункты.",
            _ => throw new ArgumentException("Неизвестная роль.")
        };
        return $"""
            ---
            name: direction-{Id:N}-{role}
            description: Дополнение роли {role} для утверждённого направления {Id:N}.
            ---

            # {Name}
            {action}
            Условия применения — {Conditions}.
            Проектирование — {Design}
            Ограничения — {Limits}
            Ожидаемый результат — {Result}
            Проверка — {Check}
            """;
    }
}

public sealed record DirectionEntry(Direction Direction, bool Enabled, long Revision);

/// <summary>Опубликована лишь версия, на которую указывает active.json. Один писатель на UUID.</summary>
public sealed class DirectionCatalog
{
    private const string ActiveFile = "active.json";
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        RespectRequiredConstructorParameters = true,
        RespectNullableAnnotations = true
    };

    private readonly string project;
    private readonly string home;

    public DirectionCatalog(string workingDirectory, string? freehandHome = null)
    {
        this.project = Path.GetFullPath(workingDirectory);
        this.home = string.IsNullOrWhiteSpace(freehandHome) ? FreehandPaths.Home() : Path.GetFullPath(freehandHome);
    }

    public SkillSetSnapshot Select(string request, SkillSetSnapshot? previous = null, string? changes = null) =>
        DirectionMatcher.Select(this, this.project, request, previous, changes);

    public IReadOnlyList<DirectionEntry> List()
    {
        var entries = new Dictionary<Guid, DirectionEntry>();
        foreach (bool global in new[] { false, true })
        {
            var root = this.Root(global);
            if (!Directory.Exists(root)) continue;
            foreach (var directory in Directory.EnumerateDirectories(root))
            {
                if (!Guid.TryParseExact(Path.GetFileName(directory), "D", out var id) || entries.ContainsKey(id)) continue;
                var folder = CheckedPath(root, id.ToString("D"));
                var pointer = ReadPointer(folder);
                if (pointer == null) continue;
                var version = CheckedPath(folder, pointer.Version.ToString());
                var meta = Read<Direction>(CheckedPath(version, "direction.json"));
                if (meta.Id != id || meta.Version != pointer.Version || pointer.Version < 1 || pointer.Revision < 1 ||
                    meta.Global != global && !string.Equals(this.Root(false), this.Root(true), OperatingSystem.IsWindows()
                        ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal) ||
                    meta.Roles.Length == 0 || meta.Roles.Distinct().Count() != meta.Roles.Length ||
                    meta.Roles.Any(x => !RoleCatalog.Names.Contains(x)) ||
                    meta.Languages.Concat(meta.Architectures).Concat(meta.Tasks).Concat(meta.Questions).Any(string.IsNullOrWhiteSpace))
                {
                    throw new InvalidDataException($"Проверьте описание направления {id}.");
                }
                entries[id] = new(meta, pointer.Enabled, pointer.Revision);
            }
        }
        return [.. entries.Values.OrderBy(x => x.Direction.Name, StringComparer.OrdinalIgnoreCase)
            .ThenBy(x => x.Direction.Global).ThenBy(x => x.Direction.Id)];
    }

    internal DecisionEngine LoadTree(Direction meta) => Read<DecisionEngine>(CheckedPath(VersionFolder(meta), "tree.json"));

    internal Dictionary<string, string> LoadRules(Direction meta) => meta.Roles.ToDictionary(role => role,
        role => File.ReadAllText(CheckedPath(VersionFolder(meta), "roles", role, "SKILL.md")));

    public DirectionEntry SetEnabled(DirectionEntry entry, bool enabled)
    {
        var folder = this.Folder(entry.Direction);
        using var gate = Lock(folder, entry.Revision);
        var next = entry with { Enabled = enabled, Revision = entry.Revision + 1 };
        Publish(folder, next);
        return next;
    }

    internal DirectionEntry Save(Direction meta, DecisionEngine tree, long expectedRevision, bool enabled)
    {
        string folder = this.Folder(meta);
        Directory.CreateDirectory(folder);
        using var gate = Lock(folder, expectedRevision);
        int number = meta.Version + 1;
        while (Directory.Exists(CheckedPath(folder, number.ToString()))) number++;
        var saved = meta with { Version = number };
        var version = this.VersionFolder(saved);
        Directory.CreateDirectory(version);
        Write(Path.Combine(version, "direction.json"), saved);
        Write(Path.Combine(version, "tree.json"), tree);
        foreach (var role in saved.Roles)
        {
            var roleFolder = CheckedPath(version, "roles", role);
            Directory.CreateDirectory(roleFolder);
            File.WriteAllText(Path.Combine(roleFolder, "SKILL.md"), saved.Instructions(role));
        }
        var result = new DirectionEntry(saved, enabled, expectedRevision + 1);
        Publish(folder, result);
        return result;
    }

    private string Root(bool global) => global
        ? CheckedPath(this.home, "directions")
        : CheckedPath(this.project, ".freehand", "directions");

    private string Folder(Direction meta) => CheckedPath(this.Root(meta.Global), meta.Id.ToString("D"));

    private string VersionFolder(Direction meta) => CheckedPath(this.Folder(meta), meta.Version.ToString());

    private static string CheckedPath(string root, params string[] parts)
    {
        foreach (var part in parts)
        {
            if (part is "." or ".." || part != Path.GetFileName(part)) throw new InvalidDataException("Недопустимый путь направления.");
            root = Path.Combine(root, part);
            if (new FileInfo(root).LinkTarget is not null || new DirectoryInfo(root).LinkTarget is not null ||
                Path.Exists(root) && (File.GetAttributes(root) & FileAttributes.ReparsePoint) != 0)
                throw new InvalidDataException($"Ссылка в каталоге направлений недопустима. Проверьте {root}.");
        }
        return root;
    }

    private sealed record Pointer(int Version, bool Enabled, long Revision);

    private static T Read<T>(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
        return JsonSerializer.Deserialize<T>(stream, Json) ?? throw new InvalidDataException($"Нет данных в {path}.");
    }

    private static void Write<T>(string path, T value)
    {
        using var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        JsonSerializer.Serialize(stream, value, Json);
        stream.Flush(true);
    }

    private static Pointer? ReadPointer(string folder)
    {
        var path = CheckedPath(folder, ActiveFile);
        return File.Exists(path) ? Read<Pointer>(path) : null;
    }

    private static FileStream Lock(string folder, long expectedRevision)
    {
        var stream = new FileStream(CheckedPath(folder, ".lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        try
        {
            if ((ReadPointer(folder)?.Revision ?? 0) != expectedRevision)
                throw new InvalidOperationException("Направление изменено другим клиентом. Откройте актуальную версию.");
            return stream;
        }
        catch
        {
            stream.Dispose();
            throw;
        }
    }

    private static void Publish(string folder, DirectionEntry entry)
    {
        var temp = Path.Combine(folder, $".active-{Guid.NewGuid():N}.tmp");
        Write(temp, new Pointer(entry.Direction.Version, entry.Enabled, entry.Revision));
        File.Move(temp, Path.Combine(folder, ActiveFile), overwrite: true);
    }
}
