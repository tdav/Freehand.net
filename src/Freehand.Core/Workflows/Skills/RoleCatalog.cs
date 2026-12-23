namespace Freehand.Core.Workflows;

/// <summary>Неизменяемые профили ролей, доступные и без каталога проекта.</summary>
public static class RoleCatalog
{
    public static IReadOnlyList<string> Names { get; } =
        Array.AsReadOnly<string>(["planner", "interviewer", "researcher", "specifier", "verifier"]);

    private static readonly Dictionary<string, string> Resources =
        Names.ToDictionary(name => name, ReadResource, StringComparer.OrdinalIgnoreCase);

    public static string Get(string role) => Resources.TryGetValue(role, out string? text)
        ? text : throw new ArgumentException($"Неизвестная роль «{role}».", nameof(role));

    private static string ReadResource(string name)
    {
        using var stream = typeof(RoleCatalog).Assembly.GetManifestResourceStream($"Freehand.Core.RoleSkills.{name}.SKILL.md")
            ?? throw new InvalidOperationException($"В поставке отсутствует встроенный навык {name}.");
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }
}
