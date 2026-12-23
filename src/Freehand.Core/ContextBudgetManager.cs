using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Extensions.AI;

namespace Freehand.Core;

/// <summary>Настройки управления бюджетом контекста и автоматической компактификации.</summary>
public sealed class ContextBudgetOptions
{
    /// <summary>Мягкий порог заполнения эффективного контекста, после которого сжимаются старые выводы инструментов.</summary>
    public double SoftThresholdRatio { get; init; } = 0.65;

    /// <summary>Жёсткий порог заполнения эффективного контекста, после которого выполняется компактификация истории.</summary>
    public double HardThresholdRatio { get; init; } = 0.80;

    /// <summary>Сколько последних ходов сохранять без прунинга и компактификации.</summary>
    public int KeepRecentTurns { get; init; } = 4;

    /// <summary>Максимальная длина старого вывода инструмента после прунинга (в символах).</summary>
    public int PrunedToolResultMaxChars { get; init; } = 600;

    /// <summary>Минимальный резерв токенов под ответ модели при расчёте безопасного потолка входа.</summary>
    public int ReserveOutputTokens { get; init; } = 2_048;

    /// <summary>Минимальный допустимый адаптивный лимит prefill в токенах.</summary>
    public int MinSafePrefillTokens { get; init; } = 2_048;

    /// <summary>Коэффициент запаса безопасности при адаптации лимита после <c>prefill_memory_exceeded</c>.</summary>
    public double OverflowSafetyMargin { get; init; } = 0.82;
}

/// <summary>Распознанные сведения об ошибке переполнения контекста или prefill-памяти (например, oMLX).</summary>
public sealed record ContextOverflowInfo(
    string Kind,
    long? EstimatedBytes,
    long? LimitBytes,
    int? ReportedMaxTokens,
    string Summary);

/// <summary>Результат предполётной подготовки истории сообщений перед отправкой в LLM.</summary>
public sealed record ContextPreparationResult(
    List<ChatMessage> Messages,
    bool Modified,
    bool Compacted,
    int PrunedToolResults,
    int StrippedReasoningBlocks,
    int DroppedHarnessNotes,
    string? SummaryNote);

/// <summary>
/// Менеджер бюджета контекста: рассчитывает эффективный потолок входных токенов с учётом адаптивных ограничений
/// локальных серверов (oMLX <c>prefill_memory_exceeded</c>), очищает несовместимые артефакты провайдеров,
/// сокращает старые результаты инструментов и выполняет безопасную компактификацию истории.
/// </summary>
public sealed partial class ContextBudgetManager
{
    private readonly Lock gate = new();
    private readonly ContextBudgetOptions options;
    private readonly Dictionary<string, int> learnedPrefillLimits = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Создаёт менеджер бюджета контекста с заданными порогами.</summary>
    public ContextBudgetManager(ContextBudgetOptions? options = null)
    {
        this.options = options ?? new ContextBudgetOptions();
    }

    /// <summary>Возвращает снимок всех динамически выученных потолков prefill по ключам <c>endpoint|model</c>.</summary>
    public IReadOnlyDictionary<string, int> LearnedPrefillLimits
    {
        get
        {
            lock (this.gate)
            {
                return new Dictionary<string, int>(this.learnedPrefillLimits, StringComparer.OrdinalIgnoreCase);
            }
        }
    }

    /// <summary>Возвращает выученный потолок prefill для пары endpoint+модель, если он ранее фиксировался.</summary>
    public int? GetLearnedPrefillLimit(string endpointKey, string modelId)
    {
        var key = BuildLimitKey(endpointKey, modelId);
        lock (this.gate)
        {
            return this.learnedPrefillLimits.TryGetValue(key, out var limit) ? limit : null;
        }
    }

