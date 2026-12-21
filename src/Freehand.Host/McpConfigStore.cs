using System.Globalization;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Freehand.Agents.Host;

/// <summary>Область хранения пользовательского MCP-сервера.</summary>
public enum McpConfigScope
{
    /// <summary>Глобальный файл <c>~/.freehand/mcp.json</c> (доверенный по умолчанию).</summary>
    Global,

    /// <summary>Проектный файл <c>&lt;workdir&gt;/.mcp.json</c>.</summary>
    Project,
}

/// <summary>Источник конфигурации MCP-сервера.</summary>
public enum McpConfigSource
{
    /// <summary>Глобальный файл <c>~/.freehand/mcp.json</c>.</summary>
    Global,

    /// <summary>Проектный файл <c>.mcp.json</c> или <c>mcp.json</c>.</summary>
    Project,

    /// <summary>Раздел <c>Freehand:McpServers</c> в <c>appsettings.json</c>.</summary>
    AppSettings,

    /// <summary>Встроенный провайдер из <c>Freehand:McpProviders</c>.</summary>
    BuiltIn,
}

/// <summary>Описание настроенного MCP-сервера с его источником и возможностью редактирования.</summary>
public sealed record McpConfiguredServer(
    string Name,
    McpConfigSource Source,
    string? SourcePath,
    McpServerSettings Settings,
    bool IsEditable);

/// <summary>
/// Хранилище кастомных MCP-серверов в стандартном формате <c>{"mcpServers": { ... }}</c>
/// для глобального (<c>~/.freehand/mcp.json</c>) и проектного (<c>.mcp.json</c>) уровней.
/// </summary>
public static class McpConfigStore
{
    private static readonly JsonSerializerOptions WriteJsonOptions = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    /// <summary>Возвращает путь к файлу конфигурации для указанной области.</summary>
    public static string GetFilePath(McpConfigScope scope, string freehandHome, string workingDirectory) =>
        scope == McpConfigScope.Global
            ? Path.GetFullPath(Path.Combine(freehandHome, "mcp.json"))
            : Path.GetFullPath(Path.Combine(workingDirectory, ".mcp.json"));

    /// <summary>Собирает список всех настроенных MCP-серверов с указанием источника (с приоритетом проект → appsettings → глобальный).</summary>
    public static IReadOnlyList<McpConfiguredServer> ListConfiguredServers(
        IReadOnlyDictionary<string, McpServerSettings>? fromSettings,
        string workingDirectory,
        string freehandHome)
    {
        var merged = new Dictionary<string, McpConfiguredServer>(StringComparer.OrdinalIgnoreCase);

        if (!string.IsNullOrWhiteSpace(freehandHome))
        {
            var globalPath = GetFilePath(McpConfigScope.Global, freehandHome, workingDirectory);
            foreach (var (name, cfg) in McpManager.LoadFromFile(globalPath))
            {
                merged[name] = new McpConfiguredServer(name, McpConfigSource.Global, globalPath, cfg, IsEditable: true);
            }
        }

        if (fromSettings is not null)
        {
            var settingsPath = Path.Combine(AppContext.BaseDirectory, "appsettings.json");
            foreach (var (name, cfg) in fromSettings)
            {
                if (!string.IsNullOrWhiteSpace(name))
                {
                    merged[name] = new McpConfiguredServer(name, McpConfigSource.AppSettings, settingsPath, cfg, IsEditable: false);
                }
            }
        }

        if (!string.IsNullOrWhiteSpace(workingDirectory))
        {
            foreach (var (name, (cfg, file)) in McpManager.LoadProjectConfigurations(workingDirectory))
            {
                merged[name] = new McpConfiguredServer(name, McpConfigSource.Project, file, cfg, IsEditable: true);
            }
        }

        return merged.Values.OrderBy(s => s.Name, StringComparer.OrdinalIgnoreCase).ToList();
    }

