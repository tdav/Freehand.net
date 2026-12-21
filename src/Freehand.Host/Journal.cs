using System.ClientModel;
using System.Globalization;
using System.Net;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Anthropic.Exceptions;
using Freehand.Core;
using Serilog;
using Serilog.Events;

namespace Freehand.Agents.Host;

/// <summary>
/// Журнал работы поверх Serilog. Всё, что в него идёт, сначала очищается от ключей API и секретов.
/// Основной лог (<c>freehand-.log</c>) хранит компактную ленту событий, а опциональный <c>errorLog</c>
/// (<c>errors-.log</c>) — полные диагностические отчёты по ошибкам (стектрейс, цепочка причин, HTTP-детали, контекст).
/// </summary>
public sealed partial class Journal
{
    private const int MaxBodyPreviewChars = 4_000;

    private static readonly string[] SafeResponseHeaders =
    [
        "x-request-id",
        "openai-request-id",
        "request-id",
        "cf-ray",
        "content-type",
        "retry-after",
        "x-ratelimit-limit-requests",
        "x-ratelimit-remaining-requests",
        "x-ratelimit-limit-tokens",
        "x-ratelimit-remaining-tokens",
    ];

    private readonly ILogger log;
    private readonly ILogger? errorLog;
    private readonly Lock secretGate = new();
    private readonly List<string> secrets = [];
    private ErrorReport? lastErrorReport;

    /// <summary>Создаёт журнал с исходным ключом API для маскирования и опциональным логгером детальных ошибок.</summary>
    public Journal(ILogger log, string apiKey, ILogger? errorLog = null, string? errorLogPath = null)
    {
        this.log = log;
        this.errorLog = errorLog;
        this.ErrorLogPath = errorLogPath;
        this.AddSecret(apiKey);
    }

    /// <summary>Путь к сегодняшнему файлу детализированного журнала ошибок (<c>errors-YYYYMMDD.log</c>), если настроен.</summary>
    public string? ErrorLogPath { get; }

    /// <summary>Последний записанный детализированный отчёт об ошибке.</summary>
    public ErrorReport? LastErrorReport
    {
        get
        {
            lock (this.secretGate)
            {
                return this.lastErrorReport;
            }
        }
    }

    /// <summary>Пишет ли журнал обычную активность (уровень Information), в том числе текст модели.</summary>
    public bool ShowsInformation => this.log.IsEnabled(LogEventLevel.Information);

    /// <summary>Добавляет ключ API в список секретов, вырезаемых из всех сообщений журнала.</summary>
    public void AddSecret(string? secret)
    {
        // Значения короче 8 символов не вырезаются — это заглушки локальных серверов, а не ключи,
        // и замена «local» или «x» испортила бы весь текст.
        if (secret is { Length: >= 8 })
        {
            lock (this.secretGate)
            {
                if (!this.secrets.Contains(secret, StringComparer.Ordinal))
                {
                    this.secrets.Add(secret);
                }
            }
        }
    }

    /// <summary>Заменяет известные ключи на <c>***</c> — то же, что делает <see cref="Write(LogEventLevel, string)"/>.</summary>
    public string Mask(string text)
    {
        var sanitized = text;
        lock (this.secretGate)
        {
            foreach (var secret in this.secrets)
            {
                sanitized = sanitized.Replace(secret, "***", StringComparison.Ordinal);
            }
        }

        return sanitized;
    }

    /// <summary>Пишет строку, заменяя известные ключи на <c>***</c>.</summary>
    public void Write(LogEventLevel level, string text) => this.log.Write(level, "{Text:l}", this.Mask(text));

    /// <summary>Пишет событие ядра.</summary>
    public void Write(AgentEvent e) => this.Write(LogEventLevel.Information, e switch
    {
        ModelThinkingEvent thinking => $"[thinking]\n{thinking.Text}",
        ModelTextEvent text => text.Text,
        CommandStartedEvent started => $"$ {started.Command.ReplaceLineEndings(" ↵ ")}   # {started.Description}",
        CommandFinishedEvent { Result: { } result } => string.Create(
            CultureInfo.InvariantCulture,
            $"  [exit {result.ExitCode}, {result.Duration.TotalSeconds:0.0}s{(result.TimedOut ? ", таймаут" : "")}]"),
        CommandFinishedEvent refused => $"  {refused.ModelText}",
        ToolStartedEvent started => $"⚙ {started.ToolName}" + (started.ArgumentsSummary is { } a ? $" {a}" : string.Empty),
        ToolFinishedEvent finished => string.Create(
            CultureInfo.InvariantCulture,
            $"  [{(finished.IsError ? "ошибка" : "ok")}, {finished.Duration.TotalSeconds:0.0}s]"),
        ContextEditedEvent edited => $"[контекст изменён: {edited.MessagesBefore} -> {edited.MessagesAfter} сообщений]",
        MeterEvent meter => meter.Line,
        _ => e.GetType().Name,
    });

