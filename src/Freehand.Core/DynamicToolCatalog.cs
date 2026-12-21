using System.ComponentModel;
using System.Globalization;
using System.Text;
using Microsoft.Extensions.AI;

namespace Freehand.Core;

/// <summary>Настройки динамического каталога внешних (MCP) инструментов.</summary>
public sealed class DynamicToolCatalogOptions
{
    /// <summary>Порог числа внешних инструментов, до которого они передаются в модель напрямую без отложенной загрузки.</summary>
    public int DirectExposeMaxTools { get; init; } = 8;

    /// <summary>Порог суммарной оценки токенов схем внешних инструментов для прямого режима.</summary>
    public int DirectExposeMaxTokens { get; init; } = 3_000;

    /// <summary>Максимальное число одновременно активированных внешних инструментов в on-demand режиме.</summary>
    public int MaxActiveExternalTools { get; init; } = 8;
}

/// <summary>Запись каталога внешних инструментов с привязкой к MCP-серверу и оценкой веса схемы.</summary>
public sealed record ToolCatalogEntry(
    string Name,
    string ServerName,
    string Description,
    int EstimatedTokens,
    AIFunction Tool);

/// <summary>Снимок состояния каталога инструментов для команды <c>/context tools</c> и диагностики.</summary>
public sealed record ToolCatalogSnapshot(
    bool IsOnDemandMode,
    int TotalExternalTools,
    int TotalExternalTokens,
    int ActiveExternalTools,
    int ActiveExternalTokens,
    int SavedTokens,
    IReadOnlyList<string> ActiveToolNames,
    IReadOnlyList<(string ServerName, int ToolCount, int EstimatedTokens)> Servers);

/// <summary>
/// Динамический каталог внешних (MCP) инструментов с прогрессивным раскрытием (on-demand loading).
/// Когда подключено много MCP-серверов/инструментов, вместо отправки десятков килобайт JSON-схем на каждом ходе
/// в LLM передаются только компактный индекс серверов и мета-инструменты <c>search_tools</c>, <c>activate_tools</c>
/// и <c>deactivate_tools</c>, а выбранные инструменты подключаются точечно на нужные ходы.
/// </summary>
public sealed class DynamicToolCatalog
{
    /// <summary>Имя инструмента поиска по каталогу MCP-инструментов.</summary>
    public const string SearchToolsName = "search_tools";

    /// <summary>Имя инструмента активации нужных MCP-инструментов в текущем контексте.</summary>
    public const string ActivateToolsName = "activate_tools";

    /// <summary>Имя инструмента выгрузки неиспользуемых MCP-инструментов из контекста.</summary>
    public const string DeactivateToolsName = "deactivate_tools";

    private readonly Lock gate = new();
    private readonly DynamicToolCatalogOptions options;
    private readonly Dictionary<string, ToolCatalogEntry> byName = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<ToolCatalogEntry> ordered = [];
    private readonly List<string> activeOrder = [];
    private readonly IReadOnlyList<AIFunction> metaTools;
    private int totalExternalTokens;

    /// <summary>Создаёт каталог из набора внешних инструментов и карты соответствия <c>инструмент -> MCP-сервер</c>.</summary>
    public DynamicToolCatalog(
        IEnumerable<AIFunction>? externalTools = null,
        IReadOnlyDictionary<string, string>? toolServerMap = null,
        DynamicToolCatalogOptions? options = null)
    {
        this.options = options ?? new DynamicToolCatalogOptions();
        this.metaTools = [this.CreateSearchTool(), this.CreateActivateTool(), this.CreateDeactivateTool()];
        if (externalTools is not null)
        {
            this.ReplaceExternalTools(externalTools, toolServerMap);
        }
    }

    /// <summary>Включён ли сейчас режим отложенного подключения внешних инструментов.</summary>
    public bool IsOnDemandMode
    {
        get
        {
            lock (this.gate)
            {
                return this.IsOnDemandModeLocked();
            }
        }
    }

