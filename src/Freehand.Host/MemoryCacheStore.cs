using System.Collections.Concurrent;
using System.Globalization;
using System.Text;
using Microsoft.Extensions.Caching.Memory;

namespace Freehand.Agents.Host;

/// <summary>
/// Локальное хранилище ключей и значений в памяти процесса поверх <see cref="IMemoryCache"/>
/// с поддержкой TTL, перечисления ключей и текстовых команд <c>kv</c>.
/// </summary>
public sealed class MemoryCacheStore : IDisposable
{
    private const int DefaultMaxValueBytes = 262_144;

    private readonly IMemoryCache cache;
    private readonly bool ownsCache;
    private readonly ConcurrentDictionary<string, byte> keys = new(StringComparer.Ordinal);
    private bool disposed;

    /// <summary>Создаёт хранилище на базе собственного <see cref="MemoryCache"/> или переданного <see cref="IMemoryCache"/>.</summary>
    public MemoryCacheStore(IMemoryCache? externalCache = null)
    {
        if (externalCache is not null)
        {
            this.cache = externalCache;
            this.ownsCache = false;
        }
        else
        {
            this.cache = new MemoryCache(new MemoryCacheOptions());
            this.ownsCache = true;
        }
    }

    /// <summary>Базовый экземпляр <see cref="IMemoryCache"/>.</summary>
    public IMemoryCache Cache => this.cache;

    /// <summary>Текущее количество активных ключей в кэше.</summary>
    public int Count => this.ListKeys(prefix: null, limit: int.MaxValue).Count;

    /// <summary>Возвращает значение по ключу, если оно присутствует и не истекло.</summary>
    public bool TryGet(string key, out string? value)
    {
        if (string.IsNullOrWhiteSpace(key))
        {
            value = null;
            return false;
        }

        if (this.cache.TryGetValue(key, out string? found))
        {
            value = found;
            return true;
        }

        this.keys.TryRemove(key, out _);
        value = null;
        return false;
    }

    /// <summary>Сохраняет значение по ключу с необязательным временем жизни <paramref name="ttl"/>.</summary>
    public void Set(string key, string value, TimeSpan? ttl = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        var entryOptions = new MemoryCacheEntryOptions();
        if (ttl is { } lifetime)
        {
            entryOptions.AbsoluteExpirationRelativeToNow = lifetime;
        }

        entryOptions.RegisterPostEvictionCallback((evictedKey, _, _, _) =>
        {
            if (evictedKey is string k)
            {
                this.keys.TryRemove(k, out _);
            }
        });

        this.cache.Set(key, value, entryOptions);
        this.keys[key] = 0;
    }

    /// <summary>Удаляет ключ из кэша. Возвращает <see langword="true"/>, если ключ существовал.</summary>
    public bool Remove(string key)
    {
        if (string.IsNullOrWhiteSpace(key))
        {
            return false;
        }

        var existed = this.cache.TryGetValue(key, out _);
        this.cache.Remove(key);
        this.keys.TryRemove(key, out _);
        return existed;
    }

    /// <summary>Очищает все отслеживаемые ключи.</summary>
    public void Clear()
    {
        foreach (var key in this.keys.Keys.ToList())
        {
            this.cache.Remove(key);
            this.keys.TryRemove(key, out _);
        }
    }

    /// <summary>Возвращает отсортированный список актуальных ключей с необязательным префиксом.</summary>
    public IReadOnlyList<string> ListKeys(string? prefix = null, int limit = 100)
    {
        var active = new List<string>();
        foreach (var key in this.keys.Keys)
        {
            if (!this.cache.TryGetValue(key, out _))
            {
                this.keys.TryRemove(key, out _);
                continue;
            }

            if (string.IsNullOrEmpty(prefix) || key.StartsWith(prefix, StringComparison.Ordinal))
            {
                active.Add(key);
            }
        }

        active.Sort(StringComparer.Ordinal);
        return limit > 0 && active.Count > limit ? active.GetRange(0, limit) : active;
    }