    /// <summary>Пишет сбой задачи в основной журнал (компактно) и в журнал ошибок (полностью, если подключён).</summary>
    public void Error(Exception exception) => _ = this.RecordError(exception);

    /// <summary>
    /// Формирует и записывает детализированный отчёт об ошибке (ErrorId, контекст модели/сессии/токенов,
    /// HTTP-статус и тело ответа, полную цепочку исключений и стектрейсы с маскированием секретов).
    /// </summary>
    public ErrorReport RecordError(Exception exception, ErrorContext? context = null, bool writeToMainLog = true)
    {
        var now = DateTimeOffset.Now;
        var errorId = $"ERR-{now:yyyyMMdd-HHmmss}-{Convert.ToHexString(RandomNumberGenerator.GetBytes(2))}";
        var cause = exception is AggregateException { InnerException: { } inner } ? inner : exception;
        var status = cause switch
        {
            ClientResultException openAI => openAI.Status,
            AnthropicApiException anthropic => (int)anthropic.StatusCode,
            HttpRequestException http when http.StatusCode is { } code => (int)code,
            _ => 0,
        };
        var isAuthError = status is (int)HttpStatusCode.Unauthorized or (int)HttpStatusCode.Forbidden;

        // Ответ сервера на неверный ключ повторяет часть ключа (начало и конец), поэтому его текст не выводится.
        var summary = isAuthError
            ? $"ошибка авторизации (HTTP {status}): провайдер отклонил запрос — проверьте ApiKey и доступ к модели."
            : this.SanitizeForErrorReport(cause.Message);

        if (writeToMainLog)
        {
            this.Write(
                LogEventLevel.Error,
                isAuthError
                    ? $"freehand-agents: ошибка авторизации (HTTP {status}): провайдер отклонил запрос — проверьте ApiKey и доступ к модели."
                    : $"freehand-agents: ошибка: {cause.Message}");
        }

        var operation = string.IsNullOrWhiteSpace(context?.Operation) ? "Unhandled" : context.Operation;
        var sb = new StringBuilder(2048);
        sb.AppendLine($"=== ERROR REPORT [{errorId}] ===");
        sb.AppendLine($"Timestamp: {now:yyyy-MM-dd HH:mm:ss.fff zzz} (UTC: {now.UtcDateTime:yyyy-MM-dd HH:mm:ss.fff}Z)");
        sb.AppendLine($"Operation: {operation}");
        if (!string.IsNullOrWhiteSpace(context?.AppName))
        {
            sb.AppendLine($"App: {context.AppName}");
        }

        sb.AppendLine($"Runtime: {RuntimeInformation.FrameworkDescription} | OS: {RuntimeInformation.OSDescription} ({RuntimeInformation.ProcessArchitecture})");
        sb.AppendLine($"Process: PID={Environment.ProcessId}, ThreadId={Environment.CurrentManagedThreadId}");

        if (context is not null)
        {
            if (!string.IsNullOrWhiteSpace(context.Mode))
            {
                sb.AppendLine($"Mode: {context.Mode}");
            }

            if (!string.IsNullOrWhiteSpace(context.Provider) || !string.IsNullOrWhiteSpace(context.Model))
            {
                sb.AppendLine($"Model: provider={context.Provider ?? "-"}, model={context.Model ?? "-"}");
            }

            if (!string.IsNullOrWhiteSpace(context.BaseUrl))
            {
                sb.AppendLine($"Endpoint: {SanitizeEndpoint(context.BaseUrl)}");
            }

            if (!string.IsNullOrWhiteSpace(context.WorkingDirectory))
            {
                sb.AppendLine($"WorkingDirectory: {context.WorkingDirectory}");
            }

            if (!string.IsNullOrWhiteSpace(context.SessionId) || !string.IsNullOrWhiteSpace(context.SessionDirectory))
            {
                sb.AppendLine($"Session: id={context.SessionId ?? "-"}, dir={context.SessionDirectory ?? "-"}");
                if (!string.IsNullOrWhiteSpace(context.SessionDirectory))
                {
                    var contextFile = Path.Combine(context.SessionDirectory, "context.json");
                    if (File.Exists(contextFile))
                    {
                        try
                        {
                            var info = new FileInfo(contextFile);
                            var msgCount = TryCountContextMessages(contextFile);
                            sb.AppendLine(
                                $"ContextFile: {contextFile} ({info.Length.ToString("N0", CultureInfo.InvariantCulture)} bytes"
                                + (msgCount is { } count ? $", {count} messages)" : ")"));
                        }
                        catch
                        {
                            sb.AppendLine($"ContextFile: {contextFile}");
                        }
                    }
                }
            }

            if (context.Usage is { } u)
            {
                var window = u.ContextWindow is { } w
                    ? string.Create(CultureInfo.InvariantCulture, $" / {w:N0}")
                    : string.Empty;
                sb.AppendLine(string.Create(
                    CultureInfo.InvariantCulture,
                    $"Usage: turn={u.Turn}, context={u.ContextTokens:N0}{window}, "
                    + $"total_in={u.InputTokens:N0} (cached={u.CachedTokens:N0}), total_out={u.OutputTokens:N0}, "
                    + $"elapsed={u.Elapsed.TotalSeconds:0.0}s"));
            }

            if (context.Extra is { Count: > 0 })
            {
                foreach (var pair in context.Extra)
                {
                    if (!string.IsNullOrWhiteSpace(pair.Value))
                    {
                        sb.AppendLine($"Extra.{pair.Key}: {this.SanitizeForErrorReport(pair.Value)}");
                    }
                }
            }
        }

        if (status > 0)
        {
            sb.AppendLine($"HttpStatus: {status}");
        }

        if (cause is ClientResultException clientEx)
        {
            var raw = clientEx.GetRawResponse();
            if (raw is not null)
            {
                if (!string.IsNullOrWhiteSpace(raw.ReasonPhrase))
                {
                    sb.AppendLine($"HttpReasonPhrase: {raw.ReasonPhrase}");
                }

                foreach (var header in SafeResponseHeaders)
                {
                    if (raw.Headers.TryGetValue(header, out var headerValue) && !string.IsNullOrWhiteSpace(headerValue))
                    {
                        sb.AppendLine($"ResponseHeader.{header}: {this.SanitizeForErrorReport(headerValue)}");
                    }
                }

                if (isAuthError)
                {
                    sb.AppendLine("ResponseBody: [скрыто для HTTP 401/403 во избежание утечки фрагментов ключа]");
                }
                else
                {
                    try
                    {
                        var body = raw.Content.ToString();
                        if (!string.IsNullOrWhiteSpace(body))
                        {
                            sb.AppendLine("ResponseBody:");
                            sb.AppendLine(Truncate(this.SanitizeForErrorReport(body), MaxBodyPreviewChars));
                        }
                    }
                    catch
                    {
                        // Сырой поток ответа может быть недоступен или уже прочитан.
                    }
                }
            }
        }
        else if (cause is AnthropicApiException anthropicEx)
        {
            if (!string.IsNullOrWhiteSpace(anthropicEx.RequestID))
            {
                sb.AppendLine($"Anthropic.RequestID: {anthropicEx.RequestID}");
            }

            if (!string.IsNullOrWhiteSpace(anthropicEx.WorkspaceID))
            {
                sb.AppendLine($"Anthropic.WorkspaceID: {anthropicEx.WorkspaceID}");
            }

            if (cause is AnthropicServiceException serviceEx)
            {
                if (!string.IsNullOrWhiteSpace(serviceEx.Type))
                {
                    sb.AppendLine($"Anthropic.Type: {serviceEx.Type}");
                }

                if (!string.IsNullOrWhiteSpace(serviceEx.ErrorCode))
                {
                    sb.AppendLine($"Anthropic.ErrorCode: {serviceEx.ErrorCode}");
                }

                if (isAuthError)
                {
                    sb.AppendLine("ResponseBody: [скрыто для HTTP 401/403 во избежание утечки фрагментов ключа]");
                }
                else if (serviceEx.Body.ValueKind is not JsonValueKind.Undefined and not JsonValueKind.Null)
                {
                    sb.AppendLine("ResponseBody:");
                    sb.AppendLine(Truncate(this.SanitizeForErrorReport(serviceEx.Body.GetRawText()), MaxBodyPreviewChars));
                }
            }
        }
        else if (cause is HttpRequestException httpEx)
        {
            sb.AppendLine($"HttpRequestError: {httpEx.HttpRequestError}");
        }

        sb.AppendLine("ExceptionChain:");
        var chain = FlattenExceptions(exception);
        for (var i = 0; i < chain.Count; i++)
        {
            var item = chain[i];
            var itemStatus = item switch
            {
                ClientResultException c => c.Status,
                AnthropicApiException a => (int)a.StatusCode,
                _ => 0,
            };
            var itemIsAuth = itemStatus is (int)HttpStatusCode.Unauthorized or (int)HttpStatusCode.Forbidden;
            var message = itemIsAuth
                ? $"[скрыто для HTTP {itemStatus}]"
                : this.SanitizeForErrorReport(item.Message);
            sb.AppendLine($"  [{i}] {item.GetType().FullName} (HResult=0x{item.HResult:X8}, Source={item.Source ?? "-"})");
            sb.AppendLine($"      Message: {message}");
            if (!string.IsNullOrWhiteSpace(item.StackTrace))
            {
                sb.AppendLine("      StackTrace:");
                foreach (var frame in this.SanitizeForErrorReport(item.StackTrace).Split('\n'))
                {
                    sb.AppendLine($"        {frame.TrimEnd('\r')}");
                }
            }
        }

        if (!string.IsNullOrWhiteSpace(this.ErrorLogPath))
        {
            sb.AppendLine($"ErrorLogFile: {this.ErrorLogPath}");
        }

        sb.Append("=== END ERROR REPORT ===");
        var formatted = sb.ToString();

        this.errorLog?.Write(
            LogEventLevel.Error,
            "{ErrorReport:l}",
            formatted);

        var report = new ErrorReport(errorId, now, operation, summary, formatted, this.ErrorLogPath);
        lock (this.secretGate)
        {
            this.lastErrorReport = report;
        }

        return report;
    }