    /// <summary>Сбрасывает выученный потолок prefill для пары endpoint+модель (например, после освобождения RAM пользователем).</summary>
    public bool ResetLearnedPrefillLimit(string endpointKey, string modelId)
    {
        var key = BuildLimitKey(endpointKey, modelId);
        lock (this.gate)
        {
            return this.learnedPrefillLimits.Remove(key);
        }
    }

    /// <summary>
    /// Рассчитывает эффективный лимит входных токенов: минимум из окна модели (за вычетом запаса на вывод),
    /// явно заданного prefill-лимита и динамически выученного потолка памяти сервера.
    /// </summary>
    public int? ResolveEffectiveLimit(
        string endpointKey,
        string modelId,
        int? configuredContextLimit,
        int? configuredPrefillLimit = null,
        int? maxOutputTokens = null)
    {
        int? effective = null;

        if (configuredContextLimit is > 0)
        {
            var reserve = maxOutputTokens is > 0
                ? Math.Min(maxOutputTokens.Value, Math.Max(this.options.ReserveOutputTokens, configuredContextLimit.Value / 4))
                : Math.Min(this.options.ReserveOutputTokens, configuredContextLimit.Value / 4);
            var available = Math.Max(this.options.MinSafePrefillTokens, configuredContextLimit.Value - reserve);
            effective = available;
        }

        if (configuredPrefillLimit is > 0)
        {
            effective = effective is { } cur ? Math.Min(cur, configuredPrefillLimit.Value) : configuredPrefillLimit.Value;
        }

        if (this.GetLearnedPrefillLimit(endpointKey, modelId) is { } learned)
        {
            effective = effective is { } cur ? Math.Min(cur, learned) : learned;
        }

        return effective;
    }

    /// <summary>
    /// Адаптирует (понижает) эффективный потолок входных токенов для указанной модели после ошибки
    /// <c>prefill_memory_exceeded</c> или <c>context_length_exceeded</c>.
    /// </summary>
    public int RecordOverflowAndAdaptLimit(
        string endpointKey,
        string modelId,
        int currentEstimatedTokens,
        long? lastActualInputTokens,
        ContextOverflowInfo overflow)
    {
        var baseline = Math.Max(currentEstimatedTokens, (int)Math.Min(int.MaxValue, lastActualInputTokens ?? 0));
        if (baseline <= 0)
        {
            baseline = 16_000;
        }

        int computed;
        if (overflow.ReportedMaxTokens is > 0)
        {
            computed = (int)Math.Floor(overflow.ReportedMaxTokens.Value * this.options.OverflowSafetyMargin);
        }
        else if (overflow.EstimatedBytes is > 0 && overflow.LimitBytes is > 0)
        {
            var ratio = Math.Clamp((double)overflow.LimitBytes.Value / overflow.EstimatedBytes.Value, 0.35, 0.95);
            computed = (int)Math.Floor(baseline * ratio * this.options.OverflowSafetyMargin);
        }
        else
        {
            computed = (int)Math.Floor(baseline * 0.72);
        }

        var nextLimit = Math.Max(this.options.MinSafePrefillTokens, computed);
        var key = BuildLimitKey(endpointKey, modelId);

        lock (this.gate)
        {
            if (this.learnedPrefillLimits.TryGetValue(key, out var previous))
            {
                // Гарантируем монотонное снижение при повторном переполнении, чтобы не зациклиться на том же размере.
                var stepped = Math.Max(this.options.MinSafePrefillTokens, (int)Math.Floor(previous * 0.80));
                nextLimit = Math.Min(nextLimit, stepped);
            }

            this.learnedPrefillLimits[key] = nextLimit;
        }

        return nextLimit;
    }

