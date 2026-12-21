using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.AI;

namespace Freehand.Core;

/// <summary>Статистика размера одного инструмента в отправляемом промпте.</summary>
public sealed record PromptToolStat(string Name, string Group, int Chars, int EstimatedTokens);

/// <summary>Агрегированная статистика инструментов по группе (оболочка, скиллы, координатор, MCP-сервер).</summary>
public sealed record PromptToolGroupStat(string Group, int ToolCount, int Chars, int EstimatedTokens);

/// <summary>Агрегированная статистика сообщений диалога по категориям содержимого.</summary>
public sealed record PromptMessageCategoryStat(string Category, int Count, int Chars, int EstimatedTokens);

/// <summary>
/// Детализированный снимок одного запроса к LLM: состав системного промпта, схем инструментов и сообщений истории,
/// сравнение с эффективным лимитом контекста и фактические токены после ответа модели.
/// </summary>
public sealed record PromptBreakdown(
    DateTimeOffset CapturedAt,
    string FlowId,
    string AgentRole,
    string ModelId,
    string? ProviderName,
    int SystemPromptChars,
    int SystemPromptTokens,
    int ToolCount,
    int ToolsChars,
    int ToolsTokens,
    IReadOnlyList<PromptToolGroupStat> ToolGroups,
    IReadOnlyList<PromptToolStat> HeaviestTools,
    int MessageCount,
    int MessagesChars,
    int MessagesTokens,
    IReadOnlyList<PromptMessageCategoryStat> MessageCategories,
    int EstimatedTotalTokens,
    int? EffectiveContextLimit,
    int? ConfiguredContextLimit,
    int? LearnedPrefillLimit,
    long? ActualInputTokens = null,
    long? ActualCachedTokens = null,
    long? ActualOutputTokens = null)
{
    /// <summary>Доля заполнения эффективного лимита контекста в процентах (по фактическим или оценочным токенам).</summary>
    public double? UsagePercent
    {
        get
        {
            if (this.EffectiveContextLimit is not > 0)
            {
                return null;
            }

            var current = this.ActualInputTokens is > 0 ? this.ActualInputTokens.Value : this.EstimatedTotalTokens;
            return Math.Round(current * 100.0 / this.EffectiveContextLimit.Value, 1);
        }
    }

    /// <summary>Возвращает копию снимка с заполненной фактической статистикой от провайдера модели.</summary>
    public PromptBreakdown WithActualUsage(UsageDetails? usage) => usage is null
        ? this
        : this with
        {
            ActualInputTokens = usage.InputTokenCount,
            ActualCachedTokens = usage.CachedInputTokenCount,
            ActualOutputTokens = usage.OutputTokenCount,
        };

    /// <summary>Компактная однострочная сводка для основного журнала и хука <c>pre_model_call</c>.</summary>
    public string FormatOneLine()
    {
        var limitText = this.EffectiveContextLimit is { } lim
            ? string.Create(CultureInfo.InvariantCulture, $" / {lim:N0} ({this.UsagePercent:0.0}%)")
            : string.Empty;
        var learnedText = this.LearnedPrefillLimit is { } learned
            ? string.Create(CultureInfo.InvariantCulture, $" [prefill-cap={learned:N0}]")
            : string.Empty;
        var actualText = this.ActualInputTokens is > 0
            ? string.Create(
                CultureInfo.InvariantCulture,
                $" | actual={this.ActualInputTokens.Value:N0} (cached={this.ActualCachedTokens ?? 0:N0}, out={this.ActualOutputTokens ?? 0:N0})")
            : string.Empty;
        return string.Create(
            CultureInfo.InvariantCulture,
            $"flow={this.FlowId} role={this.AgentRole} model={this.ModelId} | est≈{this.EstimatedTotalTokens:N0}{limitText}{learnedText} | sys={this.SystemPromptTokens:N0} tools={this.ToolsTokens:N0}({this.ToolCount}) msgs={this.MessagesTokens:N0}({this.MessageCount}){actualText}");
    }

    /// <summary>Подробный текстовый отчёт для команды <c>/context</c> и журнала ошибок <c>errors-*.log</c>.</summary>
    public string FormatDetailedReport()
    {
        var sb = new StringBuilder(512);
        sb.AppendLine(string.Create(
            CultureInfo.InvariantCulture,
            $"Поток: {this.FlowId} (роль: {this.AgentRole}) | Модель: {this.ProviderName ?? "-"}/{this.ModelId}"));

        var limitPart = this.EffectiveContextLimit is { } eff
            ? string.Create(CultureInfo.InvariantCulture, $" / {eff:N0} ({this.UsagePercent:0.0}%)")
            : string.Empty;
        sb.AppendLine(string.Create(
            CultureInfo.InvariantCulture,
            $"Оценка промпта: ≈{this.EstimatedTotalTokens:N0} токенов{limitPart}"));

        if (this.ConfiguredContextLimit is not null || this.LearnedPrefillLimit is not null)
        {
            sb.AppendLine(string.Create(
                CultureInfo.InvariantCulture,
                $"Лимиты: модель={this.ConfiguredContextLimit?.ToString("N0", CultureInfo.InvariantCulture) ?? "—"}, эффективный={this.EffectiveContextLimit?.ToString("N0", CultureInfo.InvariantCulture) ?? "—"}, адаптивный prefill={this.LearnedPrefillLimit?.ToString("N0", CultureInfo.InvariantCulture) ?? "нет"}"));
        }

        if (this.ActualInputTokens is > 0)
        {
            var cachePct = this.ActualCachedTokens is > 0
                ? Math.Round(this.ActualCachedTokens.Value * 100.0 / this.ActualInputTokens.Value, 1)
                : 0.0;
            sb.AppendLine(string.Create(
                CultureInfo.InvariantCulture,
                $"Факт от провайдера: in={this.ActualInputTokens.Value:N0}, cached={this.ActualCachedTokens ?? 0:N0} ({cachePct:0.0}%), out={this.ActualOutputTokens ?? 0:N0}"));
        }

        sb.AppendLine(string.Create(
            CultureInfo.InvariantCulture,
            $"  • Системный промпт: ≈{this.SystemPromptTokens:N0} ток. ({this.SystemPromptChars:N0} симв.)"));
        sb.AppendLine(string.Create(
            CultureInfo.InvariantCulture,
            $"  • Схемы инструментов ({this.ToolCount}): ≈{this.ToolsTokens:N0} ток. ({this.ToolsChars:N0} симв.)"));
        foreach (var group in this.ToolGroups)
        {
            sb.AppendLine(string.Create(
                CultureInfo.InvariantCulture,
                $"      - {group.Group} ({group.ToolCount}): ≈{group.EstimatedTokens:N0} ток."));
        }

        if (this.HeaviestTools.Count > 0)
        {
            sb.AppendLine("      Топ тяжёлых инструментов: "
                + string.Join(", ", this.HeaviestTools.Select(t => string.Create(CultureInfo.InvariantCulture, $"{t.Name}≈{t.EstimatedTokens:N0}"))));
        }

        sb.AppendLine(string.Create(
            CultureInfo.InvariantCulture,
            $"  • История диалога ({this.MessageCount} сообщ.): ≈{this.MessagesTokens:N0} ток. ({this.MessagesChars:N0} симв.)"));
        foreach (var cat in this.MessageCategories)
        {
            sb.AppendLine(string.Create(
                CultureInfo.InvariantCulture,
                $"      - {cat.Category} ({cat.Count}): ≈{cat.EstimatedTokens:N0} ток. ({cat.Chars:N0} симв.)"));
        }

        return sb.ToString().TrimEnd();
    }

    /// <summary>Сериализует детализацию промпта в JSON-объект для хуков и структурированных логов.</summary>
    public JsonObject ToJsonObject()
    {
        var toolGroupsNode = new JsonArray();
        foreach (var group in this.ToolGroups)
        {
            toolGroupsNode.Add(new JsonObject
            {
                ["group"] = group.Group,
                ["count"] = group.ToolCount,
                ["chars"] = group.Chars,
                ["estimated_tokens"] = group.EstimatedTokens,
            });
        }

        var heaviestNode = new JsonArray();
        foreach (var tool in this.HeaviestTools)
        {
            heaviestNode.Add(new JsonObject
            {
                ["name"] = tool.Name,
                ["group"] = tool.Group,
                ["estimated_tokens"] = tool.EstimatedTokens,
            });
        }

        var categoriesNode = new JsonArray();
        foreach (var cat in this.MessageCategories)
        {
            categoriesNode.Add(new JsonObject
            {
                ["category"] = cat.Category,
                ["count"] = cat.Count,
                ["chars"] = cat.Chars,
                ["estimated_tokens"] = cat.EstimatedTokens,
            });
        }

        return new JsonObject
        {
            ["flow_id"] = this.FlowId,
            ["agent_role"] = this.AgentRole,
            ["model"] = this.ModelId,
            ["provider"] = this.ProviderName,
            ["estimated_total_tokens"] = this.EstimatedTotalTokens,
            ["effective_context_limit"] = this.EffectiveContextLimit,
            ["configured_context_limit"] = this.ConfiguredContextLimit,
            ["learned_prefill_limit"] = this.LearnedPrefillLimit,
            ["usage_percent"] = this.UsagePercent,
            ["system_prompt"] = new JsonObject
            {
                ["chars"] = this.SystemPromptChars,
                ["estimated_tokens"] = this.SystemPromptTokens,
            },
            ["tools"] = new JsonObject
            {
                ["count"] = this.ToolCount,
                ["chars"] = this.ToolsChars,
                ["estimated_tokens"] = this.ToolsTokens,
                ["groups"] = toolGroupsNode,
                ["heaviest"] = heaviestNode,
            },
            ["messages"] = new JsonObject
            {
                ["count"] = this.MessageCount,
                ["chars"] = this.MessagesChars,
                ["estimated_tokens"] = this.MessagesTokens,
                ["categories"] = categoriesNode,
            },
            ["actual_input_tokens"] = this.ActualInputTokens,
            ["actual_cached_tokens"] = this.ActualCachedTokens,
            ["actual_output_tokens"] = this.ActualOutputTokens,
        };
    }
}