    /// <summary>Проверяет имя и параметры MCP-сервера. Возвращает текст ошибки или <see langword="null"/>, если всё корректно.</summary>
    public static string? Validate(string name, McpServerSettings settings)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            return "Укажите имя MCP-сервера.";
        }

        var trimmedName = name.Trim();
        if (trimmedName.Any(char.IsControl))
        {
            return "Имя MCP-сервера не должно содержать управляющие символы.";
        }

        if (settings.TimeoutSeconds is < 1 or > 300)
        {
            return "Таймаут подключения должен быть в диапазоне от 1 до 300 секунд.";
        }

        var transport = (settings.Transport ?? string.Empty).Trim().ToLowerInvariant();
        var isHttp = transport is "http" or "sse" or "streamable-http"
            || (string.IsNullOrWhiteSpace(transport) && string.IsNullOrWhiteSpace(settings.Command) && !string.IsNullOrWhiteSpace(settings.Url));

        if (isHttp)
        {
            if (string.IsNullOrWhiteSpace(settings.Url))
            {
                return "Для HTTP/SSE-сервера укажите URL.";
            }

            if (!Uri.TryCreate(settings.Url.Trim(), UriKind.Absolute, out var uri)
                || uri.Scheme is not ("http" or "https"))
            {
                return $"Неверный URL «{settings.Url}»: требуется абсолютный адрес http:// или https://.";
            }

            return null;
        }

        if (string.IsNullOrWhiteSpace(settings.Command))
        {
            return "Для stdio-сервера укажите команду запуска (например, npx, dotnet, python или путь к файлу).";
        }

        return null;
    }

    /// <summary>Добавляет или обновляет MCP-сервер в JSON-файле (<c>mcpServers</c>) с атомарной записью.</summary>
    public static void SaveServer(string filePath, string serverName, McpServerSettings settings)
    {
        var trimmedName = serverName.Trim();
        var validationError = Validate(trimmedName, settings);
        if (validationError is not null)
        {
            throw new ArgumentException(validationError, nameof(settings));
        }

        var (root, serversObj) = LoadOrCreateRoot(filePath);
        RemoveCaseInsensitiveKey(serversObj, trimmedName);
        serversObj[trimmedName] = SerializeServerNode(settings);
        WriteRootAtomically(filePath, root);
    }

    /// <summary>Удаляет MCP-сервер из JSON-файла. Возвращает <see langword="true"/>, если запись существовала.</summary>
    public static bool DeleteServer(string filePath, string serverName)
    {
        if (!File.Exists(filePath) || string.IsNullOrWhiteSpace(serverName))
        {
            return false;
        }

        var (root, serversObj) = LoadOrCreateRoot(filePath);
        if (!RemoveCaseInsensitiveKey(serversObj, serverName.Trim()))
        {
            return false;
        }

        WriteRootAtomically(filePath, root);
        return true;
    }

    /// <summary>
    /// Разбирает JSON-фрагмент для импорта кастомных MCP-серверов.
    /// Поддерживает: <c>{"mcpServers": {...}}</c>, словарь <c>{"name": {...}}</c> или одиночный объект с полем <c>"name"</c>.
    /// </summary>
    public static Dictionary<string, McpServerSettings> ParseImportJson(string jsonText)
    {
        if (string.IsNullOrWhiteSpace(jsonText))
        {
            throw new ArgumentException("Вставьте JSON-описание MCP-сервера.", nameof(jsonText));
        }

        JsonDocument doc;
        try
        {
            doc = JsonDocument.Parse(jsonText, new JsonDocumentOptions
            {
                AllowTrailingCommas = true,
                CommentHandling = JsonCommentHandling.Skip,
            });
        }
        catch (JsonException ex)
        {
            throw new ArgumentException($"Ошибка разбора JSON: {ex.Message}", nameof(jsonText), ex);
        }

        using (doc)
        {
            if (doc.RootElement.ValueKind != JsonValueKind.Object)
            {
                throw new ArgumentException("Корневой элемент JSON должен быть объектом.", nameof(jsonText));
            }

            var result = new Dictionary<string, McpServerSettings>(StringComparer.OrdinalIgnoreCase);

            // Вариант 1: стандартная обёртка {"mcpServers": { "name": { ... } }}.
            if ((doc.RootElement.TryGetProperty("mcpServers", out var serversElement)
                 || doc.RootElement.TryGetProperty("McpServers", out serversElement))
                && serversElement.ValueKind == JsonValueKind.Object)
            {
                foreach (var prop in serversElement.EnumerateObject())
                {
                    if (prop.Value.ValueKind != JsonValueKind.Object)
                    {
                        continue;
                    }

                    var cfg = McpManager.ParseServerElement(prop.Value);
                    var error = Validate(prop.Name, cfg);
                    if (error is not null)
                    {
                        throw new ArgumentException($"Сервер «{prop.Name}»: {error}", nameof(jsonText));
                    }

                    result[prop.Name.Trim()] = cfg;
                }
            }
            // Вариант 2: одиночный объект вида {"name": "github", "command": "npx", ...}.
            else if (doc.RootElement.TryGetProperty("name", out var nameEl)
                     && nameEl.ValueKind == JsonValueKind.String
                     && (doc.RootElement.TryGetProperty("command", out _)
                         || doc.RootElement.TryGetProperty("url", out _)
                         || doc.RootElement.TryGetProperty("serverUrl", out _)))
            {
                var name = (nameEl.GetString() ?? string.Empty).Trim();
                var cfg = McpManager.ParseServerElement(doc.RootElement);
                var error = Validate(name, cfg);
                if (error is not null)
                {
                    throw new ArgumentException(error, nameof(jsonText));
                }

                result[name] = cfg;
            }
            // Вариант 3: словарь {"my-server": {"command": "...", ...}}.
            else
            {
                foreach (var prop in doc.RootElement.EnumerateObject())
                {
                    if (prop.Value.ValueKind != JsonValueKind.Object)
                    {
                        continue;
                    }

                    var cfg = McpManager.ParseServerElement(prop.Value);
                    var error = Validate(prop.Name, cfg);
                    if (error is not null)
                    {
                        throw new ArgumentException($"Сервер «{prop.Name}»: {error}", nameof(jsonText));
                    }

                    result[prop.Name.Trim()] = cfg;
                }
            }

            if (result.Count == 0)
            {
                throw new ArgumentException(
                    "В JSON не найдено ни одного MCP-сервера. Ожидается формат {\"mcpServers\": {\"имя\": {\"command\": \"...\"}}} или {\"имя\": {\"url\": \"https://...\"}}.",
                    nameof(jsonText));
            }

            return result;
        }
    }

    private static (JsonObject Root, JsonObject Servers) LoadOrCreateRoot(string filePath)
    {
        JsonObject? root = null;
        if (File.Exists(filePath))
        {
            var text = File.ReadAllText(filePath);
            if (!string.IsNullOrWhiteSpace(text))
            {
                root = JsonNode.Parse(text, documentOptions: new JsonDocumentOptions
                {
                    AllowTrailingCommas = true,
                    CommentHandling = JsonCommentHandling.Skip,
                }) as JsonObject;
            }
        }

        root ??= new JsonObject();

        JsonObject? servers = null;
        if (root.TryGetPropertyValue("mcpServers", out var existingLower) && existingLower is JsonObject lowerObj)
        {
            servers = lowerObj;
        }
        else if (root.TryGetPropertyValue("McpServers", out var existingUpper) && existingUpper is JsonObject upperObj)
        {
            servers = upperObj;
        }
        else
        {
            servers = new JsonObject();
            root["mcpServers"] = servers;
        }

        return (root, servers);
    }

    private static bool RemoveCaseInsensitiveKey(JsonObject obj, string key)
    {
        var existingKey = obj.Select(p => p.Key)
            .FirstOrDefault(k => k.Equals(key, StringComparison.OrdinalIgnoreCase));
        if (existingKey is null)
        {
            return false;
        }

        return obj.Remove(existingKey);
    }

    private static JsonObject SerializeServerNode(McpServerSettings settings)
    {
        var node = new JsonObject();
        var transport = (settings.Transport ?? string.Empty).Trim().ToLowerInvariant();
        var isHttp = transport is "http" or "sse" or "streamable-http"
            || (string.IsNullOrWhiteSpace(transport) && string.IsNullOrWhiteSpace(settings.Command) && !string.IsNullOrWhiteSpace(settings.Url));

        if (!string.IsNullOrWhiteSpace(transport))
        {
            node["transport"] = transport;
        }

        if (isHttp)
        {
            node["url"] = settings.Url?.Trim();
            if (settings.Headers.Count > 0)
            {
                var headersObj = new JsonObject();
                foreach (var (k, v) in settings.Headers.OrderBy(p => p.Key, StringComparer.OrdinalIgnoreCase))
                {
                    if (!string.IsNullOrWhiteSpace(k))
                    {
                        headersObj[k.Trim()] = v;
                    }
                }

                if (headersObj.Count > 0)
                {
                    node["headers"] = headersObj;
                }
            }
        }
        else
        {
            node["command"] = settings.Command?.Trim();
            if (settings.Args.Count > 0)
            {
                var argsArray = new JsonArray();
                foreach (var arg in settings.Args)
                {
                    argsArray.Add(arg);
                }

                node["args"] = argsArray;
            }

            if (!string.IsNullOrWhiteSpace(settings.WorkingDirectory))
            {
                node["workingDirectory"] = settings.WorkingDirectory.Trim();
            }

            if (settings.Env.Count > 0)
            {
                var envObj = new JsonObject();
                foreach (var (k, v) in settings.Env.OrderBy(p => p.Key, StringComparer.Ordinal))
                {
                    if (!string.IsNullOrWhiteSpace(k))
                    {
                        envObj[k.Trim()] = v ?? string.Empty;
                    }
                }

                if (envObj.Count > 0)
                {
                    node["env"] = envObj;
                }
            }
        }

        if (!settings.Enabled)
        {
            node["enabled"] = false;
        }

        if (settings.TimeoutSeconds != 30)
        {
            node["timeoutSeconds"] = settings.TimeoutSeconds;
        }

        return node;
    }

    private static void WriteRootAtomically(string filePath, JsonObject root)
    {
        var directory = Path.GetDirectoryName(filePath);
        if (!string.IsNullOrWhiteSpace(directory))
        {
            Directory.CreateDirectory(directory);
        }

        var tempPath = filePath + "." + Environment.ProcessId.ToString(CultureInfo.InvariantCulture) + ".tmp";
        var options = new FileStreamOptions { Mode = FileMode.Create, Access = FileAccess.Write };
        if (!OperatingSystem.IsWindows())
        {
            options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        }

        using (var stream = new FileStream(tempPath, options))
        using (var writer = new Utf8JsonWriter(stream, new JsonWriterOptions
        {
            Indented = true,
            Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        }))
        {
            root.WriteTo(writer, WriteJsonOptions);
        }

        File.Move(tempPath, filePath, overwrite: true);
    }
}