    /// <summary>
    /// Проверяет цепочку исключений на ошибки переполнения prefill-памяти (oMLX) или окна контекста LLM
    /// и извлекает числовые параметры (<c>estimated_bytes</c>, <c>limit_bytes</c>, лимит токенов), если они присутствуют.
    /// </summary>
    public static ContextOverflowInfo? TryParseOverflow(Exception exception, string? rawResponseBody = null)
    {
        var sb = new StringBuilder();
        for (var cur = exception; cur is not null; cur = cur.InnerException)
        {
            if (!string.IsNullOrWhiteSpace(cur.Message))
            {
                sb.AppendLine(cur.Message);
            }
        }

        if (!string.IsNullOrWhiteSpace(rawResponseBody))
        {
            sb.AppendLine(rawResponseBody);
        }

        var combined = sb.ToString();
        if (string.IsNullOrWhiteSpace(combined))
        {
            return null;
        }

        var isPrefillGuard = combined.Contains("prefill_memory_exceeded", StringComparison.OrdinalIgnoreCase)
            || combined.Contains("prefill memory guard", StringComparison.OrdinalIgnoreCase);
        var isContextExceeded = isPrefillGuard
            || combined.Contains("context_length_exceeded", StringComparison.OrdinalIgnoreCase)
            || combined.Contains("maximum context length", StringComparison.OrdinalIgnoreCase)
            || combined.Contains("prompt is too long", StringComparison.OrdinalIgnoreCase)
            || combined.Contains("too many tokens", StringComparison.OrdinalIgnoreCase)
            || combined.Contains("exceeds the context window", StringComparison.OrdinalIgnoreCase)
            || combined.Contains("kv cache", StringComparison.OrdinalIgnoreCase);

        if (!isContextExceeded)
        {
            return null;
        }

        long? estimatedBytes = TryMatchInt64(EstimatedBytesPattern(), combined);
        long? limitBytes = TryMatchInt64(LimitBytesPattern(), combined);

        if (estimatedBytes is null || limitBytes is null)
        {
            var gbMatch = OmlxGbPattern().Match(combined);
            if (gbMatch.Success
                && double.TryParse(gbMatch.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var estGb)
                && double.TryParse(gbMatch.Groups[2].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var limGb)
                && estGb > 0 && limGb > 0)
            {
                estimatedBytes = (long)(estGb * 1_073_741_824d);
                limitBytes = (long)(limGb * 1_073_741_824d);
            }
        }

        int? reportedMaxTokens = null;
        var maxTokMatch = MaxContextTokensPattern().Match(combined);
        if (maxTokMatch.Success && int.TryParse(maxTokMatch.Groups[1].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var maxTok))
        {
            reportedMaxTokens = maxTok;
        }

        var kind = isPrefillGuard ? "prefill_memory_exceeded" : "context_length_exceeded";
        var summary = isPrefillGuard && estimatedBytes is > 0 && limitBytes is > 0
            ? string.Create(
                CultureInfo.InvariantCulture,
                $"oMLX prefill memory guard: требуется {estimatedBytes.Value / 1_073_741_824d:0.00} ГБ при лимите {limitBytes.Value / 1_073_741_824d:0.00} ГБ")
            : kind;

        return new ContextOverflowInfo(kind, estimatedBytes, limitBytes, reportedMaxTokens, summary);
    }

