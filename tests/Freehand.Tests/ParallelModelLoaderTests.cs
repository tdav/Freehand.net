using Freehand.Inference;
using Xunit;

namespace Freehand.Tests;

public sealed class ParallelModelLoaderTests
{
    [Fact]
    public void ReturnsComponentsInModelOrder()
    {
        string[] names = ["duration", "encoder", "estimator", "vocoder"];
        var parts = ParallelModelLoader.Load(names, name => new Component(name));
        Assert.Equal(names, parts.Select(p => p.Name));
        Assert.All(parts, p => Assert.Equal(0, p.Disposed));
        foreach (var part in parts) part.Dispose();
    }

    [Fact]
    public void FailedComponentReleasesEverySuccessfulSibling()
    {
        var created = new System.Collections.Concurrent.ConcurrentBag<Component>();
        var count = 0;
        Assert.Throws<InvalidDataException>(() => ParallelModelLoader.Load(["one", "two", "three"], name =>
        {
            if (Interlocked.Increment(ref count) == 2) throw new InvalidDataException();
            var part = new Component(name);
            created.Add(part);
            return part;
        }));
        Assert.NotEmpty(created);
        Assert.All(created, part => Assert.Equal(1, part.Disposed));
    }

    private sealed class Component(string name) : IDisposable
    {
        public string Name => name;
        public int Disposed { get; private set; }
        public void Dispose() => this.Disposed++;
    }
}
