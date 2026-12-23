using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Agents.AI;
using Microsoft.Agents.AI.Workflows;
using Microsoft.Agents.AI.Workflows.Checkpointing;
using Microsoft.Extensions.AI;

namespace Freehand.Agents.Host;

/// <summary>
/// Один граф Microsoft Agent Framework на одно ожидание. Между обращениями нет работающего
/// агента или заблокированного потока. Решение о переходе хранит координатор в своей транзакции.
/// </summary>
public sealed class HumanInputBridge(string directory)
{
    private readonly string root = Path.GetFullPath(directory);

    /// <summary>Создаёт и сохраняет точку ожидания перед тем, как показать вопрос пользователю.</summary>
    public async Task<string> PauseAsync(
        string requestId, string prompt, CancellationToken cancellationToken = default, bool isReview = false,
        Func<string>? previousPrompt = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(requestId);
        ArgumentException.ThrowIfNullOrWhiteSpace(prompt);
        cancellationToken.ThrowIfCancellationRequested();
        var path = this.CheckpointPath(requestId);
        if (!File.Exists(path))
        {
            var store = new MafInputStore();
            var manager = CheckpointManager.CreateJson(store, JsonSerializerOptions.Default);
            var workflow = BuildWorkflow(isReview);
            await using var run = isReview
                ? await InProcessExecution.RunAsync(workflow, new StageReview(requestId, prompt), manager, cancellationToken: cancellationToken)
                : await InProcessExecution.RunAsync(workflow, new InterviewQuestion(requestId, prompt), manager, cancellationToken: cancellationToken);
            var pending = run.OutgoingEvents.OfType<RequestInfoEvent>().Single().Request;
            var text = ReadPrompt(pending, requestId, isReview);
            var latest = await manager.GetLatestCheckpointAsync(run.SessionId, cancellationToken)
                ?? throw new InvalidDataException("Граф не сохранил ожидающий запрос.");
            var point = new Snapshot(isReview, latest.SessionId, latest.CheckpointId,
                await store.RetrieveCheckpointAsync(run.SessionId, latest));

            Directory.CreateDirectory(this.root);
            var temporary = Path.Combine(this.root, $"{Guid.NewGuid():N}.tmp");
            try
            {
                await using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None,
                    bufferSize: 4096, FileOptions.Asynchronous | FileOptions.WriteThrough))
                {
                    await JsonSerializer.SerializeAsync(stream, point, cancellationToken: cancellationToken);
                }

                cancellationToken.ThrowIfCancellationRequested();
                File.Move(temporary, path);
                return text;
            }
            catch (IOException) when (File.Exists(path))
            {
                // Другой клиент успел сохранить запрос. Сверим содержимое с опубликованной версией.
            }
            finally
            {
                File.Delete(temporary);
            }
        }

        var existing = await this.RestoreAsync(requestId, cancellationToken);
        await using var resumed = existing.Run;
        if (existing.IsReview != isReview || existing.Prompt != prompt && existing.Prompt != previousPrompt?.Invoke())
        {
            throw new InvalidOperationException("Для изменённого запроса нужен новый идентификатор.");
        }

        return existing.Prompt;
    }

    /// <summary>
    /// Восстанавливает тот же RequestPort. Временные шаги после ответа не меняют исходный снимок,
    /// поэтому получение ответа можно повторить после сбоя до фиксации решения в SQLite.
    /// </summary>
    public async Task<string> ResumeAsync(
        string requestId, string answer, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(requestId);
        ArgumentException.ThrowIfNullOrWhiteSpace(answer);
        var pending = await this.RestoreAsync(requestId, cancellationToken);
        await using var run = pending.Run;
        var response = pending.IsReview
            ? pending.Request.CreateResponse(new StageDecision(answer))
            : pending.Request.CreateResponse(new InterviewAnswer(answer));
        await run.ResumeAsync([response], cancellationToken);
        return run.OutgoingEvents.OfType<WorkflowOutputEvent>().Single().Data as string
            ?? throw new InvalidDataException("Граф не вернул ответ пользователя.");
    }

    /// <summary>Повторяет только подготовку вопроса. Ожидание ответа начинается за пределами этого цикла.</summary>
    public static async Task<string> PrepareQuestionAsync(
        AIAgent agent, AgentSession session, string prompt, Func<string, bool> isValid,
        int maxIterations = 3, CancellationToken cancellationToken = default, string? fallbackQuestion = null)
    {
        ArgumentNullException.ThrowIfNull(agent);
        ArgumentNullException.ThrowIfNull(session);
        ArgumentException.ThrowIfNullOrWhiteSpace(prompt);
        ArgumentNullException.ThrowIfNull(isValid);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxIterations);
        cancellationToken.ThrowIfCancellationRequested();
#pragma warning disable MAAI001 // LoopAgent в Microsoft.Agents.AI 1.29.0 имеет экспериментальный API.
        var evaluator = new DelegateLoopEvaluator((context, _) => ValueTask.FromResult(
            isValid(FinalText(context.LastResponse))
                ? LoopEvaluation.Stop()
                : LoopEvaluation.Continue("Исправь формат. Подготовь один вопрос по исходным инструкциям, без ответа за пользователя.")));
        var loop = new LoopAgent(agent, evaluator, new LoopAgentOptions
        {
            MaxIterations = maxIterations,
            NonStreamingReturnsLastResponseOnly = true,
        });
        var response = await loop.RunAsync(prompt, session, cancellationToken: cancellationToken);