    /// <summary>
    /// Выполняет предполётную подготовку сообщений:
    /// 1) очистка несовместимых блоков рассуждений (<c>ProtectedData</c>) и дублирующих заметок <c>[harness] turn ...</c>;
    /// 2) прунинг старых объёмных выводов инструментов при достижении мягкого порога;
    /// 3) структурная компактификация ранних ходов при достижении жёсткого порога или принудительном вызове.
    /// </summary>
    public ContextPreparationResult PrepareMessages(
        IReadOnlyList<ChatMessage> sourceMessages,
        string? targetProviderType,
        int nonMessageTokens,
        int? effectiveContextLimit,
        bool forceCompact = false)
    {
        if (sourceMessages.Count == 0)
        {
            return new ContextPreparationResult([], false, false, 0, 0, 0, null);
        }

        var isAnthropic = string.Equals(targetProviderType, "Anthropic", StringComparison.OrdinalIgnoreCase);
        var modified = false;
        var strippedReasoning = 0;
        var droppedHarnessNotes = 0;

        // Находим индекс последнего служебного счётчика [harness] turn ..., чтобы убрать устаревшие дубликаты.
        var lastHarnessTurnIndex = -1;
        for (var i = sourceMessages.Count - 1; i >= 0; i--)
        {
            if (IsHarnessTurnNote(sourceMessages[i]))
            {
                lastHarnessTurnIndex = i;
                break;
            }
        }

        // Шаг 1: санитация истории (чужие ProtectedData, старые thinking-блоки, устаревшие счётчики).
        var sanitized = new List<ChatMessage>(sourceMessages.Count);
        for (var i = 0; i < sourceMessages.Count; i++)
        {
            var msg = sourceMessages[i];
            if (IsHarnessTurnNote(msg) && i != lastHarnessTurnIndex)
            {
                droppedHarnessNotes++;
                modified = true;
                continue;
            }

            if (msg.Role == ChatRole.Assistant && msg.Contents.Count > 0)
            {
                var isRecentAssistant = i >= sourceMessages.Count - 2;
                var hasReasoningToStrip = false;
                foreach (var c in msg.Contents)
                {
                    if (c is TextReasoningContent reasoning)
                    {
                        var hasProtectedForOtherProvider = !isAnthropic && !string.IsNullOrEmpty(reasoning.ProtectedData);
                        var isOldReasoning = !isRecentAssistant;
                        if (hasProtectedForOtherProvider || isOldReasoning)
                        {
                            hasReasoningToStrip = true;
                            break;
                        }
                    }
                }

                if (hasReasoningToStrip)
                {
                    var keptContents = new List<AIContent>(msg.Contents.Count);
                    foreach (var c in msg.Contents)
                    {
                        if (c is TextReasoningContent reasoning)
                        {
                            var hasProtectedForOtherProvider = !isAnthropic && !string.IsNullOrEmpty(reasoning.ProtectedData);
                            var isOldReasoning = !isRecentAssistant;
                            if (hasProtectedForOtherProvider || isOldReasoning)
                            {
                                strippedReasoning++;
                                modified = true;
                                continue;
                            }
                        }

                        keptContents.Add(c);
                    }

                    // Если после вырезания рассуждений сообщение опустело, заменяем коротким маркером, чтобы не нарушать чередование ролей.
                    if (keptContents.Count == 0)
                    {
                        keptContents.Add(new TextContent("[reasoning omitted]"));
                    }

                    sanitized.Add(CloneWithContents(msg, keptContents));
                    continue;
                }
            }

            sanitized.Add(msg);
        }

        var currentTokens = nonMessageTokens + EstimateMessagesTokens(sanitized);
        var softLimit = effectiveContextLimit is > 0
            ? (int)Math.Floor(effectiveContextLimit.Value * this.options.SoftThresholdRatio)
            : (int?)null;
        var hardLimit = effectiveContextLimit is > 0
            ? (int)Math.Floor(effectiveContextLimit.Value * this.options.HardThresholdRatio)
            : (int?)null;

        var prunedToolResults = 0;
        var working = sanitized;

        // Шаг 2: прунинг старых объёмных результатов инструментов при превышении мягкого порога или принудительном сжатии.
        if (forceCompact || (softLimit is { } soft && currentTokens > soft))
        {
            var safeTailStart = FindSafeTailStartIndex(working, this.options.KeepRecentTurns);
            if (safeTailStart > 0)
            {
                var pruned = new List<ChatMessage>(working.Count);
                for (var i = 0; i < working.Count; i++)
                {
                    var msg = working[i];
                    if (i < safeTailStart && msg.Role == ChatRole.Tool && msg.Contents.Count > 0)
                    {
                        var changedTool = false;
                        var newContents = new List<AIContent>(msg.Contents.Count);
                        foreach (var c in msg.Contents)
                        {
                            if (c is FunctionResultContent fnRes)
                            {
                                var rawText = ExtractToolResultText(fnRes);
                                if (rawText.Length > this.options.PrunedToolResultMaxChars)
                                {
                                    var compactText = CompactToolOutput(rawText, this.options.PrunedToolResultMaxChars);
                                    newContents.Add(new FunctionResultContent(fnRes.CallId, compactText));
                                    changedTool = true;
                                    prunedToolResults++;
                                    modified = true;
                                    continue;
                                }
                            }

                            newContents.Add(c);
                        }

                        pruned.Add(changedTool ? CloneWithContents(msg, newContents) : msg);
                    }
                    else
                    {
                        pruned.Add(msg);
                    }
                }

                working = pruned;
                currentTokens = nonMessageTokens + EstimateMessagesTokens(working);
            }
        }

        // Шаг 3: структурная компактификация ранних ходов при превышении жёсткого порога или forceCompact.
        var compacted = false;
        string? summaryNote = null;
        if (forceCompact || (hardLimit is { } hard && currentTokens > hard))
        {
            var keepTurns = forceCompact ? Math.Max(1, Math.Min(2, this.options.KeepRecentTurns)) : this.options.KeepRecentTurns;
            var compactedList = this.BuildCompactedHistory(working, keepTurns, forceCompact, out var foldedCount);
            if (foldedCount > 0)
            {
                working = compactedList;
                compacted = true;
                modified = true;
                var afterTokens = nonMessageTokens + EstimateMessagesTokens(working);
                summaryNote = string.Create(
                    CultureInfo.InvariantCulture,
                    $"компактифицировано {foldedCount} старых сообщ.: ≈{currentTokens:N0} -> ≈{afterTokens:N0} ток.");
            }
        }

        return new ContextPreparationResult(
            Messages: working,
            Modified: modified,
            Compacted: compacted,
            PrunedToolResults: prunedToolResults,
            StrippedReasoningBlocks: strippedReasoning,
            DroppedHarnessNotes: droppedHarnessNotes,
            SummaryNote: summaryNote);
    }