    /// <summary>Выполняет текстовую команду локального KV-хранилища: <c>get</c>, <c>set</c>, <c>del</c>, <c>list</c>, <c>clear</c>.</summary>
    public (int ExitCode, string Output, string Error) ExecuteCommand(string[] args)
    {
        if (args.Length == 0 || args[0] is "-h" or "--help" or "help")
        {
            return (0,
                "Локальный кэш в памяти kv (IMemoryCache):\n"
                + "  kv list [префикс] [--limit N]        список ключей\n"
                + "  kv get <ключ>                        получить значение\n"
                + "  kv set <ключ> <значение> [--ttl 10m] сохранить значение (s/m/h/d)\n"
                + "  kv del <ключ>                        удалить ключ\n"
                + "  kv clear                             очистить все ключи",
                string.Empty);
        }

        var cmd = args[0].ToLowerInvariant();
        switch (cmd)
        {
            case "list":
            {
                string? prefix = null;
                var limit = 100;
                for (var i = 1; i < args.Length; i++)
                {
                    if (args[i] == "--limit" && i + 1 < args.Length
                        && int.TryParse(args[++i], NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed)
                        && parsed > 0)
                    {
                        limit = parsed;
                    }
                    else if (!args[i].StartsWith("--", StringComparison.Ordinal))
                    {
                        prefix = args[i];
                    }
                }

                var found = this.ListKeys(prefix, limit);
                return (0, found.Count == 0 ? "(пусто)" : string.Join('\n', found), string.Empty);
            }

            case "get":
            {
                if (args.Length < 2)
                {
                    return (2, string.Empty, "Укажите ключ: get <ключ>");
                }

                return this.TryGet(args[1], out var value)
                    ? (0, value ?? string.Empty, string.Empty)
                    : (1, string.Empty, $"Ключ «{args[1]}» не найден.");
            }

            case "set":
            {
                if (args.Length < 3)
                {
                    return (2, string.Empty, "Использование: set <ключ> <значение> [--ttl 10m]");
                }

                var key = args[1];
                TimeSpan? ttl = null;
                var valueParts = new List<string>();
                for (var i = 2; i < args.Length; i++)
                {
                    if (args[i] == "--ttl" && i + 1 < args.Length)
                    {
                        if (!TryParseDuration(args[++i], out var duration))
                        {
                            return (2, string.Empty, $"Неверный TTL «{args[i]}»: используйте формат вроде 30s, 5m, 2h, 1d.");
                        }

                        ttl = duration;
                    }
                    else
                    {
                        valueParts.Add(args[i]);
                    }
                }

                var value = string.Join(' ', valueParts);
                if (Encoding.UTF8.GetByteCount(value) > DefaultMaxValueBytes)
                {
                    return (1, string.Empty, $"Значение превышает лимит {DefaultMaxValueBytes} байт.");
                }

                this.Set(key, value, ttl);
                return (0, ttl is { } t ? $"✓ Сохранено: {key} (TTL {t})" : $"✓ Сохранено: {key}", string.Empty);
            }

            case "del" or "delete" or "rm":
            {
                if (args.Length < 2)
                {
                    return (2, string.Empty, "Укажите ключ: del <ключ>");
                }

                return this.Remove(args[1])
                    ? (0, $"✓ Удалено: {args[1]}", string.Empty)
                    : (1, string.Empty, $"Ключ «{args[1]}» не найден.");
            }

            case "clear":
            {
                this.Clear();
                return (0, "✓ Кэш очищен.", string.Empty);
            }

            default:
                return (2, string.Empty, $"Неизвестная команда «{args[0]}». Введите --help для справки.");
        }
    }

    /// <inheritdoc/>
    public void Dispose()
    {
        if (this.disposed)
        {
            return;
        }

        this.disposed = true;
        if (this.ownsCache)
        {
            this.cache.Dispose();
        }
    }

    private static bool TryParseDuration(string text, out TimeSpan duration)
    {
        duration = default;
        if (string.IsNullOrWhiteSpace(text) || text.Length < 2)
        {
            return false;
        }

        var unit = char.ToLowerInvariant(text[^1]);
        if (!double.TryParse(text[..^1], NumberStyles.Float, CultureInfo.InvariantCulture, out var amount) || amount <= 0)
        {
            return false;
        }

        duration = unit switch
        {
            's' => TimeSpan.FromSeconds(amount),
            'm' => TimeSpan.FromMinutes(amount),
            'h' => TimeSpan.FromHours(amount),
            'd' => TimeSpan.FromDays(amount),
            _ => default,
        };
        return duration > TimeSpan.Zero;
    }
}
