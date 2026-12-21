using System.ClientModel;
using System.ClientModel.Primitives;
using Freehand.Agents.Host;
using Freehand.Core;
using Serilog;
using Serilog.Core;
using Serilog.Events;
using Xunit;

namespace Freehand.Tests;

/// <summary>Приёмник Serilog в память.</summary>
internal sealed class MemorySink : ILogEventSink
{
    public List<LogEvent> Events { get; } = [];

    public void Emit(LogEvent logEvent) => this.Events.Add(logEvent);
}

/// <summary>Журнал: все события ядра записываются, ключ API — никогда.</summary>
public sealed class JournalTests
{
    private const string Key = "sk-ant-api03-SECRETSECRETSECRET";

    [Fact]
    public void Write_AllCoreEvents_NeverContainsApiKey()
    {
        var sink = new MemorySink();
        using var log = new LoggerConfiguration().WriteTo.Sink(sink).CreateLogger();
        var journal = new Journal(log, Key);

        journal.Write(new ModelTextEvent($"ключ {Key} найден"));
        journal.Write(new CommandStartedEvent($"curl -H 'x-api-key: {Key}'\nexit", $"с ключом {Key}", 120));
        journal.Write(new CommandFinishedEvent("true", new ShellResult(Key, 3, false, TimeSpan.FromSeconds(1.5)), Key));
        journal.Write(new CommandFinishedEvent("?", null, $"отказ: {Key}"));
        journal.Write(new ContextEditedEvent(5, 2));
        journal.Write(new MeterEvent("[turn 1]"));
        journal.Error(new InvalidOperationException($"сбой с {Key}"));
        journal.Error(new AggregateException(new IOException($"сеть {Key}")));

        var lines = sink.Events.Select(e => e.RenderMessage()).ToList();
        Assert.Equal(8, lines.Count);
        Assert.DoesNotContain(lines, l => l.Contains("SECRET"));
        Assert.Equal("ключ *** найден", lines[0]);
        Assert.Equal("$ curl -H 'x-api-key: ***' ↵ exit   # с ключом ***", lines[1]);
        Assert.Equal("  [exit 3, 1.5s]", lines[2]);
        Assert.Equal("  отказ: ***", lines[3]);
        Assert.Equal("[контекст изменён: 5 -> 2 сообщений]", lines[4]);
        Assert.Equal("[turn 1]", lines[5]);
        Assert.Equal("freehand-agents: ошибка: сеть ***", lines[7]);
    }

    [Fact]
    public void RecordError_WritesDetailedReportToErrorLog_WithStackTraceContextAndSecretMasking()
    {
        var mainSink = new MemorySink();
        var errorSink = new MemorySink();
        using var mainLog = new LoggerConfiguration().WriteTo.Sink(mainSink).CreateLogger();
        using var errorLog = new LoggerConfiguration().WriteTo.Sink(errorSink).CreateLogger();

        var sessionDir = Directory.CreateTempSubdirectory("freehand-journal-test-").FullName;
        try
        {
            File.WriteAllText(Path.Combine(sessionDir, "context.json"), """{"items":[{"role":"user"},{"role":"assistant"}]}""");
            var journal = new Journal(mainLog, Key, errorLog, Path.Combine(sessionDir, "errors-20261221.log"));

            Exception thrown;
            try
            {
                throw new InvalidOperationException(
                    $"outer with {Key} and Bearer topsecret-bearer-token",
                    new IOException($"inner fail with api_key=MY_INLINE_SECRET_999"));
            }
            catch (Exception ex)
            {
                thrown = ex;
            }

            var context = new ErrorContext(
                Operation: "ExecuteTask",
                AppName: "freehand-desktop",
                Mode: "Freehand",
                Provider: "local-ai (OpenAI)",
                Model: "qwen4-35b",
                BaseUrl: "http://user:pass@localhost:38000/v1?api_key=leak",
                SessionId: "20261221-150000-abcd",
                SessionDirectory: sessionDir,
                WorkingDirectory: sessionDir,
                Usage: new UsageSnapshot(3, 12_345, 65_536, 30_000, 10_000, 1_500, null, TimeSpan.FromSeconds(42.5)),
                Extra: new Dictionary<string, string?> { ["Note"] = $"token={Key}" });

            var report = journal.RecordError(thrown, context);

            Assert.StartsWith("ERR-", report.ErrorId);
            Assert.Same(report, journal.LastErrorReport);
            Assert.Single(mainSink.Events);
            Assert.Single(errorSink.Events);

            var detailed = errorSink.Events[0].RenderMessage();
            Assert.Contains($"=== ERROR REPORT [{report.ErrorId}] ===", detailed);
            Assert.Contains("Operation: ExecuteTask", detailed);
            Assert.Contains("Model: provider=local-ai (OpenAI), model=qwen4-35b", detailed);
            Assert.Contains("Endpoint: http://localhost:38000/v1", detailed);
            Assert.Contains("2 messages)", detailed);
            Assert.Contains("Usage: turn=3, context=12,345 / 65,536", detailed);
            Assert.Contains("System.InvalidOperationException", detailed);
            Assert.Contains("System.IO.IOException", detailed);
            Assert.Contains("StackTrace:", detailed);
            Assert.Contains(nameof(RecordError_WritesDetailedReportToErrorLog_WithStackTraceContextAndSecretMasking), detailed);

            Assert.DoesNotContain("SECRET", detailed);
            Assert.DoesNotContain("topsecret-bearer-token", detailed);
            Assert.DoesNotContain("MY_INLINE_SECRET_999", detailed);
            Assert.DoesNotContain("user:pass", detailed);
            Assert.DoesNotContain("api_key=leak", detailed);
        }
        finally
        {
            Directory.Delete(sessionDir, recursive: true);
        }
    }