    private List<ChatMessage> BuildCompactedHistory(
        IReadOnlyList<ChatMessage> messages,
        int keepRecentTurns,
        bool aggressive,
        out int foldedCount)
    {
        foldedCount = 0;
        if (messages.Count <= 3)
        {
            return [.. messages];
        }

        var startIndex = 0;
        ChatMessage? memoryMessage = null;
        if (IsMemoryMessage(messages[0]))
        {
            memoryMessage = aggressive ? TruncateMemoryMessage(messages[0], 3_000) : messages[0];
            startIndex = 1;
        }

        var tailStart = FindSafeTailStartIndex(messages, keepRecentTurns);
        if (tailStart <= startIndex)
        {
            // Пробуем оставить хотя бы последнее пользовательское сообщение / последний ход, если история очень длинная.
            tailStart = FindSafeTailStartIndex(messages, keepRecentTurns: 1);
            if (tailStart <= startIndex)
            {
                return [.. messages];
            }
        }

        var oldSlice = new List<ChatMessage>(tailStart - startIndex);
        for (var i = startIndex; i < tailStart; i++)
        {
            oldSlice.Add(messages[i]);
        }

        if (oldSlice.Count == 0)
        {
            return [.. messages];
        }

        foldedCount = oldSlice.Count;
        var summaryText = BuildStructuralSummary(oldSlice, maxChars: aggressive ? 1_800 : 3_200);

        var result = new List<ChatMessage>(messages.Count - foldedCount + 2);
        if (memoryMessage is not null)
        {
            result.Add(memoryMessage);
        }

        result.Add(new ChatMessage(ChatRole.User, summaryText));
        for (var i = tailStart; i < messages.Count; i++)
        {
            result.Add(messages[i]);
        }

        return result;
    }

