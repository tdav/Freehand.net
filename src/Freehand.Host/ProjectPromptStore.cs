using Microsoft.Extensions.AI;

namespace Freehand.Agents.Host;

/// <summary>Инструкции пользователя из его профиля. Содержимое проекта не может подменить их при открытии.</summary>
public static class ProjectPromptStore
{
    private static string PathFor(string home, string project)
    {
        var key = Path.TrimEndingDirectorySeparator(Path.GetFullPath(project));
        if (OperatingSystem.IsWindows()) key = key.ToUpperInvariant();
        return Path.Combine(home, "prompts", WorkflowWorkspace.Hash(key) + ".txt");
    }

    public static string Load(string home, string project)
    {
        var path = PathFor(home, project);
        return File.Exists(path) ? File.ReadAllText(path) : string.Empty;
    }

    public static void Save(string home, string project, string text)
    {
        var path = PathFor(home, project);
        if (string.IsNullOrWhiteSpace(text))
        {
            if (File.Exists(path)) File.Delete(path);
            return;
        }

        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllText(temp, text);
            File.Move(temp, path, overwrite: true);
        }
        finally
        {
            File.Delete(temp);
        }
    }
}

/// <summary>
/// Дополняет запрос до расчёта бюджета. Текст проекта не становится репликой в чате,
/// не попадает в заголовок сессии и не накапливается в истории при повторных запросах.
/// </summary>
internal sealed class ProjectPromptClient(IChatClient inner, Func<string?> currentPrompt) : DelegatingChatClient(inner)
{
    public override Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages,
        ChatOptions? options = null, CancellationToken cancellationToken = default) =>
        base.GetResponseAsync(this.WithPrompt(messages), options, cancellationToken);

    public override IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages,
        ChatOptions? options = null, CancellationToken cancellationToken = default) =>
        base.GetStreamingResponseAsync(this.WithPrompt(messages), options, cancellationToken);

    private IEnumerable<ChatMessage> WithPrompt(IEnumerable<ChatMessage> messages)
    {
        var prompt = currentPrompt();
        if (string.IsNullOrWhiteSpace(prompt)) return messages;
        var result = messages.ToList();
        var index = result.TakeWhile(m => m.Role == ChatRole.System).Count();
        result.Insert(index, new ChatMessage(ChatRole.System, "Инструкции пользователя для проекта:\n" + prompt));
        return result;
    }
}
