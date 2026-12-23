using System.Text;
using Freehand.Tts.Audio;

namespace Freehand.Agents.Host;

/// <summary>Один диалог для двух консольных режимов. Ответ привязан к последней показанной версии.</summary>
public sealed class WorkflowConsole(WorkflowCoordinator coordinator, ISpeechOutput? speech = null) : IAsyncDisposable
{
    private readonly Lock speechGate = new();
    private ISpeechOutput? speechOutput = speech;
    private SpeechRequest? reading;
    private string? lastSpeechText;

    private sealed class SpeechRequest(CancellationToken token)
    {
        internal CancellationTokenSource Source { get; } = CancellationTokenSource.CreateLinkedTokenSource(token);
        internal Task Stopping { get; set; } = Task.CompletedTask;
    }

    internal Task SpeechCompletion { get; private set; } = Task.CompletedTask;
    public bool IsSpeaking => !this.SpeechCompletion.IsCompleted;

    public const string Introduction =
        "Новые задачи проходят 9 этапов в Harness. Вы согласуете каждый результат.\n" +
        "/skill-builder — конструктор навыков · /tasks — задачи проекта · /speak — озвучить · /help — команды";

    public const string Help =
        "/skill-builder — конструктор навыков · /cancel — закрыть конструктор\n" +
        "/status — текущий этап и навыки · /history [номер] — история · /show <этап> — полный текст\n" +
        "/tasks — задачи проекта · /resume <id> — открыть задачу · /mail — почта агентов\n" +
        "/speak — прочитать последний вопрос или итог вслух · /silence или Ctrl+C — прервать озвучку\n" +
        "/new-task <описание> — новая задача · /edit <ключ> <новый ответ> — исправить ответ в интервью\n" +
        "/edit <ключ> — вернуться к вопросу в конструкторе\n" +
        "/approve — утвердить результат · /return [этап] <замечание> — вернуть автору\n" +
        "/allow и /deny — разрешить или отклонить только вызов инструмента\n" +
        "/include <номер> · /exclude <номер> — изменить подбор навыков\n" +
        "/pause — приостановить · /resume — продолжить · /retry — повторить · /stop — остановить";

    public static IReadOnlyList<string> Commands { get; } =
    [
        "/skill-builder", "/status", "/workflow", "/history", "/approve", "/return", "/stop",
        "/retry", "/edit", "/include", "/exclude", "/resume", "/pause", "/new-task", "/cancel",
        "/mail", "/tasks", "/show", "/allow", "/deny", "/speak", "/silence",
    ];

    public WorkflowSnapshot? Displayed { get; private set; }

    public static bool IsSpeechCommand(string input) =>
        input.Trim().Equals("/speak", StringComparison.OrdinalIgnoreCase) ||
        input.Trim().Equals("/silence", StringComparison.OrdinalIgnoreCase);

    public bool Handles(string input) =>
        coordinator.Enabled && (!input.StartsWith('/') || IsSpeechCommand(input) || WorkflowCoordinator.IsCommand(input));

    public void ResetSession(string? sessionId)
    {
        this.CancelSpeech();
        coordinator.ResetSession(sessionId);
        this.Displayed = null;
        this.lastSpeechText = null;
    }

    public void Restore(Action<string> write)
    {
        if (!coordinator.Enabled)
        {
            return;
        }

        try
        {
            this.Displayed = coordinator.Current;
            this.lastSpeechText = this.Displayed?.SpeechText;
            if (this.Displayed is { } snapshot)
            {
                write(Format(snapshot));
            }
        }
        catch (Exception ex)
        {
            write(PlainText($"Не удалось восстановить задачу. {ex.Message}"));
        }
    }