    /// <summary>
    /// Находит безопасный индекс начала свежего хвоста (не разрывая пару <c>Assistant(FunctionCall)</c> → <c>Tool(FunctionResult)</c>).
    /// </summary>
    private static int FindSafeTailStartIndex(IReadOnlyList<ChatMessage> messages, int keepRecentTurns)
    {
        var turnsSeen = 0;
        var candidate = messages.Count;

        for (var i = messages.Count - 1; i >= 0; i--)
        {
            var msg = messages[i];
            if (msg.Role == ChatRole.User && !IsHarnessTurnNote(msg) && !IsMemoryMessage(msg))
            {
                turnsSeen++;
                candidate = i;
                if (turnsSeen >= keepRecentTurns)
                {
                    break;
                }
            }
        }

        if (candidate >= messages.Count)
        {
            candidate = Math.Max(0, messages.Count - 2);
            // В длинной цепочке одной роли исходное задание уже вынесено из истории.
            // Сохраняем целиком последнюю группу ответов вместе с их вызовами.
            while (candidate > 0 && messages[candidate].Role == ChatRole.Tool)
            {
                candidate--;
            }
        }

        // Нельзя начинать хвост с Tool-ответа (у него нет парного FunctionCall перед ним): сдвигаемся вперёд или назад.
        while (candidate < messages.Count && messages[candidate].Role == ChatRole.Tool)
        {
            candidate++;
        }

        // Также не начинаем с Assistant, если перед ним был User-запрос (лучше захватить или пропустить до следующего User).
        if (candidate > 0 && candidate < messages.Count && messages[candidate].Role == ChatRole.Assistant)
        {
            // Проверяем, не разрываем ли tool-цепочку, если предыдущее сообщение было user.
            if (messages[candidate - 1].Role == ChatRole.User && !IsMemoryMessage(messages[candidate - 1]))
            {
                candidate--;
            }
        }

        return Math.Clamp(candidate, 0, messages.Count);
    }

    private static string BuildStructuralSummary(IReadOnlyList<ChatMessage> oldMessages, int maxChars)
    {
        var sb = new StringBuilder();
        sb.AppendLine(string.Create(
            CultureInfo.InvariantCulture,
            $"[coordinator-summary] Earlier conversation ({oldMessages.Count} messages) was compacted to stay within context/memory budget:"));

        foreach (var msg in oldMessages)
        {
            if (sb.Length >= maxChars)
            {
                sb.AppendLine("…[earlier items truncated]");
                break;
            }

            if (msg.Role == ChatRole.User)
            {
                var text = (msg.Text ?? string.Empty).ReplaceLineEndings(" ").Trim();
                if (text.Length == 0 || text.StartsWith("[harness]", StringComparison.Ordinal))
                {
                    continue;
                }

                if (text.StartsWith("[coordinator-summary]", StringComparison.Ordinal))
                {
                    // Сохраняем суть предыдущей сводки, не раздувая рекурсивно.
                    var compactPrev = text.Length > 450 ? text[..450] + "…" : text;
                    sb.Append("- Previous summary: ").AppendLine(compactPrev);
                    continue;
                }

                sb.Append("- User: ").AppendLine(text.Length > 260 ? text[..260] + "…" : text);
            }
            else if (msg.Role == ChatRole.Assistant)
            {
                var textParts = msg.Contents.OfType<TextContent>().Select(t => t.Text).Where(t => !string.IsNullOrWhiteSpace(t)).ToList();
                var calls = msg.Contents.OfType<FunctionCallContent>().Select(c => c.Name).ToList();
                if (textParts.Count > 0)
                {
                    var joined = string.Join(" ", textParts).ReplaceLineEndings(" ").Trim();
                    sb.Append("- Assistant: ").AppendLine(joined.Length > 240 ? joined[..240] + "…" : joined);
                }

                if (calls.Count > 0)
                {
                    sb.Append("- Tools called: ").AppendLine(string.Join(", ", calls));
                }
            }
            else if (msg.Role == ChatRole.Tool)
            {
                foreach (var res in msg.Contents.OfType<FunctionResultContent>())
                {
                    var txt = ExtractToolResultText(res).ReplaceLineEndings(" ").Trim();
                    if (txt.Length == 0)
                    {
                        continue;
                    }

                    var snippet = txt.Length > 140 ? txt[..140] + "…" : txt;
                    sb.Append("  - Tool result: ").AppendLine(snippet);
                }
            }
        }

        return sb.ToString().TrimEnd();
    }