    /// <summary>Полностью заменяет набор зарегистрированных внешних инструментов (например, после <c>/mcp reload</c>).</summary>
    public void ReplaceExternalTools(
        IEnumerable<AIFunction> externalTools,
        IReadOnlyDictionary<string, string>? toolServerMap = null)
    {
        lock (this.gate)
        {
            this.byName.Clear();
            this.ordered.Clear();
            this.totalExternalTokens = 0;

            foreach (var tool in externalTools)
            {
                var server = toolServerMap is not null && toolServerMap.TryGetValue(tool.Name, out var s) && !string.IsNullOrWhiteSpace(s)
                    ? s
                    : "mcp";
                var (_, estimatedTokens) = PromptProfiler.EstimateToolSize(tool);
                var entry = new ToolCatalogEntry(
                    tool.Name,
                    server,
                    (tool.Description ?? string.Empty).ReplaceLineEndings(" ").Trim(),
                    estimatedTokens,
                    tool);
                if (this.byName.TryAdd(entry.Name, entry))
                {
                    this.ordered.Add(entry);
                    this.totalExternalTokens += estimatedTokens;
                }
            }

            // Сохраняем среди активных только те инструменты, которые всё ещё присутствуют после перезагрузки MCP.
            this.activeOrder.RemoveAll(name => !this.byName.ContainsKey(name));
        }
    }

    /// <summary>Находит любой зарегистрированный внешний инструмент по имени (независимо от того, активен ли он сейчас).</summary>
    public bool TryGetExternalTool(string name, out AIFunction? tool)
    {
        lock (this.gate)
        {
            if (this.byName.TryGetValue(name, out var entry))
            {
                tool = entry.Tool;
                return true;
            }

            tool = null;
            return false;
        }
    }

    /// <summary>
    /// Возвращает набор инструментов для отправки в LLM на текущем ходе:
    /// в прямом режиме — все внешние инструменты; в on-demand режиме — мета-инструменты и только активированные.
    /// </summary>
    public IReadOnlyList<AIFunction> GetExposedTools()
    {
        lock (this.gate)
        {
            if (this.ordered.Count == 0)
            {
                return [];
            }

            if (!this.IsOnDemandModeLocked())
            {
                return this.ordered.Select(e => e.Tool).ToList();
            }

            var list = new List<AIFunction>(this.metaTools.Count + this.activeOrder.Count);
            list.AddRange(this.metaTools);
            foreach (var name in this.activeOrder)
            {
                if (this.byName.TryGetValue(name, out var entry))
                {
                    list.Add(entry.Tool);
                }
            }

            return list;
        }
    }

    /// <summary>Возвращает карту <c>имя инструмента -> группа</c> для профилировщика промптов.</summary>
    public Dictionary<string, string> BuildToolGroupMap()
    {
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            [SearchToolsName] = "coordinator",
            [ActivateToolsName] = "coordinator",
            [DeactivateToolsName] = "coordinator",
        };

        lock (this.gate)
        {
            foreach (var entry in this.ordered)
            {
                map[entry.Name] = $"mcp:{entry.ServerName}";
            }
        }

