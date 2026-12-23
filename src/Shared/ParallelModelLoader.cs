using System.Runtime.ExceptionServices;

namespace Freehand.Inference;

/// <summary>
/// Загружает независимые компоненты одной голосовой модели на фоновом потоке
/// вызывающего движка и в пуле. Возвращает готовый комплект в исходном порядке.
/// </summary>
internal static class ParallelModelLoader
{
    internal static T[] Load<T>(string[] names, Func<string, T> create) where T : class, IDisposable
    {
        var parts = new T[names.Length];
        try
        {
            Parallel.For(0, names.Length, new ParallelOptions
            {
                MaxDegreeOfParallelism = Environment.ProcessorCount,
                TaskScheduler = TaskScheduler.Default,
            }, i => parts[i] = create(names[i]));
            return parts;
        }
        catch (AggregateException error)
        {
            // К этому моменту завершились все начатые конструкторы, включая соседние с ошибочным.
            foreach (var part in parts)
            {
                part?.Dispose();
            }

            if (error.InnerExceptions.Count == 1)
            {
                ExceptionDispatchInfo.Throw(error.InnerExceptions[0]);
            }

            throw;
        }
    }
}
