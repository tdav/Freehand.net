using Freehand.Agents.Avalonia.Models;
using Freehand.Agents.Host;

namespace Freehand.Agents.Avalonia.ViewModels;

public sealed partial class ChatViewModel
{
    private CancellationTokenSource? workflowCancellation;
    private WorkflowCard? workflowCard;
    public event Action? PromptFocusRequested;
    public WorkflowCard? CurrentWorkflow => this.workflowCard;
    public string ReadyStatus => this.workflowCard?.Snapshot.Stage ?? "Готов";

    /// <summary>Смена чата или проекта восстанавливает показанный запрос, не вызывая модель.</summary>
    public void RestoreWorkflow()
    {
        this.StopSpeech();
        if (this.workflowCard is { } old)
        {
            old.IsActive = false;
            this.workflowCard = null;
        }

        if (this.runtime?.Settings.Workflow.Enabled == true)
        {
            try
            {
                if (this.runtime.Workflow.Current is { } snapshot)
                {
                    this.ShowWorkflow(snapshot, restoring: true);
                }
            }
            catch (Exception ex)
            {
                this.AddMessage(new ChatMessageItem(ChatMessageKind.Error, "Не удалось восстановить задачу", ex.Message, isError: true));
            }
        }
    }

    public async Task RunWorkflowAsync(string input)
    {
        if (this.runtime is not { } host || !host.Settings.Workflow.Enabled || this.IsBusy)
        {
            return;
        }

        var displayed = this.workflowCard;
        if (displayed is null && !input.StartsWith('/'))
        {
            host.UpdateCurrentSessionTitleIfDefault(input);
        }

        using var cts = new CancellationTokenSource();
        this.workflowCancellation = cts;
        this.IsBusy = true;
        this.ActivityChanged?.Invoke("Выполняю этап…");
        var answer = displayed?.SelectedAnswer is { } edited && input == $"/edit {edited.Key} {displayed.AnswerText.Trim()}"
            ? $"{edited.Question}\n{displayed.AnswerText.Trim()}"
            : displayed?.Actions.FirstOrDefault(a => a.Command == input)?.Label ?? input;
        if (displayed is not null)
        {
            displayed.IsActive = false;
        }

        try
        {
            var coordinator = host.Workflow;
            this.AddMessage(new ChatMessageItem(ChatMessageKind.User, "Вы", answer));
            var result = await coordinator.HandleAsync(input, displayed?.Snapshot.RequestId, cts.Token);
            if (ReferenceEquals(this.runtime?.Workflow, coordinator))
            {
                this.ShowWorkflow(result);
            }
        }
        catch (OperationCanceledException) when (cts.IsCancellationRequested)
        {
            this.AddMessage(new ChatMessageItem(ChatMessageKind.System, "Выполнение прервано", "Для просмотра состояния введите /status."));
            this.RestoreWorkflow();
        }
        catch (Exception ex)
        {
            this.AddMessage(new ChatMessageItem(ChatMessageKind.Error, "Не удалось продолжить задачу", ex.Message, isError: true));
            this.RestoreWorkflow();
        }
        finally
        {
            this.workflowCancellation = null;
            this.IsBusy = false;
            this.ActivityChanged?.Invoke(this.ReadyStatus);
            this.RuntimeStateChanged?.Invoke();
        }
    }

    private void ShowWorkflow(WorkflowSnapshot snapshot, bool restoring = false)
    {
        this.StopSpeech();
        var readQuestion = !restoring && snapshot.IsQuestion && this.AutoSpeakQuestions &&
            !this.Messages.Any(m => m.Workflow?.Snapshot is { IsQuestion: true } prior &&
                prior.RunId == snapshot.RunId && prior.RequestId == snapshot.RequestId);
        // Не подставляем ID нового запроса в ответ со старой кнопки. Повторную доставку
        // одного и того же вопроса, в том числе при закрытии мастера, показываем один раз.
        var previous = this.Messages.LastOrDefault(m => m.Workflow is { } card &&
            card.Snapshot.RunId == snapshot.RunId && card.Snapshot.RequestId == snapshot.RequestId &&
            card.Snapshot.Text == snapshot.Text);
        if (previous is not null)
        {
            this.Messages.Remove(previous);
        }

        var card = new WorkflowCard(snapshot, command =>
        {
            if (this.IsBusy || !ReferenceEquals(this.workflowCard?.Snapshot, snapshot))
            {
                return Task.CompletedTask;
            }

            if (command.EndsWith(' '))
            {
                this.InputText = command;
                this.CaretIndex = command.Length;
                this.PromptFocusRequested?.Invoke();
                return Task.CompletedTask;
            }

            return this.RunWorkflowAsync(command);
        });
        this.workflowCard = snapshot.Completed ? null : card;
        var title = snapshot.IsBuilder ? "Конструктор навыков" : snapshot.Stage;
        var item = new ChatMessageItem(ChatMessageKind.Workflow, title, card.Text) { Workflow = card };
        this.AddMessage(item);
        this.PromptFocusRequested?.Invoke();
        if (readQuestion) this.ToggleSpeech(item);
    }
}