/// <summary>
/// Предполётный профилировщик промптов: оценивает размер и структуру каждого запроса к LLM
/// (системный промпт, схемы инструментов, сообщения и вложения) без модификации исходных данных.
/// </summary>
public static class PromptProfiler
{
    private const int PerMessageOverheadTokens = 6;
    private const int PerToolSchemaOverheadChars = 32;

    /// <summary>
    /// Оценивает количество токенов в тексте с учётом языка и структуры:
    /// ASCII-текст ~3.8 симв./токен, кириллица и прочий не-ASCII ~2.0 симв./токен, CJK ~1.1 симв./токен,
    /// JSON-структура и пунктуация оцениваются с запасом, чтобы не занижать размер схем инструментов.
    /// </summary>
    public static int EstimateTokens(string? text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return 0;
        }

        double units = 0;
        foreach (var ch in text)
        {
            if (ch <= 0x7F)
            {
                if (ch is '{' or '}' or '[' or ']' or ':' or ',' or '"')
                {
                    units += 0.34;
                }
                else
                {
                    units += 0.27;
                }
            }
            else if (ch >= 0x4E00 && ch <= 0x9FFF)
            {
                // CJK-иероглифы обычно кодируются ~1 токен на символ.
                units += 0.95;
            }
            else
            {
                // Кириллица и другие многобайтовые алфавиты.
                units += 0.52;
            }
        }

