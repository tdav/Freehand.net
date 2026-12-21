using System.Diagnostics;
using System.Globalization;
using System.Text;
using Freehand.Core;
using Microsoft.Extensions.Configuration;
using Serilog;
using Serilog.Core;
using Serilog.Events;

namespace Freehand.Agents.Host;

/// <summary>Контекст выполнения в момент ошибки для детализированного отчёта Serilog.</summary>
public sealed record ErrorContext(
    string Operation,
    string? AppName = null,
    string? Mode = null,
    string? Provider = null,
    string? Model = null,
    string? BaseUrl = null,
    string? SessionId = null,
    string? SessionDirectory = null,
    string? WorkingDirectory = null,
    UsageSnapshot? Usage = null,
    IReadOnlyDictionary<string, string?>? Extra = null);

/// <summary>Сформированный и записанный в журнал ошибок отчёт, готовый для копирования и отправки.</summary>
public sealed record ErrorReport(
    string ErrorId,
    DateTimeOffset Timestamp,
    string Operation,
    string Summary,
    string FormattedText,
    string? ErrorLogPath);

/// <summary>
/// Единая настройка Serilog для всех хостов Freehand:
/// основной журнал <c>freehand-YYYYMMDD.log</c> (формат совместим с <see cref="SessionDetails"/>)
/// и выделенный журнал детализированных ошибок <c>errors-YYYYMMDD.log</c> с полными стектрейсами и контекстом.
/// </summary>
public static class FreehandLogging
{
    private const string MainOutputTemplate = "{Timestamp:yyyy-MM-dd HH:mm:ss.fff zzz} [{Level:u3}] {Message:lj}{NewLine}";
    private const string ErrorOutputTemplate = "{Timestamp:yyyy-MM-dd HH:mm:ss.fff zzz} [{Level:u3}] {Message:lj}{NewLine}{Exception}";

    private static readonly Lock GlobalGate = new();
    private static bool globalHandlersInstalled;
    private static string globalAppName = "freehand";
    private static Func<ErrorContext>? globalContextProvider;
    private static ErrorReport? lastStandaloneError;

    /// <summary>Последний отчёт об ошибке, записанный глобальным перехватчиком или до создания <see cref="FreehandRuntime"/>.</summary>
    public static ErrorReport? LastStandaloneError
    {
        get
        {
            lock (GlobalGate)
            {
                return lastStandaloneError;
            }
        }
    }

    /// <summary>Каталог журналов Serilog (<c>&lt;FREEHAND_HOME&gt;/logs</c>).</summary>
    public static string GetLogsDirectory(string? home = null) =>
        Path.Combine(home ?? FreehandPaths.Home(), "logs");

    /// <summary>Путь к сегодняшнему основному журналу <c>freehand-YYYYMMDD.log</c>.</summary>
    public static string GetCurrentMainLogPath(string? home = null, DateTime? now = null)
    {
        var stamp = (now ?? DateTime.Now).ToString("yyyyMMdd", CultureInfo.InvariantCulture);
        return Path.Combine(GetLogsDirectory(home), $"freehand-{stamp}.log");
    }

    /// <summary>Путь к сегодняшнему журналу детализированных ошибок <c>errors-YYYYMMDD.log</c>.</summary>
    public static string GetCurrentErrorLogPath(string? home = null, DateTime? now = null)
    {
        var stamp = (now ?? DateTime.Now).ToString("yyyyMMdd", CultureInfo.InvariantCulture);
        return Path.Combine(GetLogsDirectory(home), $"errors-{stamp}.log");
    }

