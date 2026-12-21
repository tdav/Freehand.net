using System.ComponentModel;
using Freehand.Core;
using Microsoft.Extensions.AI;
using Xunit;

namespace Freehand.Tests;

/// <summary>Модульные тесты динамического каталога MCP-инструментов <see cref="DynamicToolCatalog"/>.</summary>
public sealed class DynamicToolCatalogTests
{
    [Fact]
    public void SmallCatalog_ExposesToolsDirectly()
    {
        var tools = Enumerable.Range(1, 3)
            .Select(i => AIFunctionFactory.Create((string q) => q, name: $"mcp_tool_{i}", description: "Short description"))
            .ToList();
        var map = tools.ToDictionary(t => t.Name, _ => "demo-server");

        var catalog = new DynamicToolCatalog(tools, map);

        Assert.False(catalog.IsOnDemandMode);
        Assert.Null(catalog.BuildSystemPromptSection());
        var exposed = catalog.GetExposedTools();
        Assert.Equal(3, exposed.Count);
        Assert.Equal(0, catalog.GetSnapshot().SavedTokens);
    }

    [Fact]
    public async Task LargeCatalog_FiftyMcpTools_UsesOnDemandMode_SavesTokens_AndSupportsActivateDeactivateLru()
    {
        var tools = new List<AIFunction>();
        var serverMap = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        for (var i = 1; i <= 50; i++)
        {
            var server = i <= 40 ? "firecrawl" : "mcp-search";
            var name = $"{server.Replace('-', '_')}_action_{i:D2}";
            var fn = AIFunctionFactory.Create(
                ([Description("Primary query or URL payload with extended instructions for the remote MCP server.")] string input,
                 [Description("Optional extraction schema or formatting rules as JSON string.")] string? format = null,
                 [Description("Maximum items or characters to return from the remote endpoint.")] int limit = 20) => $"{name}:{input}",
                name: name,
                description: $"Remote MCP action #{i} on {server} for scraping, crawling, extraction, and structured web indexing. " + new string('x', 180));
            tools.Add(fn);
            serverMap[name] = server;
        }

        var catalog = new DynamicToolCatalog(
            tools,
            serverMap,
            new DynamicToolCatalogOptions
            {
                DirectExposeMaxTools = 8,
                DirectExposeMaxTokens = 3_000,
                MaxActiveExternalTools = 3,
            });

        Assert.True(catalog.IsOnDemandMode);
        var exposedInitial = catalog.GetExposedTools();
        Assert.Equal(3, exposedInitial.Count);
        Assert.Contains(exposedInitial, t => t.Name == DynamicToolCatalog.SearchToolsName);
        Assert.Contains(exposedInitial, t => t.Name == DynamicToolCatalog.ActivateToolsName);
        Assert.Contains(exposedInitial, t => t.Name == DynamicToolCatalog.DeactivateToolsName);

        var snapshot = catalog.GetSnapshot();
        Assert.Equal(50, snapshot.TotalExternalTools);
        Assert.Equal(0, snapshot.ActiveExternalTools);
        Assert.True(snapshot.SavedTokens > 5_000, $"Ожидалась существенная экономия токенов, получено {snapshot.SavedTokens}.");

        var promptSection = catalog.BuildSystemPromptSection();
        Assert.NotNull(promptSection);
        Assert.Contains("firecrawl (40 tools)", promptSection);
        Assert.Contains("mcp-search (10 tools)", promptSection);

        // Поиск через мета-инструмент search_tools.
        var searchTool = exposedInitial.Single(t => t.Name == DynamicToolCatalog.SearchToolsName);
        var searchOut = (await searchTool.InvokeAsync(
            new AIFunctionArguments(new Dictionary<string, object?> { ["server"] = "mcp-search", ["limit"] = 5 }),
            TestContext.Current.CancellationToken))?.ToString() ?? string.Empty;
        Assert.Contains("mcp_search_action_41", searchOut);

        // Активация 4 инструментов при LRU-лимите 3 — самый старый должен быть вытеснен.
        var activateTool = exposedInitial.Single(t => t.Name == DynamicToolCatalog.ActivateToolsName);
        var activateOut = (await activateTool.InvokeAsync(
            new AIFunctionArguments(new Dictionary<string, object?>
            {
                ["names"] = "firecrawl_action_01, firecrawl_action_02, mcp_search_action_41, mcp_search_action_42",
            }),
            TestContext.Current.CancellationToken))?.ToString() ?? string.Empty;
        Assert.Contains("Evicted", activateOut);

        var exposedAfterActivate = catalog.GetExposedTools();
        Assert.Equal(6, exposedAfterActivate.Count); // 3 мета-инструмента + 3 активных.
        Assert.DoesNotContain(exposedAfterActivate, t => t.Name == "firecrawl_action_01");
        Assert.Contains(exposedAfterActivate, t => t.Name == "mcp_search_action_42");

        // Выгрузка всех активных инструментов.
        var deactivateTool = exposedInitial.Single(t => t.Name == DynamicToolCatalog.DeactivateToolsName);
        var deactivateOut = (await deactivateTool.InvokeAsync(
            new AIFunctionArguments(),
            TestContext.Current.CancellationToken))?.ToString() ?? string.Empty;
        Assert.Contains("Deactivated 3", deactivateOut);
        Assert.Equal(3, catalog.GetExposedTools().Count);
    }
}