    public async Task SendAsync(string input, Action<string> write, CancellationToken cancellationToken)
    {
        var stopped = this.CancelSpeech();
        if (IsSpeechCommand(input))
        {
            if (input.Trim().Equals("/silence", StringComparison.OrdinalIgnoreCase))
                write(stopped ? "Озвучка остановлена." : "Озвучка не запущена.");
            else if (!cancellationToken.IsCancellationRequested)
                this.StartReading(write, cancellationToken);
            return;
        }

        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            var snapshot = await coordinator.HandleAsync(input, this.Displayed?.RequestId, cancellationToken);
            // При принятии отчёта активная карточка закрывается, но итог можно прослушать ещё раз.
            this.lastSpeechText = snapshot.SpeechText ??
                (snapshot.Completed && snapshot.StageNumber == 9 ? this.lastSpeechText : null);
            this.Displayed = snapshot.Completed ? null : snapshot;
            write(Format(snapshot));
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            write("Выполнение прервано. Для просмотра состояния введите /status.");
            this.Restore(write);
        }
        catch (Exception ex)
        {
            write(PlainText($"Не удалось продолжить задачу. {ex.Message}"));
        }
    }

    public bool CancelSpeech()
    {
        lock (this.speechGate)
        {
            if (this.reading is not { } current || current.Source.IsCancellationRequested) return false;
            current.Stopping = current.Source.CancelAsync();
            return true;
        }
    }

    public async ValueTask DisposeAsync()
    {
        this.CancelSpeech();
        await this.SpeechCompletion;
    }

    private void StartReading(Action<string> write, CancellationToken cancellationToken)
    {
        var text = this.lastSpeechText;
        if (string.IsNullOrWhiteSpace(text))
        {
            write("Пока нет вопроса или итога для озвучки.");
            return;
        }

        write("Озвучиваю… Можно вводить ответ. Для остановки введите /silence.");
        var current = new SpeechRequest(cancellationToken);
        var previous = this.SpeechCompletion;
        lock (this.speechGate)
        {
            this.reading = current;
            // Инициализация движка и синтез не блокируют ввод. Два проигрывателя не перекрываются.
            this.SpeechCompletion = Task.Run(async () =>
            {
                using var source = current.Source;
                try
                {
                    await previous;
                    source.Token.ThrowIfCancellationRequested();
                    var output = this.speechOutput ??= new SupertonicSpeechOutput();
                    await output.SpeakAsync(text, source.Token);
                }
                catch (OperationCanceledException) when (source.IsCancellationRequested)
                {
                }
                catch (Exception ex)
                {
                    if (!source.IsCancellationRequested)
                        write(PlainText($"Не удалось озвучить текст. {ex.Message}"));
                }
                finally
                {
                    lock (this.speechGate)
                    {
                        if (this.reading == current) this.reading = null;
                    }
                    await current.Stopping;
                }
            });
        }
    }

    public static string Format(WorkflowSnapshot snapshot)
    {
        var heading = snapshot.IsBuilder ? "Конструктор навыков" : snapshot.Stage;
        return PlainText($"[{heading} · {snapshot.Role}]\n{snapshot.Text}");
    }

    /// <summary>Разбивает полный отчёт для терминала, где область прокрутки не сохраняет предыдущие экраны.</summary>
    public static IReadOnlyList<string> Paginate(string text, int width, int rows)
    {
        var columns = Math.Max(2, width - 1);
        var pages = new List<string>();
        var lines = new List<string>();
        foreach (var source in text.ReplaceLineEndings("\n").Replace("\t", "    ").Split('\n'))
        {
            var line = source.AsSpan();
            do
            {
                var count = Math.Min(columns, line.Length);
                if (count < line.Length && char.IsHighSurrogate(line[count - 1]))
                {
                    count--;
                }

                lines.Add(line[..count].ToString());
                line = line[count..];
                if (lines.Count >= rows)
                {
                    pages.Add(string.Join('\n', lines));
                    lines.Clear();
                }
            }
            while (!line.IsEmpty);
        }

        if (lines.Count > 0)
        {
            pages.Add(string.Join('\n', lines));
        }

        return pages;
    }

    // В сообщениях встречаются непроверенные тексты, включая вывод сторонних инструментов.
    private static string PlainText(string value)
    {
        var result = new StringBuilder(value.Length);
        foreach (var c in value.ReplaceLineEndings("\n"))
        {
            if (c is '\n' or '\t' || !char.IsControl(c))
            {
                result.Append(c);
            }
        }

        return result.ToString();
    }
}