#pragma warning restore MAAI001
        var question = FinalText(response);
        if (!isValid(question))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (fallbackQuestion != null && isValid(fallbackQuestion)) return fallbackQuestion;
            throw new InvalidDataException($"Не удалось подготовить вопрос. Исчерпано попыток — {maxIterations}.");
        }

        return question;
    }

    // AgentResponse.Text объединяет промежуточные реплики перед вызовами инструментов с итоговым
    // сообщением. Потребителям документа и валидатору вопроса нужен только завершённый ответ.
    internal static string FinalText(AgentResponse response)
    {
        var last = response.Messages.LastOrDefault();
        if (last is null || last.Role != ChatRole.Assistant
            || last.Contents.Any(c => c is InputRequestContent or FunctionCallContent))
        {
            throw new InvalidOperationException("Агент не завершил ответ. Проверьте разрешённые инструменты и лимит вызовов.");
        }

        return last.Text.Trim();
    }

    private string CheckpointPath(string requestId) =>
        Path.Combine(this.root, Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(requestId))) + ".json");

    private static Workflow BuildWorkflow(bool isReview)
    {
        RequestPort port = isReview
            ? RequestPort.Create<StageReview, StageDecision>("stage-review")
            : RequestPort.Create<InterviewQuestion, InterviewAnswer>("interview-question");
        Executor output = isReview ? new Receive<StageDecision>() : new Receive<InterviewAnswer>();
        return new WorkflowBuilder(port).AddEdge(port, output).WithOutputFrom(output).Build();
    }

    private async Task<Pending> RestoreAsync(string requestId, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        await using var stream = File.OpenRead(this.CheckpointPath(requestId));
        var snapshot = await JsonSerializer.DeserializeAsync<Snapshot>(stream, cancellationToken: cancellationToken)
            ?? throw new InvalidDataException("Пустая контрольная точка запроса.");
        var info = new CheckpointInfo(snapshot.SessionId, snapshot.CheckpointId);
        var store = new MafInputStore();
        store.Items.Add((info, snapshot.Data, null));
        var manager = CheckpointManager.CreateJson(store, JsonSerializerOptions.Default);
        var run = await InProcessExecution.ResumeAsync(BuildWorkflow(snapshot.IsReview), info, manager, cancellationToken);
        try
        {
            var request = run.OutgoingEvents.OfType<RequestInfoEvent>().Single().Request;
            return new Pending(run, request, snapshot.IsReview, ReadPrompt(request, requestId, snapshot.IsReview));
        }
        catch
        {
            await run.DisposeAsync();
            throw;
        }
    }

    private static string ReadPrompt(ExternalRequest request, string requestId, bool isReview)
    {
        if (isReview && request.TryGetDataAs<StageReview>(out var review) && review.Id == requestId)
        {
            return review.Prompt;
        }

        if (!isReview && request.TryGetDataAs<InterviewQuestion>(out var question) && question.Id == requestId)
        {
            return question.Prompt;
        }

        throw new InvalidDataException("Тип или идентификатор сохранённого запроса не совпадает.");
    }

    private sealed record Snapshot(bool IsReview, string SessionId, string CheckpointId, JsonElement Data);
    private sealed record Pending(Run Run, ExternalRequest Request, bool IsReview, string Prompt);
    private sealed record InterviewQuestion(string Id, string Prompt);
    private sealed record StageReview(string Id, string Prompt);
    private abstract record Reply(string Text);
    private sealed record InterviewAnswer(string Text) : Reply(Text);
    private sealed record StageDecision(string Text) : Reply(Text);

    private sealed class Receive<T>() : Executor<T, string>("receive") where T : Reply
    {
        public override ValueTask<string> HandleAsync(T message, IWorkflowContext context, CancellationToken cancellationToken) =>
            ValueTask.FromResult(message.Text);
    }

    // Граф линейный. В файл попадает лишь последняя точка перед ожиданием ответа.
    private sealed class MafInputStore : ICheckpointStore<JsonElement>
    {
        public List<(CheckpointInfo Info, JsonElement Data, CheckpointInfo? Parent)> Items { get; } = [];

        public ValueTask<CheckpointInfo> CreateCheckpointAsync(string sessionId, JsonElement value, CheckpointInfo? parent)
        {
            var info = new CheckpointInfo(sessionId, Guid.NewGuid().ToString("N"));
            this.Items.Add((info, value.Clone(), parent));
            return ValueTask.FromResult(info);
        }

        public ValueTask<JsonElement> RetrieveCheckpointAsync(string sessionId, CheckpointInfo key) =>
            ValueTask.FromResult(this.Items.Single(i => i.Info.SessionId == sessionId && i.Info.Equals(key)).Data);

        public ValueTask<IEnumerable<CheckpointInfo>> RetrieveIndexAsync(string sessionId, CheckpointInfo? withParent) =>
            ValueTask.FromResult(this.Items
                .Where(i => i.Info.SessionId == sessionId && (withParent is null || withParent.Equals(i.Parent)))
                .Select(i => i.Info));
    }
}
