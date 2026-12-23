using System.Diagnostics;

namespace Supertonic.Tts.Inference;

/// <summary>
/// Ресурс, который грузится по первому обращению и выгружается после простоя.
/// Пользователи берут его в аренду; пока аренда есть (или загрузка идёт), выгрузки не бывает.
/// Всё состояние — под одним lock; загрузка и освобождение идут вне него.
/// </summary>
public sealed class IdleResource<T> : IDisposable where T : class, IDisposable
{
    private readonly object gate = new();
    private readonly Func<T> load;
    private readonly TimeSpan idle;
    private readonly TimeProvider time;
    private readonly Action<string>? log;

    private Task<T>? loadTask;
    private T? loaded; // загруженный экземпляр: пишется под lock там же, где проверяются аренды
    private int leases;
    private long lastRelease;
    private ITimer? timer;
    private bool disposed;

    public IdleResource(Func<T> load, TimeSpan idle, TimeProvider time, Action<string>? log = null)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(idle, TimeSpan.Zero);
        this.load = load;
        this.idle = idle;
        this.time = time;
        this.log = log;
    }

    /// <summary>Ресурс загружен (загрузка завершена успешно).</summary>
    public bool IsLoaded
    {
        get { lock (this.gate) { return this.loaded is not null; } }
    }

    /// <summary>Журнал не должен ронять ни загрузку, ни таймер.</summary>
    private void Log(string message)
    {
        try { this.log?.Invoke(message); }
        catch { /* сбой журнала не портит работу ресурса */ }
    }

    /// <summary>Берёт ресурс в аренду; при необходимости загружает. Отмена ждущего не отменяет загрузку.</summary>
    public async Task<IdleLease<T>> AcquireAsync(CancellationToken ct)
    {
        Task<T> pending;
        lock (this.gate)
        {
            ObjectDisposedException.ThrowIf(this.disposed, this);
            this.leases++;
            this.timer?.Dispose();
            this.timer = null;
            this.loadTask ??= Task.Run(() =>
            {
                var clock = Stopwatch.StartNew();
                T value;
                try
                {
                    value = this.load();
                }
                catch
                {
                    // Неудачная загрузка не запоминается: следующий захват пробует снова.
                    lock (this.gate) { this.loadTask = null; }
                    throw;
                }
                lock (this.gate)
                {
                    // Dispose уже забрал задачу и освободит результат сам.
                    if (!this.disposed)
                    {
                        this.loaded = value;
                        // Все ждавшие успели уйти (отмена) — отсчёт простоя идёт от конца загрузки.
                        if (this.leases == 0)
                        {
                            this.lastRelease = this.time.GetTimestamp();
                            this.ArmTimer(this.idle);
                        }
                    }
                }
                this.Log($"Модель загружена за {clock.Elapsed.TotalSeconds:0.00} с");
                return value;
            });
            pending = this.loadTask;
        }

        try
        {
            var value = await pending.WaitAsync(ct);
            return new IdleLease<T>(value, this.Release);
        }
        catch
        {
            this.Release();
            throw;
        }
    }

    /// <summary>Вызывать только под lock. Взводит таймер; срок простоя отсчитывается от <see cref="lastRelease"/>.</summary>
    private void ArmTimer(TimeSpan due)
    {
        this.timer?.Dispose();
        this.timer = null;
        if (this.idle > TimeSpan.Zero)
        {
            this.timer = this.time.CreateTimer(this.OnTimer, null, due, Timeout.InfiniteTimeSpan);
        }
    }

    private void Release()
    {
        lock (this.gate)
        {
            this.leases--;
            if (this.leases == 0 && !this.disposed && this.loaded is not null)
            {
                this.lastRelease = this.time.GetTimestamp();
                this.ArmTimer(this.idle);
            }
        }
    }

    private void OnTimer(object? state)
    {
        T value;
        lock (this.gate)
        {
            // Таймер мог опоздать: пришла новая аренда или срок сдвинулся — решает состояние, а не сам вызов.
            if (this.disposed || this.leases > 0 || this.loaded is null)
            {
                return;
            }
            var remaining = this.idle - this.time.GetElapsedTime(this.lastRelease);
            if (remaining > TimeSpan.Zero)
            {
                // Системный таймер бывает раньше срока на миллисекунды: взводим на остаток, lastRelease не трогаем.
                this.ArmTimer(remaining < TimeSpan.FromMilliseconds(5) ? TimeSpan.FromMilliseconds(5) : remaining);
                return;
            }
            value = this.loaded;
            this.loaded = null;
            this.loadTask = null; // новый захват начнёт новую загрузку, не трогая освобождаемый экземпляр
            this.timer?.Dispose();
            this.timer = null;
        }

        try { value.Dispose(); }
        catch (Exception ex) { this.Log($"Сбой освобождения модели при выгрузке: {ex.Message}"); }
        GC.Collect(2, GCCollectionMode.Aggressive, blocking: true, compacting: true);
        this.Log("Модель выгружена после простоя");
    }

    /// <summary>Ждёт идущую загрузку и освобождает ресурс. Арендованное к этому моменту должно быть возвращено.</summary>
    public void Dispose()
    {
        Task<T>? pending;
        T? value;
        lock (this.gate)
        {
            if (this.disposed) { return; }
            this.disposed = true;
            pending = this.loadTask;
            value = this.loaded;
            this.loadTask = null;
            this.loaded = null;
            this.timer?.Dispose();
            this.timer = null;
        }

        if (value is not null) { value.Dispose(); return; }
        if (pending is null) { return; }
        try { pending.GetAwaiter().GetResult().Dispose(); }
        catch { /* загрузка не удалась — освобождать нечего */ }
    }
}

/// <summary>Аренда ресурса; повторный Dispose безопасен.</summary>
public sealed class IdleLease<T> : IDisposable where T : class
{
    private Action? release;

    internal IdleLease(T value, Action release)
    {
        this.Value = value;
        this.release = release;
    }

    public T Value { get; }

    public void Dispose() => Interlocked.Exchange(ref this.release, null)?.Invoke();
}
