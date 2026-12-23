namespace Freehand.Agents.Avalonia.ViewModels;

/// <summary>Исходные, не округлённые данные одного сектора отчёта.</summary>
public sealed record TokenSlice(string Label, long Tokens)
{
    public static IReadOnlyList<TokenSlice> Structure(long input, long cached, long output)
    {
        input = Math.Max(0, input);
        cached = Math.Clamp(cached, 0, input);
        var slices = new List<TokenSlice>(3);
        if (input > cached) slices.Add(new("Вход (новые)", input - cached));
        if (cached > 0) slices.Add(new("Вход (из кэша)", cached));
        if (output > 0) slices.Add(new("Выход", output));
        return slices;
    }

    // В палитре Swiss Editorial пять цветов. Все строки доступны под диаграммой.
    public static IReadOnlyList<TokenSlice> Breakdown(IReadOnlyList<TokenBreakdownRow> rows, int limit = 5)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(limit, 2);
        var entries = rows.Where(r => r.TotalTokens > 0).OrderByDescending(r => r.TotalTokens).ToList();
        var count = entries.Count > limit ? limit - 1 : entries.Count;
        var slices = new List<TokenSlice>(Math.Min(limit, entries.Count));
        foreach (var row in entries.Take(count))
        {
            var label = row.Category switch
            {
                "Скилл" => $"Скилл · {row.Name}",
                "MCP" => $"MCP · {row.ServerOrAction}/{row.Name}",
                "Оболочка" => $"Оболочка · {row.Name}",
                "Встроенный" => $"Инструмент · {row.Name}",
                _ => row.Name,
            };
            slices.Add(new(label, row.TotalTokens));
        }

        if (entries.Count > count)
        {
            slices.Add(new("Прочее", entries.Skip(count).Sum(r => r.TotalTokens)));
        }

        return slices;
    }
}
