using System.ComponentModel;
using Freehand.Core;
using Microsoft.Extensions.AI;
using Xunit;

namespace Freehand.Tests;

/// <summary>Модульные тесты профилировщика промптов <see cref="PromptProfiler"/> и компактного индекса скиллов.</summary>
public sealed class PromptProfilerTests
{
    [Fact]
    public void Analyze_ComputesBreakdownAcrossSystemToolsAndMessageCategories()
    {
        var messages = new List<ChatMessage>
        {
            new(ChatRole.System, "You are a coding agent with strict context budget."),
            new(ChatRole.User, "[harness] Memory files, loaded at the start of this session.\nGlobal memory."),
            new(ChatRole.User, "Реализуй игру Тетрис на HTML и покрой тестами."),
            new(ChatRole.Assistant, [
                new TextReasoningContent("Внутренние рассуждения") { ProtectedData = new string('A', 600) },
                new TextContent("Проверяю окружение."),
                new FunctionCallContent("call_1", "bash", new Dictionary<string, object?> { ["command"] = "node --version" }),
            ]),
            new(ChatRole.Tool, [new FunctionResultContent("call_1", "v22.0.0\n[exit 0, 0.1s]")]),
            new(ChatRole.User, "[harness] turn 1 | context 4,000 / 90,000 tokens"),
        };

        var heavyTool = AIFunctionFactory.Create(
            ([Description("Very detailed scraping schema parameter with long instructions and examples.")] string url,
             [Description("Optional extraction prompt with detailed markdown formatting rules.")] string? prompt = null) => url,
            name: "firecrawl_scrape",
            description: new string('D', 500));

        var shellTool = AIFunctionFactory.Create((string command) => command, name: "bash", description: "Run bash command.");
        var options = new ChatOptions
        {
            ModelId = "Qwen4-35B-A3B",
            Tools = [shellTool, heavyTool],
        };

        var toolMap = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["firecrawl_scrape"] = "mcp:firecrawl",
        };

        var breakdown = PromptProfiler.Analyze(
            messages,
            options,
            flowId: "main",
            agentRole: "primary",
            modelId: "Qwen4-35B-A3B",
            providerName: "local-ai",
            toolGroupMap: toolMap,
            effectiveContextLimit: 24_000,
            configuredContextLimit: 90_000,
            learnedPrefillLimit: 24_000);

        Assert.True(breakdown.SystemPromptTokens > 0);
        Assert.Equal(2, breakdown.ToolCount);
        Assert.True(breakdown.ToolsTokens > 100);
        Assert.Equal("firecrawl_scrape", breakdown.HeaviestTools[0].Name);
        Assert.Contains(breakdown.ToolGroups, g => g.Group == "mcp:firecrawl" && g.ToolCount == 1);
        Assert.Contains(breakdown.ToolGroups, g => g.Group == "shell" && g.ToolCount == 1);

        Assert.Equal(5, breakdown.MessageCount);
        Assert.Contains(breakdown.MessageCategories, c => c.Category == "memory");
        Assert.Contains(breakdown.MessageCategories, c => c.Category == "user");
        Assert.Contains(breakdown.MessageCategories, c => c.Category == "reasoning" && c.Chars >= 600);
        Assert.Contains(breakdown.MessageCategories, c => c.Category == "tool_calls");
        Assert.Contains(breakdown.MessageCategories, c => c.Category == "tool_results");
        Assert.Contains(breakdown.MessageCategories, c => c.Category == "harness_notes");

        Assert.Equal(breakdown.SystemPromptTokens + breakdown.ToolsTokens + breakdown.MessagesTokens, breakdown.EstimatedTotalTokens);
        Assert.NotNull(breakdown.UsagePercent);

        var oneLine = breakdown.FormatOneLine();
        Assert.Contains("flow=main", oneLine);
        Assert.Contains("tools=", oneLine);
        Assert.Contains("[prefill-cap=24,000]", oneLine);

        var detailed = breakdown.FormatDetailedReport();
        Assert.Contains("mcp:firecrawl", detailed);
        Assert.Contains("firecrawl_scrape", detailed);
        Assert.Contains("reasoning", detailed);

        var json = breakdown.ToJsonObject();
        Assert.Equal(breakdown.EstimatedTotalTokens, json["estimated_total_tokens"]?.GetValue<int>());
        Assert.Equal(2, json["tools"]?["count"]?.GetValue<int>());
    }

    [Fact]
    public async Task Skills_SwitchesToCompactIndexWhenManySkills_AndTruncatesHugeSearchDescriptions()
    {
        var skills = new List<SkillDefinition>();
        for (var i = 1; i <= 31; i++)
        {
            var desc = i == 1
                ? "HTML prototype generator " + new string('X', 1_200)
                : $"Skill #{i} description " + new string('a', 200);
            skills.Add(new SkillDefinition(
                Name: $"skill-{i:D2}",
                Description: desc,
                FilePath: $@"C:\tmp\skill-{i:D2}\SKILL.md",
                Directory: $@"C:\tmp\skill-{i:D2}",
                Category: i % 2 == 0 ? "ux" : "dev"));
        }

        var registry = new SkillRegistry(skills);

        var compactSection = registry.BuildSystemPromptSection(maxInlineSkills: 12);
        var verboseSection = registry.BuildSystemPromptSection(maxInlineSkills: 50);

        Assert.NotNull(compactSection);
        Assert.NotNull(verboseSection);
        Assert.True(compactSection.Length * 4 < verboseSection.Length, "Компактный индекс 31 скилла должен быть минимум в 4 раза короче полного.");
        Assert.Contains("skill-01", compactSection);
        Assert.Contains("skill-31", compactSection);
        Assert.Contains("[dev]", compactSection);
        Assert.Contains("[ux]", compactSection);

        var searchTool = registry.CreateSearchTool();
        var searchResult = (await searchTool.InvokeAsync(
            new AIFunctionArguments(new Dictionary<string, object?> { ["query"] = "HTML" }),
            TestContext.Current.CancellationToken))?.ToString() ?? string.Empty;
        Assert.Contains("skill-01", searchResult);
        Assert.True(searchResult.Length < 400, "Длинное описание в search_skills должно усекаться, чтобы не раздувать контекст.");
    }
}
