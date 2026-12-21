using Freehand.Agents.Host;
using Microsoft.Extensions.Caching.Memory;
using Xunit;

namespace Freehand.Tests;

/// <summary>Модульные тесты локального кэша <see cref="MemoryCacheStore"/> на базе <see cref="IMemoryCache"/>.</summary>
public sealed class MemoryCacheStoreTests
{
    [Fact]
    public void SetGetRemoveAndList_WorksInMemory()
    {
        using var store = new MemoryCacheStore();

        Assert.Equal(0, store.Count);
        Assert.False(store.TryGet("missing", out _));

        store.Set("notes/a", "первый");
        store.Set("notes/b", "второй");
        store.Set("other/c", "третий");

        Assert.Equal(3, store.Count);
        Assert.True(store.TryGet("notes/a", out var valueA));
        Assert.Equal("первый", valueA);

        Assert.Equal(["notes/a", "notes/b"], store.ListKeys("notes/"));
        Assert.Equal(["notes/a", "notes/b", "other/c"], store.ListKeys());

        Assert.True(store.Remove("notes/b"));
        Assert.False(store.Remove("notes/b"));
        Assert.Equal(2, store.Count);

        store.Clear();
        Assert.Equal(0, store.Count);
    }

    [Fact]
    public async Task Set_WithShortTtl_ExpiresAutomatically()
    {
        using var store = new MemoryCacheStore();
        store.Set("ephemeral", "временное", TimeSpan.FromMilliseconds(40));

        Assert.True(store.TryGet("ephemeral", out var initial));
        Assert.Equal("временное", initial);

        await Task.Delay(120, TestContext.Current.CancellationToken);

        Assert.False(store.TryGet("ephemeral", out _));
        Assert.Empty(store.ListKeys());
    }

    [Fact]
    public void ExecuteCommand_SupportsHelpSetGetListDelClearAndErrors()
    {
        using var external = new MemoryCache(new MemoryCacheOptions());
        using var store = new MemoryCacheStore(external);

        var help = store.ExecuteCommand(["--help"]);
        Assert.Equal(0, help.ExitCode);
        Assert.Contains("IMemoryCache", help.Output);

        var set = store.ExecuteCommand(["set", "plan/step1", "проверить", "голос", "--ttl", "10m"]);
        Assert.Equal(0, set.ExitCode);

        var get = store.ExecuteCommand(["get", "plan/step1"]);
        Assert.Equal(0, get.ExitCode);
        Assert.Equal("проверить голос", get.Output);

        var list = store.ExecuteCommand(["list", "plan/"]);
        Assert.Equal(0, list.ExitCode);
        Assert.Equal("plan/step1", list.Output);

        var del = store.ExecuteCommand(["del", "plan/step1"]);
        Assert.Equal(0, del.ExitCode);

        var missing = store.ExecuteCommand(["get", "plan/step1"]);
        Assert.Equal(1, missing.ExitCode);

        var badTtl = store.ExecuteCommand(["set", "k", "v", "--ttl", "invalid"]);
        Assert.Equal(2, badTtl.ExitCode);
    }
}
