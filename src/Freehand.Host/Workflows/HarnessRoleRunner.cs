using Freehand.Core;
using Freehand.Core.Workflows;
using Microsoft.Extensions.AI;

namespace Freehand.Agents.Host;

/// <summary>
/// Изолированный запуск роли на Harness. Ограничение параллелизма применяется только к запросу
/// модели. На время работы инструментов и обмена через Mailbox слот модели освобождается.
/// </summary>
public sealed class HarnessRoleRunner : IDisposable
{
    private readonly AgentCoordinator coordinator;
    private readonly Func<ModelSelection> selection;
    private readonly Func<ModelSelection, IChatClient> clientFactory;
    private readonly int iterations;

    public HarnessRoleRunner(FreehandSettings settings, Func<ModelSelection> selection, Func<ModelSelection, IChatClient> clientFactory)
    {
        this.selection = selection;
        this.clientFactory = clientFactory;
        var limits = settings.Coordinator.ToCoordinatorOptions();
        this.iterations = settings.Harness.MaximumIterationsPerRequest > 0
            ? Math.Min(limits.MaxSubagentTurns, settings.Harness.MaximumIterationsPerRequest)
            : limits.MaxSubagentTurns;
        this.coordinator = new AgentCoordinator(options: new AgentCoordinatorOptions
        {
            MaxConcurrentCloudRequests = limits.MaxConcurrentCloudRequests,
            MaxConcurrentLocalRequests = limits.MaxConcurrentLocalRequests,
            MaxOverflowRetries = limits.MaxOverflowRetries,
            Budget = limits.Budget,
            EnforceRoleBudget = true,
        });
    }

    /// <summary>Только счётчики. Тексты работы, ответы модели и аргументы инструментов в журнал не попадают.</summary>
    public string Diagnostic => string.Join(Environment.NewLine, this.coordinator.GetFlows().Take(8).Select(FormatFlow));

    private static string FormatFlow(LlmFlowSnapshot flow)
    {
        var state = flow.State switch
        {
            LlmFlowState.Queued => "в очереди",
            LlmFlowState.Running => "выполняется",
            LlmFlowState.Retrying => "повтор",
            LlmFlowState.Completed => "завершён",
            LlmFlowState.Cancelled => "отменён",
            _ => "ошибка",
        };
        var heading = $"{flow.AgentRole} · {flow.ModelId} · {state} · запросов {flow.RequestsCount}";
        if (flow.LastBreakdown is not { } budget) return heading;

        return heading + $" · вход ≈{budget.EstimatedTotalTokens}/{budget.EffectiveContextLimit} · окно {budget.ConfiguredContextLimit}"
            + (budget.LearnedPrefillLimit is { } learned ? $" · адаптивный предел {learned}" : "")
            + $" · токенов {flow.TotalInputTokens} вход, {flow.TotalOutputTokens} выход"
            + $" · сжатий {flow.CompactionCount} · повторов {flow.OverflowRetryCount}";
    }

    public async Task<string> RunAsync(
        string role, string instructions, string input, IReadOnlyList<AIFunction> tools,
        Func<string, bool>? validQuestion, CancellationToken ct, string? fallbackQuestion = null)
    {
        ct.ThrowIfCancellationRequested();
        if (role != "coder" && !RoleCatalog.Names.Contains(role))
        {
            throw new ArgumentException($"Неизвестная роль «{role}».", nameof(role));
        }

        ArgumentException.ThrowIfNullOrWhiteSpace(instructions);
        ArgumentException.ThrowIfNullOrWhiteSpace(input);
        var selected = this.selection();
        if (selected.ContextLimit is not > 1)
        {
            throw new InvalidOperationException($"Укажите размер окна ContextLimit для модели «{selected.Connection.Model}».");
        }

        var window = selected.ContextLimit.Value;
        var output = selected.OutputLimit ?? Math.Max(1, Math.Min(this.coordinator.Options.Budget.ReserveOutputTokens, window / 4));
        if (output <= 0 || output >= window || selected.PrefillLimit is <= 0)
        {
            throw new InvalidOperationException("Проверьте лимиты модели. Для входа и ответа нужны положительные бюджеты в пределах окна.");
        }

        // Предел входа учитывает весь резерв ответа даже на моделях, где он больше четверти окна.
        var profile = selected.ToEndpointProfile() with
        {
            OutputLimit = output,
            PrefillTokenLimit = Math.Min(selected.PrefillLimit ?? window, window - output),
        };
        using var client = this.coordinator.WrapClient(this.clientFactory(selected), () => profile,
            flowId: Guid.NewGuid().ToString("N"), agentRole: role);
        using var agent = new FreehandHarnessAgent(client, new FreehandHarnessOptions
        {
            IsolatedRole = true,
            Instructions = instructions,
            AdditionalTools = tools,
            ContextWindow = window,
            MaxOutputTokens = output,
            Reasoning = selected.Reasoning,
            Pricing = selected.Pricing,
            MaximumIterationsPerRequest = this.iterations,
        });
        var session = await agent.CreateSessionAsync(ct);
        if (validQuestion is not null)
        {
            return await HumanInputBridge.PrepareQuestionAsync(agent, session, input, validQuestion,
                cancellationToken: ct, fallbackQuestion: fallbackQuestion);
        }

        var response = await agent.RunAsync(input, session, cancellationToken: ct);
        var text = HumanInputBridge.FinalText(response);
        if (text.Length == 0)
        {
            throw new InvalidOperationException($"Роль «{role}» вернула пустой ответ.");
        }

        return text;
    }

    public void Dispose() => this.coordinator.Dispose();
}
