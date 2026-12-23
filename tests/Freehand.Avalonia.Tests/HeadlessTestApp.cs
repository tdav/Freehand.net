using System.Runtime.CompilerServices;
using System.Text.Json;
using Avalonia;
using Avalonia.Headless;
using Freehand.Agents.Avalonia;
using Freehand.Tts.Audio;
using Microsoft.Extensions.AI;

[assembly: AvaloniaTestApplication(typeof(Freehand.Avalonia.Tests.HeadlessTestAppBuilder))]

namespace Freehand.Avalonia.Tests;

/// <summary>Конфигуратор Avalonia Headless + Skia + InterFont для функциональных и визуальных UI-тестов.</summary>
public sealed class HeadlessTestAppBuilder
{
    /// <summary>Создаёт <see cref="AppBuilder"/> с реальным Skia-рендерингом в Headless-режиме.</summary>
    public static AppBuilder BuildAvaloniaApp() => AppBuilder.Configure<App>()
        .UseSkia()
        .WithInterFont()
        .UseHeadless(new AvaloniaHeadlessPlatformOptions
        {
            UseHeadlessDrawing = false,
        });
}

/// <summary>Изолированная временная среда для тестов Avalonia App Host (настройки, скиллы, память, логи и сессия).</summary>
internal sealed class TestWorkspace : IDisposable
{
    private readonly string? previousHome = Environment.GetEnvironmentVariable("FREEHAND_HOME");

    public TestWorkspace(bool workflowEnabled = false)
    {
        this.Root = Directory.CreateTempSubdirectory("freehand-ui-suite-").FullName;
        this.Home = Path.Combine(this.Root, "home");
        this.Workdir = Path.Combine(this.Root, "work");
        this.ConfigDir = Path.Combine(this.Root, "cfg");
        this.AltWorkdir = Path.Combine(this.Root, "work-alt");
        Directory.CreateDirectory(this.Home);
        Directory.CreateDirectory(this.Workdir);
        Directory.CreateDirectory(this.ConfigDir);
        Directory.CreateDirectory(this.AltWorkdir);
        Environment.SetEnvironmentVariable("FREEHAND_HOME", this.Home);

        // Конфигурация с двумя подключениями и тремя моделями.
        File.WriteAllText(Path.Combine(this.ConfigDir, "appsettings.json"), $$"""
            {
              "Freehand": {
                "Provider": "local-ai",
                "Model": "qwen-a",
                "Providers": {
                  "local-ai": {
                    "Type": "OpenAI",
                    "Name": "Local AI",
                    "BaseUrl": "http://localhost:38000/v1",
                    "Models": [
                      {
                        "Id": "qwen-a",
                        "Name": "Qwen A",
                        "ContextLimit": 32768,
                        "OutputLimit": 4096,
                        "InputPricePerMillion": 1.0,
                        "OutputPricePerMillion": 2.0
                      },
                      {
                        "Id": "qwen-b",
                        "Name": "Qwen B",
                        "ContextLimit": 131072,
                        "OutputLimit": 8192
                      }
                    ]
                  },
                  "cloud-ai": {
                    "Type": "Anthropic",
                    "Name": "Cloud Anthropic",
                    "ApiKey": "test-cloud-key-12345",
                    "Models": [
                      {
                        "Id": "claude-sonnet-5-5",
                        "Name": "Claude Sonnet 5.5",
                        "ContextLimit": 200000,
                        "OutputLimit": 16000
                      }
                    ]
                  }
                },
                "Hooks": { "Enabled": false },
                "Workflow": { "Enabled": {{(workflowEnabled ? "true" : "false")}} },
                "Voice": { "Enabled": false }
              }
            }
            """);

        // Тестовый скилл проекта.
        var skillDir = Path.Combine(this.Workdir, ".freehand", "skills", "code-audit");
        Directory.CreateDirectory(skillDir);
        File.WriteAllText(Path.Combine(skillDir, "SKILL.md"), """
            ---
            name: code-audit
            description: Быстрый аудит качества кода и архитектуры проекта
            category: quality
            tags: [audit, review]
            ---
            # Инструкция аудита
            Проверь структуру проекта, предупреждения компилятора и покрытие тестами.
            """);

        // Файлы двухуровневой памяти.
        File.WriteAllText(Path.Combine(this.Home, "MEMORY.md"), "# Global Memory\nПредпочитать строгий C# без префикса _.");
        Directory.CreateDirectory(Path.Combine(this.Workdir, ".freehand"));
        File.WriteAllText(Path.Combine(this.Workdir, ".freehand", "MEMORY.md"), "# Project Memory\nДизайн-система: Swiss Blue.");

        // Прошлая сессия + журнал для проверки раздела «Сессии».
        var oldSessionDir = Path.Combine(this.Home, "sessions", "20261219-101500-abc123");
        Directory.CreateDirectory(oldSessionDir);
        File.WriteAllText(Path.Combine(oldSessionDir, "context.json"), """
            {
              "items": [
                { "role": "user", "contents": [ { "$type": "text", "text": "Проверь сборку проекта" } ] },
                { "role": "assistant", "contents": [ { "$type": "text", "text": "Сборка успешна, ошибок нет." } ] }
              ]
            }
            """);
        var logsDir = Path.Combine(this.Home, "logs");
        Directory.CreateDirectory(logsDir);
        File.WriteAllText(Path.Combine(logsDir, "freehand-20261219.log"), """
            2026-12-19 10:15:01.000 +05:00 [INF] freehand-desktop: режим Freehand, подключение local-ai (OpenAI), модель qwen-a, лимит контекста 32768
            2026-12-19 10:15:02.000 +05:00 [INF] $ dotnet build   # сборка
            2026-12-19 10:15:04.000 +05:00 [INF]   [exit 0, 2.0s]
            2026-12-19 10:15:05.000 +05:00 [INF] [harness] turn 1 | context 1,250 / 32,768 tokens | total in 1,250 (cached 200) out 180 | 0.1 min elapsed
            """);
    }