        return map;
    }

    /// <summary>
    /// Формирует компактную секцию системного промпта со списком MCP-серверов в on-demand режиме.
    /// В прямом режиме возвращает <see langword="null"/>, так как схемы инструментов уже переданы модели.
    /// </summary>
    public string? BuildSystemPromptSection()
    {
        lock (this.gate)
        {
            if (!this.IsOnDemandModeLocked() || this.ordered.Count == 0)
            {
                return null;
            }

            var sb = new StringBuilder();
            sb.AppendLine(string.Create(
                CultureInfo.InvariantCulture,
                $"External MCP tools catalog (on-demand loading enabled to protect context budget; {this.ordered.Count} tools total, ~{this.totalExternalTokens:N0} tokens saved when inactive):"));

            foreach (var group in this.ordered
                .GroupBy(e => e.ServerName, StringComparer.OrdinalIgnoreCase)
                .OrderBy(g => g.Key, StringComparer.OrdinalIgnoreCase))
            {
                var names = group.Select(e => e.Name).Take(8).ToList();
                var suffix = group.Count() > names.Count ? $", +{group.Count() - names.Count} more" : string.Empty;
                sb.AppendLine(string.Create(
                    CultureInfo.InvariantCulture,
                    $"- {group.Key} ({group.Count()} tools): {string.Join(", ", names)}{suffix}"));
            }

            sb.Append("Call `search_tools` to find exact tool names and `activate_tools` to enable only the 1-5 tools needed for the current step. Call `deactivate_tools` when done.");
            return sb.ToString();
        }
    }

    /// <summary>Ищет внешние инструменты по ключевым словам и/или имени MCP-сервера.</summary>
    public IReadOnlyList<ToolCatalogEntry> Search(string? query = null, string? server = null, int maxResults = 15)
    {
        var tokens = string.IsNullOrWhiteSpace(query)
            ? []
            : query.Split([' ', ',', ';', '\t', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

        lock (this.gate)
        {
            var scored = new List<(ToolCatalogEntry Entry, int Score)>();
            foreach (var entry in this.ordered)
            {
                if (!string.IsNullOrWhiteSpace(server)
                    && !entry.ServerName.Equals(server.Trim(), StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                if (tokens.Length == 0)
                {
                    scored.Add((entry, 1));
                    continue;
                }

                var score = 0;
                foreach (var token in tokens)
                {
                    if (entry.Name.Equals(token, StringComparison.OrdinalIgnoreCase))
                    {
                        score += 10;
                    }
                    else if (entry.Name.Contains(token, StringComparison.OrdinalIgnoreCase))
                    {
                        score += 5;
                    }

                    if (entry.ServerName.Contains(token, StringComparison.OrdinalIgnoreCase))
                    {
                        score += 3;
                    }

                    if (entry.Description.Contains(token, StringComparison.OrdinalIgnoreCase))
                    {
                        score += 2;
                    }
                }

                if (score > 0)
                {
                    scored.Add((entry, score));
                }
            }

            return scored
                .OrderByDescending(x => x.Score)
                .ThenBy(x => x.Entry.Name, StringComparer.OrdinalIgnoreCase)
                .Take(Math.Clamp(maxResults, 1, 30))
                .Select(x => x.Entry)
                .ToList();
        }
    }

    /// <summary>Подключает указанные внешние инструменты к активному набору с LRU-ограничением.</summary>
    public (IReadOnlyList<string> Activated, IReadOnlyList<string> Missing, IReadOnlyList<string> Evicted) Activate(IEnumerable<string> names)
    {
        var activated = new List<string>();
        var missing = new List<string>();
        var evicted = new List<string>();

        lock (this.gate)
        {
            var maxActive = Math.Max(1, this.options.MaxActiveExternalTools);
            foreach (var raw in names)
            {
                var trimmed = raw.Trim();
                if (trimmed.Length == 0)
                {
                    continue;
                }

                if (!this.byName.TryGetValue(trimmed, out var entry))
                {
                    missing.Add(trimmed);
                    continue;
                }

                this.activeOrder.RemoveAll(n => n.Equals(entry.Name, StringComparison.OrdinalIgnoreCase));
                this.activeOrder.Add(entry.Name);
                activated.Add(entry.Name);

                while (this.activeOrder.Count > maxActive)
                {
                    var oldest = this.activeOrder[0];
                    this.activeOrder.RemoveAt(0);
                    evicted.Add(oldest);
                }
            }
        }

        return (activated, missing, evicted);
    }

    /// <summary>Выгружает указанные инструменты (или все активные, если список пуст) для освобождения контекста.</summary>
    public int Deactivate(IEnumerable<string>? names = null)
    {
        lock (this.gate)
        {
            if (names is null)
            {
                var count = this.activeOrder.Count;
                this.activeOrder.Clear();
                return count;
            }

            var targets = names
                .Where(n => !string.IsNullOrWhiteSpace(n))
                .Select(n => n.Trim())
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            if (targets.Count == 0)
            {
                var count = this.activeOrder.Count;
                this.activeOrder.Clear();
                return count;
            }

            return this.activeOrder.RemoveAll(n => targets.Contains(n));
        }
    }

    /// <summary>Подбирает компактный набор внешних инструментов для изолированного субагента.</summary>
    public IReadOnlyList<AIFunction> SelectToolsForSubagent(
        IEnumerable<string>? explicitNames = null,
        string? searchQuery = null,
        int maxTools = 6)
    {
        var result = new List<AIFunction>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        lock (this.gate)
        {
            if (explicitNames is not null)
            {
                foreach (var name in explicitNames)
                {
                    if (result.Count >= maxTools)
                    {
                        break;
                    }

                    if (!string.IsNullOrWhiteSpace(name)
                        && this.byName.TryGetValue(name.Trim(), out var entry)
                        && seen.Add(entry.Name))
                    {
                        result.Add(entry.Tool);
                    }
                }
            }
        }

        if (result.Count < maxTools && !string.IsNullOrWhiteSpace(searchQuery))
        {
            foreach (var match in this.Search(searchQuery, maxResults: maxTools))
            {
                if (result.Count >= maxTools)
                {
                    break;
                }

                if (seen.Add(match.Name))
                {
                    result.Add(match.Tool);
                }
            }
        }

        return result;
    }

    /// <summary>Возвращает снимок состояния каталога для отображения в <c>/context tools</c>.</summary>
    public ToolCatalogSnapshot GetSnapshot()
    {
        lock (this.gate)
        {
            var isOnDemand = this.IsOnDemandModeLocked();
            var activeNames = isOnDemand
                ? this.activeOrder.ToList()
                : this.ordered.Select(e => e.Name).ToList();
            var activeTokens = isOnDemand
                ? this.activeOrder.Sum(name => this.byName.TryGetValue(name, out var e) ? e.EstimatedTokens : 0)
                : this.totalExternalTokens;
            var saved = isOnDemand ? Math.Max(0, this.totalExternalTokens - activeTokens) : 0;
            var servers = this.ordered
                .GroupBy(e => e.ServerName, StringComparer.OrdinalIgnoreCase)
                .Select(g => (g.Key, g.Count(), g.Sum(x => x.EstimatedTokens)))
                .OrderByDescending(s => s.Item3)
                .ThenBy(s => s.Key, StringComparer.OrdinalIgnoreCase)
                .ToList();

            return new ToolCatalogSnapshot(
                IsOnDemandMode: isOnDemand,
                TotalExternalTools: this.ordered.Count,
                TotalExternalTokens: this.totalExternalTokens,
                ActiveExternalTools: activeNames.Count,
                ActiveExternalTokens: activeTokens,
                SavedTokens: saved,
                ActiveToolNames: activeNames,
                Servers: servers);
        }
    }

    private bool IsOnDemandModeLocked() =>
        this.ordered.Count > this.options.DirectExposeMaxTools
        || this.totalExternalTokens > this.options.DirectExposeMaxTokens;

    private AIFunction CreateSearchTool() => AIFunctionFactory.Create(
        (
            [Description("Optional keywords to search external MCP tools by name, server, or description.")] string? query = null,
            [Description("Optional exact MCP server name filter.")] string? server = null,
            [Description("Maximum results to return (1..30, default 12).")] int limit = 12) =>
        {
            var matches = this.Search(query, server, limit);
            if (matches.Count == 0)
            {
                return "No matching external tools found.";
            }

            var sb = new StringBuilder();
            sb.AppendLine(string.Create(CultureInfo.InvariantCulture, $"Found {matches.Count} tool(s):"));
            foreach (var m in matches)
            {
                var desc = m.Description.Length > 140 ? m.Description[..140] + "…" : m.Description;
                sb.AppendLine(string.Create(
                    CultureInfo.InvariantCulture,
                    $"- {m.Name} [{m.ServerName}, ~{m.EstimatedTokens} tok]: {desc}"));
            }

            sb.Append("Use `activate_tools` with a comma-separated list of names to enable needed tools.");
            return sb.ToString();
        },
        name: SearchToolsName,
        description: "Search available external MCP tools without loading their full schemas into context.");

    private AIFunction CreateActivateTool() => AIFunctionFactory.Create(
        ([Description("Comma-separated list of exact MCP tool names to enable for upcoming turns (e.g. 'mcp_web_search, mcp_fetch_page').")] string names) =>
        {
            var list = (names ?? string.Empty).Split([',', ';', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            var (activated, missing, evicted) = this.Activate(list);
            var sb = new StringBuilder();
            if (activated.Count > 0)
            {
                sb.Append("Activated tools (available starting next turn): ").Append(string.Join(", ", activated)).Append('.');
            }
            else
            {
                sb.Append("No tools were activated.");
            }

            if (evicted.Count > 0)
            {
                sb.Append(" Evicted oldest active tools due to budget limit: ").Append(string.Join(", ", evicted)).Append('.');
            }

            if (missing.Count > 0)
            {
                sb.Append(" Not found: ").Append(string.Join(", ", missing)).Append('.');
            }

            return sb.ToString();
        },
        name: ActivateToolsName,
        description: "Enable specific external MCP tools by exact name so their schemas are attached on the next turn.");

    private AIFunction CreateDeactivateTool() => AIFunctionFactory.Create(
        ([Description("Optional comma-separated MCP tool names to disable; omit or leave empty to disable all active MCP tools and free context.")] string? names = null) =>
        {
            var list = string.IsNullOrWhiteSpace(names)
                ? null
                : names.Split([',', ';', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            var removed = this.Deactivate(list);
            return removed == 0
                ? "No active external tools to deactivate."
                : string.Create(CultureInfo.InvariantCulture, $"Deactivated {removed} external tool(s); context freed for upcoming turns.");
        },
        name: DeactivateToolsName,
        description: "Unload active external MCP tools from context to reduce prompt size.");
}