    [Fact]
    public void RecordError_ClientResultException_CapturesHttpDetailsAndHidesAuthBody()
    {
        var mainSink = new MemorySink();
        var errorSink = new MemorySink();
        using var mainLog = new LoggerConfiguration().WriteTo.Sink(mainSink).CreateLogger();
        using var errorLog = new LoggerConfiguration().WriteTo.Sink(errorSink).CreateLogger();
        var journal = new Journal(mainLog, Key, errorLog);

        var badRequestResponse = new FakePipelineResponse(
            400,
            "Bad Request",
            $$$"""{"error":{"type":"invalid_request_error","code":"prefill_memory_exceeded","message":"limit exceeded {{{Key}}}"}}""",
            new Dictionary<string, string> { ["x-request-id"] = "req-omlx-42" });
        var badRequestEx = new ClientResultException("HTTP 400 (prefill_memory_exceeded)", badRequestResponse);

        var badReport = journal.RecordError(badRequestEx, new ErrorContext("ExecuteTask"));
        Assert.Contains("HttpStatus: 400", badReport.FormattedText);
        Assert.Contains("HttpReasonPhrase: Bad Request", badReport.FormattedText);
        Assert.Contains("ResponseHeader.x-request-id: req-omlx-42", badReport.FormattedText);
        Assert.Contains("prefill_memory_exceeded", badReport.FormattedText);
        Assert.DoesNotContain("SECRET", badReport.FormattedText);

        var authResponse = new FakePipelineResponse(
            401,
            "Unauthorized",
            """{"error":{"message":"Incorrect API key provided: sk-ant-1234****5678"}}""",
            new Dictionary<string, string>());
        var authEx = new ClientResultException("HTTP 401 (sk-ant-1234****5678)", authResponse);

        var authReport = journal.RecordError(authEx, new ErrorContext("ExecuteTask"));
        Assert.Contains("HttpStatus: 401", authReport.FormattedText);
        Assert.Contains("скрыто для HTTP 401/403", authReport.FormattedText);
        Assert.DoesNotContain("sk-ant-1234", authReport.FormattedText);
    }

    [Fact]
    public void FreehandLogging_CreateErrorLogger_WritesDailyErrorsFile()
    {
        var tempHome = Directory.CreateTempSubdirectory("freehand-log-file-").FullName;
        try
        {
            var errorLogPath = FreehandLogging.GetCurrentErrorLogPath(tempHome);
            using (var errorLogger = FreehandLogging.CreateErrorLogger(tempHome))
            {
                var journal = new Journal(Logger.None, Key, errorLogger, errorLogPath);
                var report = journal.RecordError(
                    new InvalidOperationException("prefill_memory_exceeded"),
                    new ErrorContext("ExecuteTask", AppName: "freehand-desktop"),
                    writeToMainLog: false);
                Assert.Equal(errorLogPath, report.ErrorLogPath);
            }

            Assert.True(File.Exists(errorLogPath));
            var content = File.ReadAllText(errorLogPath);
            Assert.Contains("=== ERROR REPORT [ERR-", content);
            Assert.Contains("prefill_memory_exceeded", content);
            Assert.Contains("Operation: ExecuteTask", content);
        }
        finally
        {
            try
            {
                Directory.Delete(tempHome, recursive: true);
            }
            catch
            {
            }
        }
    }

    private sealed class FakePipelineResponse(
        int status,
        string reasonPhrase,
        string body,
        IReadOnlyDictionary<string, string> headers) : PipelineResponse
    {
        private readonly BinaryData content = BinaryData.FromString(body);
        private readonly PipelineResponseHeaders responseHeaders = new FakePipelineResponseHeaders(headers);

        public override int Status => status;

        public override string ReasonPhrase => reasonPhrase;

        protected override PipelineResponseHeaders HeadersCore => this.responseHeaders;

        public override Stream? ContentStream { get; set; }

        public override BinaryData Content => this.content;

        public override BinaryData BufferContent(CancellationToken cancellationToken = default) => this.content;

        public override ValueTask<BinaryData> BufferContentAsync(CancellationToken cancellationToken = default) =>
            ValueTask.FromResult(this.content);

        public override void Dispose()
        {
        }
    }

    private sealed class FakePipelineResponseHeaders(IReadOnlyDictionary<string, string> headers) : PipelineResponseHeaders
    {
        public override bool TryGetValue(string name, out string? value)
        {
            foreach (var pair in headers)
            {
                if (pair.Key.Equals(name, StringComparison.OrdinalIgnoreCase))
                {
                    value = pair.Value;
                    return true;
                }
            }

            value = null;
            return false;
        }

        public override bool TryGetValues(string name, out IEnumerable<string>? values)
        {
            if (this.TryGetValue(name, out var single) && single is not null)
            {
                values = [single];
                return true;
            }

            values = null;
            return false;
        }

        public override IEnumerator<KeyValuePair<string, string>> GetEnumerator() => headers.GetEnumerator();
    }
}