    private static ChatMessage TruncateMemoryMessage(ChatMessage memoryMsg, int maxChars)
    {
        var text = memoryMsg.Text ?? string.Empty;
        if (text.Length <= maxChars)
        {
            return memoryMsg;
        }

        var trimmed = text[..maxChars] + $"\n…[memory truncated by coordinator: {text.Length - maxChars} chars omitted]";
        return new ChatMessage(ChatRole.User, trimmed);
    }

    private static string CompactToolOutput(string text, int maxChars)
    {
        var head = Math.Max(120, maxChars / 2);
        var tail = Math.Max(80, maxChars - head);
        if (head + tail >= text.Length)
        {
            return text;
        }

        var omitted = text.Length - head - tail;
        return $"{text[..head]}\n…[pruned {omitted} chars of earlier tool output to save context]…\n{text[^tail..]}";
    }

    private static string ExtractToolResultText(FunctionResultContent result) => result.Result switch
    {
        null => string.Empty,
        string s => s,
        JsonElement je when je.ValueKind == JsonValueKind.String => je.GetString() ?? string.Empty,
        JsonElement je => je.GetRawText(),
        _ => JsonSerializer.Serialize(result.Result, AIJsonUtilities.DefaultOptions),
    };

    private static int EstimateMessagesTokens(IReadOnlyList<ChatMessage> messages)
    {
        var breakdown = PromptProfiler.Analyze(messages, options: null);
        return breakdown.MessagesTokens;
    }

    private static bool IsMemoryMessage(ChatMessage msg) =>
        msg.Role == ChatRole.User
        && (msg.Text?.StartsWith("[harness] Memory files", StringComparison.Ordinal) ?? false);

    private static bool IsHarnessTurnNote(ChatMessage msg) =>
        msg.Role == ChatRole.User
        && (msg.Text?.StartsWith("[harness] turn ", StringComparison.Ordinal) ?? false);

    private static ChatMessage CloneWithContents(ChatMessage source, IList<AIContent> contents) =>
        new(source.Role, contents)
        {
            AuthorName = source.AuthorName,
            CreatedAt = source.CreatedAt,
            MessageId = source.MessageId,
        };

    private static string BuildLimitKey(string endpointKey, string modelId) =>
        $"{endpointKey.Trim().ToLowerInvariant()}|{modelId.Trim().ToLowerInvariant()}";

    private static long? TryMatchInt64(Regex regex, string input)
    {
        var match = regex.Match(input);
        return match.Success && long.TryParse(match.Groups[1].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var val)
            ? val
            : null;
    }

    [GeneratedRegex(@"""estimated_bytes""\s*:\s*(\d+)", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    private static partial Regex EstimatedBytesPattern();

    [GeneratedRegex(@"""limit_bytes""\s*:\s*(\d+)", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    private static partial Regex LimitBytesPattern();

    [GeneratedRegex(@"~?(\d+(?:\.\d+)?)\s*GB\s+peak.*?limit\s+is\s+(\d+(?:\.\d+)?)\s*GB", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase | RegexOptions.Singleline)]
    private static partial Regex OmlxGbPattern();

    [GeneratedRegex(@"(?:maximum context length is|max_context_length|context window of)\s+(\d+)", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    private static partial Regex MaxContextTokensPattern();
}
