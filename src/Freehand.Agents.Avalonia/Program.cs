using System.Text;
using Avalonia;
using Freehand.Agents.Host;

namespace Freehand.Agents.Avalonia;

/// <summary>Точка входа desktop App Host Freehand на .NET 11 + Avalonia 12.</summary>
public static class Program
{
    private const string HelpText = """
        freehand-desktop — графический App Host Freehand (.NET 11 + Avalonia 12, Drawer Menu).

        Использование:
          freehand-desktop [параметры]               запустить окно приложения

        Параметры:
          -p, --prompt <текст>      начальная задача сразу после запуска
              --provider <имя>      подключение из Freehand:Providers
          -m, --model <id>          модель подключения
              --base-url <url>      свой endpoint
          -C, --workdir <каталог>   папка проекта (по умолчанию текущая)
              --session <файл.json> сериализованная сессия агента
              --timeout <сек>       таймаут команды по умолчанию (120)
              --context-window <n>  окно контекста модели
              --thinking <уровень>  рассуждения модели (off, low, medium, high, extrahigh)
              --no-mcp              запуск без подключения MCP-серверов
              --trust-project-mcp   разрешить MCP-серверы проекта без вопроса
              --no-memory           отключить MEMORY.md
              --harness             режим Microsoft.Agents.AI.Harness
              --hyperlight          включить песочницу Hyperlight (execute_code)
              --hyperlight-backend  гостевой бэкенд Hyperlight: python, js, wasm
              --hyperlight-module   путь к .wasm/.aot модулю для wasm
              --mcp-skills          удалённые MCP-скиллы (SEP-2640) в режиме --harness
              --auto-approve        автоматически одобрять инструменты в --harness
              --no-hooks            отключить хуки AGENT-HOOKS-0.1
          -h, --help                эта справка
        """;

    /// <summary>Параметры запуска, передаваемые в <see cref="App"/>.</summary>
    internal static FreehandStartupOptions StartupOptions { get; set; } = new();

    /// <summary>Точка входа приложения.</summary>
    [STAThread]
    public static int Main(string[] args)
    {
        FreehandStartupOptions parsed;
        try
        {
            parsed = FreehandStartupOptions.Parse(args);
        }
        catch (ArgumentException ex)
        {
            Console.Error.WriteLine($"freehand-desktop: {ex.Message}. Справка: freehand-desktop --help");
            return 2;
        }

        if (parsed.HelpRequested)
        {
            Console.OutputEncoding = Encoding.UTF8;
            Console.WriteLine(HelpText);
            return 0;
        }

        StartupOptions = parsed;
        FreehandLogging.InstallGlobalExceptionHandlers("freehand-desktop");
        try
        {
            var exitCode = BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
            Environment.Exit(exitCode);
            return exitCode;
        }
        catch (Exception ex)
        {
            var report = FreehandLogging.RecordStandaloneError(ex, "DesktopLifetime", "freehand-desktop");
            Console.Error.WriteLine($"freehand-desktop: критическая ошибка [{report.ErrorId}]: {report.Summary}");
            if (!string.IsNullOrWhiteSpace(report.ErrorLogPath))
            {
                Console.Error.WriteLine($"Подробный отчёт записан в: {report.ErrorLogPath}");
            }

            Environment.Exit(1);
            return 1;
        }
    }

    /// <summary>Конфигуратор Avalonia (используется runtime и тестами).</summary>
    public static AppBuilder BuildAvaloniaApp() => AppBuilder.Configure<App>()
        .UsePlatformDetect()
        .WithInterFont()
        .LogToTrace();
}