    public string Root { get; }
    public string Home { get; }
    public string Workdir { get; }
    public string AltWorkdir { get; }
    public string ConfigDir { get; }

    public void Dispose()
    {
        Environment.SetEnvironmentVariable("FREEHAND_HOME", this.previousHome);
        try
        {
            Directory.Delete(this.Root, recursive: true);
        }
        catch
        {
            // На Windows дескриптор лога Serilog может закрываться с короткой задержкой.
        }
    }
}

internal sealed class TestSpeechOutput : ISpeechOutput
{
    public List<(string Text, CancellationToken Token)> Calls { get; } = [];
    public bool Fail { get; set; }
    public bool CompleteImmediately { get; set; }

    public Task SpeakAsync(string text, CancellationToken cancellationToken)
    {
        this.Calls.Add((text, cancellationToken));
        if (this.Fail) throw new InvalidOperationException("Устройство недоступно.");
        return this.CompleteImmediately ? Task.CompletedTask : Task.Delay(Timeout.Infinite, cancellationToken);
    }
}

/// <summary>Сценарный подставной <see cref="IChatClient"/> для тестов без сети и ключей.</summary>
internal sealed class ScriptedChatClient : IChatClient
{
    private readonly Queue<Func<IReadOnlyList<ChatMessage>, ChatResponse>> queue = new();
    private readonly string fallbackReply;

    public ScriptedChatClient(string fallbackReply = "Ответ подставной модели.")
    {
        this.fallbackReply = fallbackReply;
    }

    public List<IReadOnlyList<ChatMessage>> Requests { get; } = [];

    public void Enqueue(Func<IReadOnlyList<ChatMessage>, ChatResponse> handler) => this.queue.Enqueue(handler);

    public void EnqueueReply(string text, string? thinking = null, long input = 200, long cached = 50, long output = 40)
    {
        this.queue.Enqueue(_ =>
        {
            var contents = new List<AIContent>();
            if (!string.IsNullOrWhiteSpace(thinking))
            {
                contents.Add(new TextReasoningContent(thinking));
            }

            contents.Add(new TextContent(text));
            return new ChatResponse(new ChatMessage(ChatRole.Assistant, contents))
            {
                Usage = new UsageDetails
                {
                    InputTokenCount = input,
                    CachedInputTokenCount = cached,
                    OutputTokenCount = output,
                },
                FinishReason = ChatFinishReason.Stop,
            };
        });
    }

    public void EnqueueToolCall(string toolName, Dictionary<string, object?> args, string? preamble = null)
    {
        this.queue.Enqueue(_ =>
        {
            var contents = new List<AIContent>();
            if (!string.IsNullOrWhiteSpace(preamble))
            {
                contents.Add(new TextContent(preamble));
            }

            var jsonArgs = args.ToDictionary(
                p => p.Key,
                p => (object?)JsonSerializer.SerializeToElement(p.Value));
            contents.Add(new FunctionCallContent(Guid.NewGuid().ToString("N"), toolName, jsonArgs));
            return new ChatResponse(new ChatMessage(ChatRole.Assistant, contents))
            {
                Usage = new UsageDetails { InputTokenCount = 300, CachedInputTokenCount = 100, OutputTokenCount = 45 },
                FinishReason = ChatFinishReason.ToolCalls,
            };
        });
    }

    public Task<ChatResponse> GetResponseAsync(
        IEnumerable<ChatMessage> messages,
        ChatOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        var list = messages.ToList();
        this.Requests.Add(list);
        if (this.queue.Count > 0)
        {
            return Task.FromResult(this.queue.Dequeue()(list));
        }

        return Task.FromResult(new ChatResponse(new ChatMessage(ChatRole.Assistant, this.fallbackReply))
        {
            Usage = new UsageDetails { InputTokenCount = 150, CachedInputTokenCount = 20, OutputTokenCount = 35 },
            FinishReason = ChatFinishReason.Stop,
        });
    }

    public async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(
        IEnumerable<ChatMessage> messages,
        ChatOptions? options = null,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        var response = await this.GetResponseAsync(messages, options, cancellationToken);
        foreach (var msg in response.Messages)
        {
            yield return new ChatResponseUpdate(msg.Role, msg.Contents);
        }
    }

    public object? GetService(Type serviceType, object? serviceKey = null) => null;

    public void Dispose()
    {
    }
}