    private string SanitizeForErrorReport(string text)
    {
        var masked = this.Mask(text);
        return SecretPattern().Replace(masked, "$1***");
    }

    private static List<Exception> FlattenExceptions(Exception root)
    {
        var list = new List<Exception>();
        var queue = new Queue<Exception>();
        var visited = new HashSet<Exception>(ReferenceEqualityComparer.Instance);
        queue.Enqueue(root);
        while (queue.Count > 0 && list.Count < 16)
        {
            var current = queue.Dequeue();
            if (!visited.Add(current))
            {
                continue;
            }

            list.Add(current);
            if (current is AggregateException aggregate)
            {
                foreach (var inner in aggregate.InnerExceptions)
                {
                    queue.Enqueue(inner);
                }
            }
            else if (current.InnerException is not null)
            {
                queue.Enqueue(current.InnerException);
            }
        }

        return list;
    }

    private static string SanitizeEndpoint(string url)
    {
        if (Uri.TryCreate(url, UriKind.Absolute, out var uri))
        {
            var builder = new UriBuilder(uri)
            {
                UserName = string.Empty,
                Password = string.Empty,
                Query = string.Empty,
                Fragment = string.Empty,
            };
            return builder.Uri.ToString();
        }

        return url;
    }

    private static int? TryCountContextMessages(string contextFile)
    {
        try
        {
            var raw = File.ReadAllBytes(contextFile);
            var root = JsonNode.Parse(raw);
            var items = root is JsonArray array ? array : root?["items"] as JsonArray;
            return items?.Count;
        }
        catch
        {
            return null;
        }
    }

    private static string Truncate(string text, int maxChars) =>
        text.Length <= maxChars ? text : text[..maxChars] + $"\n…[усечено {text.Length - maxChars} символов]";

    [GeneratedRegex(
        @"(?i)(\b(?:authorization\s*[:=]\s*bearer\s+|bearer\s+|x-api-key\s*[:=]\s*|api[_-]?key\s*[:=]\s*|token\s*[:=]\s*))(?:""([^""]+)""|'([^']+)'|([^\s,;""'{}]+))",
        RegexOptions.CultureInvariant)]
    private static partial Regex SecretPattern();
}