    /// <summary>Гарантирует существование каталога логов (на Unix с правами только владельца).</summary>
    public static string EnsureLogsDirectory(string? home = null)
    {
        var directory = GetLogsDirectory(home);
        if (OperatingSystem.IsWindows())
        {
            Directory.CreateDirectory(directory);
        }
        else
        {
            Directory.CreateDirectory(
                directory,
                UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }

        return directory;
    }

    /// <summary>
    /// Создаёт основной логгер Serilog (<c>freehand-.log</c>). Если передана <paramref name="configuration"/>
    /// и не включён режим <paramref name="fileOnly"/>, читает раздел <c>Serilog</c> из настроек.
    /// </summary>
    public static Logger CreateMainLogger(
        string home,
        IConfiguration? configuration = null,
        bool fileOnly = true)
    {
        var logsDir = EnsureLogsDirectory(home);
        if (!fileOnly && configuration is not null)
        {
            return new LoggerConfiguration()
                .ReadFrom.Configuration(configuration)
                .CreateLogger();
        }

        return new LoggerConfiguration()
            .MinimumLevel.Information()
            .WriteTo.File(
                Path.Combine(logsDir, "freehand-.log"),
                rollingInterval: RollingInterval.Day,
                shared: true,
                encoding: new UTF8Encoding(false),
                outputTemplate: MainOutputTemplate)
            .CreateLogger();
    }

    /// <summary>Создаёт выделенный логгер Serilog для детализированных отчётов об ошибках (<c>errors-.log</c>).</summary>
    public static Logger CreateErrorLogger(string home)
    {
        var logsDir = EnsureLogsDirectory(home);
        return new LoggerConfiguration()
            .MinimumLevel.Warning()
            .WriteTo.File(
                Path.Combine(logsDir, "errors-.log"),
                restrictedToMinimumLevel: LogEventLevel.Warning,
                rollingInterval: RollingInterval.Day,
                shared: true,
                retainedFileCountLimit: 31,
                encoding: new UTF8Encoding(false),
                outputTemplate: ErrorOutputTemplate)
            .CreateLogger();
    }

    /// <summary>
    /// Устанавливает глобальные перехватчики необработанных исключений процесса
    /// (<see cref="AppDomain.UnhandledException"/> и <see cref="TaskScheduler.UnobservedTaskException"/>).
    /// </summary>
    public static void InstallGlobalExceptionHandlers(string appName, Func<ErrorContext>? contextProvider = null)
    {
        lock (GlobalGate)
        {
            globalAppName = appName;
            if (contextProvider is not null)
            {
                globalContextProvider = contextProvider;
            }

            if (globalHandlersInstalled)
            {
                return;
            }

            globalHandlersInstalled = true;
            AppDomain.CurrentDomain.UnhandledException += (_, args) =>
            {
                var ex = args.ExceptionObject as Exception
                    ?? new InvalidOperationException($"Необработанное не-CLR исключение: {args.ExceptionObject}");
                var extra = new Dictionary<string, string?>
                {
                    ["IsTerminating"] = args.IsTerminating.ToString(CultureInfo.InvariantCulture),
                };
                RecordStandaloneError(ex, "AppDomain.UnhandledException", appName: null, extra: extra);
            };

            TaskScheduler.UnobservedTaskException += (_, args) =>
            {
                RecordStandaloneError(args.Exception, "TaskScheduler.UnobservedTaskException");
            };
        }
    }

    /// <summary>Обновляет провайдер текущего контекста для глобальных перехватчиков (после создания runtime).</summary>
    public static void SetGlobalContextProvider(Func<ErrorContext>? contextProvider)
    {
        lock (GlobalGate)
        {
            globalContextProvider = contextProvider;
        }
    }

    /// <summary>
    /// Записывает детализированный отчёт об ошибке напрямую в <c>errors-YYYYMMDD.log</c> через временный Serilog-логгер.
    /// Используется при сбоях старта, в глобальных перехватчиках и там, где <see cref="Journal"/> ещё не создан.
    /// </summary>
    public static ErrorReport RecordStandaloneError(
        Exception exception,
        string operation,
        string? appName = null,
        string? home = null,
        IReadOnlyDictionary<string, string?>? extra = null)
    {
        string resolvedAppName;
        Func<ErrorContext>? provider;
        lock (GlobalGate)
        {
            resolvedAppName = appName ?? globalAppName;
            provider = globalContextProvider;
        }

        ErrorContext? baseContext = null;
        if (provider is not null)
        {
            try
            {
                baseContext = provider();
            }
            catch
            {
                // Сбор дополнительного контекста не должен мешать записи самой ошибки.
            }
        }

        Dictionary<string, string?>? mergedExtra = null;
        if (baseContext?.Extra is not null || extra is not null)
        {
            mergedExtra = new Dictionary<string, string?>(StringComparer.Ordinal);
            if (baseContext?.Extra is not null)
            {
                foreach (var pair in baseContext.Extra)
                {
                    mergedExtra[pair.Key] = pair.Value;
                }
            }

            if (extra is not null)
            {
                foreach (var pair in extra)
                {
                    mergedExtra[pair.Key] = pair.Value;
                }
            }
        }

        var context = baseContext is null
            ? new ErrorContext(operation, AppName: resolvedAppName, Extra: mergedExtra)
            : baseContext with
            {
                Operation = operation,
                AppName = appName ?? baseContext.AppName ?? resolvedAppName,
                Extra = mergedExtra,
            };

        var resolvedHome = home ?? FreehandPaths.Home();
        var errorLogPath = GetCurrentErrorLogPath(resolvedHome);
        try
        {
            using var errorLogger = CreateErrorLogger(resolvedHome);
            var journal = new Journal(Logger.None, string.Empty, errorLogger, errorLogPath);
            var report = journal.RecordError(exception, context, writeToMainLog: false);
            lock (GlobalGate)
            {
                lastStandaloneError = report;
            }

            return report;
        }
        catch (Exception logEx)
        {
            Debug.WriteLine($"Не удалось записать отчёт об ошибке в Serilog: {logEx}");
            var fallback = new Journal(Logger.None, string.Empty, null, errorLogPath)
                .RecordError(exception, context, writeToMainLog: false);
            lock (GlobalGate)
            {
                lastStandaloneError = fallback;
            }

            return fallback;
        }
    }
}