        return Math.Max(1, (int)Math.Ceiling(units));
    }

    /// <summary>Оценивает размер одного инструмента (имя, описание и JSON-схема параметров) в символах и токенах.</summary>
    public static (int Chars, int EstimatedTokens) EstimateToolSize(AITool tool)
    {
        var chars = PerToolSchemaOverheadChars;
        var tokens = 0;

        if (!string.IsNullOrEmpty(tool.Name))
        {
            chars += tool.Name.Length;
            tokens += EstimateTokens(tool.Name);
        }

        if (!string.IsNullOrEmpty(tool.Description))
        {
            chars += tool.Description.Length;
            tokens += EstimateTokens(tool.Description);
        }

        if (tool is AIFunction fn)
        {
            var schema = fn.JsonSchema.ValueKind is JsonValueKind.Undefined or JsonValueKind.Null
                ? string.Empty
                : fn.JsonSchema.GetRawText();
            if (schema.Length > 0)
            {
                chars += schema.Length;
                tokens += EstimateTokens(schema);
            }
        }

        tokens += 12; // Служебная обёртка декларации функции в протоколе Chat Completions / Messages.
        return (chars, tokens);
    }

    /// <summary>Строит детализированную разбивку отправляемого запроса к LLM.</summary>
    public static PromptBreakdown Analyze(
        IEnumerable<ChatMessage> messages,
        ChatOptions? options,
        string flowId = "main",
        string agentRole = "primary",
        string? modelId = null,
        string? providerName = null,
        IReadOnlyDictionary<string, string>? toolGroupMap = null,
        int? effectiveContextLimit = null,
        int? configuredContextLimit = null,
        int? learnedPrefillLimit = null)
    {
        var systemChars = 0;
        var systemTokens = 0;

        if (!string.IsNullOrEmpty(options?.Instructions))
        {
            systemChars += options.Instructions.Length;
            systemTokens += EstimateTokens(options.Instructions);
        }

        var messageCount = 0;
        var messagesChars = 0;
        var messagesTokens = 0;
        var categories = new Dictionary<string, (int Count, int Chars, int Tokens)>(StringComparer.Ordinal);

        void AddCategory(string category, int chars, int tokens, bool incrementCount = true)
        {
            categories.TryGetValue(category, out var cur);
            categories[category] = (cur.Count + (incrementCount ? 1 : 0), cur.Chars + chars, cur.Tokens + tokens);
            messagesChars += chars;
            messagesTokens += tokens;
        }

        foreach (var message in messages)
        {
            if (message.Role == ChatRole.System)
            {
                var sysText = message.Text ?? string.Empty;
                systemChars += sysText.Length;
                systemTokens += EstimateTokens(sysText) + PerMessageOverheadTokens;
                continue;
            }

            messageCount++;
            messagesTokens += PerMessageOverheadTokens;

            if (message.Contents.Count == 0)
            {
                var text = message.Text ?? string.Empty;
                var category = ClassifyTextMessage(message.Role, text);
                AddCategory(category, text.Length, EstimateTokens(text));
                continue;
            }

            foreach (var content in message.Contents)
            {
                switch (content)
                {
                    case TextContent textContent:
                        var text = textContent.Text ?? string.Empty;
                        var category = ClassifyTextMessage(message.Role, text);
                        AddCategory(category, text.Length, EstimateTokens(text));
                        break;

                    case TextReasoningContent reasoning:
                        var rChars = (reasoning.Text?.Length ?? 0) + (reasoning.ProtectedData?.Length ?? 0);
                        var rTokens = EstimateTokens(reasoning.Text) + EstimateTokens(reasoning.ProtectedData);
                        AddCategory("reasoning", rChars, rTokens);
                        break;

                    case FunctionCallContent call:
                        var argsText = call.Arguments is { Count: > 0 }
                            ? JsonSerializer.Serialize(call.Arguments, AIJsonUtilities.DefaultOptions)
                            : string.Empty;
                        var callChars = (call.Name?.Length ?? 0) + argsText.Length + 16;
                        var callTokens = EstimateTokens(call.Name) + EstimateTokens(argsText) + 8;
                        AddCategory("tool_calls", callChars, callTokens);
                        break;

                    case FunctionResultContent result:
                        var resultText = result.Result switch
                        {
                            null => string.Empty,
                            string s => s,
                            JsonElement je => je.GetRawText(),
                            _ => JsonSerializer.Serialize(result.Result, AIJsonUtilities.DefaultOptions),
                        };
                        AddCategory("tool_results", resultText.Length, EstimateTokens(resultText));
                        break;

                    case DataContent data:
                        var dataChars = data.Data.Length;
                        // Бинарные вложения (например, изображения) оцениваются консервативно по базовому бюджету.
                        var dataTokens = Math.Max(256, dataChars / 6);
                        AddCategory("media", dataChars, dataTokens);
                        break;

                    default:
                        var raw = content.ToString() ?? string.Empty;
                        AddCategory("other", raw.Length, EstimateTokens(raw));
                        break;
                }
            }
        }

        var toolStats = new List<PromptToolStat>();
        var toolsChars = 0;
        var toolsTokens = 0;
        if (options?.Tools is { Count: > 0 } tools)
        {
            foreach (var tool in tools)
            {
                var (chars, tokens) = EstimateToolSize(tool);
                var group = ResolveToolGroup(tool.Name, toolGroupMap);
                toolStats.Add(new PromptToolStat(tool.Name, group, chars, tokens));
                toolsChars += chars;
                toolsTokens += tokens;
            }
        }

        var toolGroups = toolStats
            .GroupBy(t => t.Group, StringComparer.OrdinalIgnoreCase)
            .Select(g => new PromptToolGroupStat(
                g.Key,
                g.Count(),
                g.Sum(x => x.Chars),
                g.Sum(x => x.EstimatedTokens)))
            .OrderByDescending(g => g.EstimatedTokens)
            .ThenBy(g => g.Group, StringComparer.OrdinalIgnoreCase)
            .ToList();

        var heaviestTools = toolStats
            .OrderByDescending(t => t.EstimatedTokens)
            .ThenBy(t => t.Name, StringComparer.OrdinalIgnoreCase)
            .Take(5)
            .ToList();

        var orderedCategories = categories
            .Select(kv => new PromptMessageCategoryStat(kv.Key, kv.Value.Count, kv.Value.Chars, kv.Value.Tokens))
            .OrderByDescending(c => c.EstimatedTokens)
            .ThenBy(c => c.Category, StringComparer.OrdinalIgnoreCase)
            .ToList();

        var estimatedTotal = systemTokens + toolsTokens + messagesTokens;
        return new PromptBreakdown(
            CapturedAt: DateTimeOffset.UtcNow,
            FlowId: flowId,
            AgentRole: agentRole,
            ModelId: modelId ?? options?.ModelId ?? "unknown",
            ProviderName: providerName,
            SystemPromptChars: systemChars,
            SystemPromptTokens: systemTokens,
            ToolCount: toolStats.Count,
            ToolsChars: toolsChars,
            ToolsTokens: toolsTokens,
            ToolGroups: toolGroups,
            HeaviestTools: heaviestTools,
            MessageCount: messageCount,
            MessagesChars: messagesChars,
            MessagesTokens: messagesTokens,
            MessageCategories: orderedCategories,
            EstimatedTotalTokens: estimatedTotal,
            EffectiveContextLimit: effectiveContextLimit,
            ConfiguredContextLimit: configuredContextLimit,
            LearnedPrefillLimit: learnedPrefillLimit);
    }

    private static string ClassifyTextMessage(ChatRole role, string text)
    {
        if (role == ChatRole.Assistant)
        {
            return "assistant_text";
        }

        if (role == ChatRole.Tool)
        {
            return "tool_results";
        }

        if (text.StartsWith("[harness] Memory files", StringComparison.Ordinal))
        {
            return "memory";
        }

        if (text.StartsWith("[coordinator-summary]", StringComparison.Ordinal))
        {
            return "coordinator_summary";
        }

        if (text.StartsWith("[harness]", StringComparison.Ordinal))
        {
            return "harness_notes";
        }

        return "user";
    }

    private static string ResolveToolGroup(string toolName, IReadOnlyDictionary<string, string>? map)
    {
        if (map is not null && map.TryGetValue(toolName, out var mapped) && !string.IsNullOrWhiteSpace(mapped))
        {
            return mapped;
        }

        return toolName.ToLowerInvariant() switch
        {
            "bash" or "pwsh" => "shell",
            "load_skill" or "search_skills" or "save_skill" => "skills",
            "search_tools" or "activate_tools" or "deactivate_tools" or "delegate_task" => "coordinator",
            "execute_code" => "hyperlight",
            _ => "external",
        };
    }
}
