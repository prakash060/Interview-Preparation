// =====================================================================================
// REAL-TIME SCENARIO: Loyalty-points wallet and a currency exchange-rate cache
// -------------------------------------------------------------------------------------
// 1. Race condition: 1,000 concurrent "earn points" requests on the same wallet. Without
//    synchronisation, "balance += points" (read-modify-write) loses updates.
//    Fixes: System.Threading.Lock (C# 13 / .NET 9), Interlocked, or a single-writer design.
// 2. ValueTask: exchange rates are served from memory 99% of the time. Returning ValueTask
//    avoids allocating a Task on the synchronous (cache hit) path.
// 3. Common async pitfalls (each documented below with the fix).
//
// Interview talking points:
//   - `lock` cannot contain `await`; use SemaphoreSlim(1,1) for async critical sections.
//   - ValueTask rules: await it ONCE, never await concurrently, never .Result before complete.
//   - Async pitfalls: .Result/.Wait() deadlocks & thread-pool starvation, async void,
//     fire-and-forget without error handling, missing ConfigureAwait(false) in libraries,
//     forgetting to pass CancellationToken, unobserved exceptions.
// =====================================================================================

using System.Collections.Concurrent;

namespace CSharpConcepts.LanguageAndRuntime.Fundamentals.AsyncAwaitConcurrency;

public sealed class LoyaltyWallet
{
    private readonly Lock _sync = new(); // .NET 9+ dedicated lock type (faster than lock(object))
    private long _unsafeBalance;
    private long _lockedBalance;
    private long _interlockedBalance;

    public long UnsafeBalance => _unsafeBalance;

    public long LockedBalance => _lockedBalance;

    public long InterlockedBalance => Interlocked.Read(ref _interlockedBalance);

    public void EarnUnsafe(int points)
    {
        var current = _unsafeBalance;     // read
        Thread.SpinWait(50);              // widen the race window to make the bug visible
        _unsafeBalance = current + points; // write - another thread's update may be lost
    }

    public void EarnWithLock(int points)
    {
        lock (_sync)
        {
            _lockedBalance += points;
        }
    }

    public void EarnWithInterlocked(int points) => Interlocked.Add(ref _interlockedBalance, points);
}

public sealed class ExchangeRateCache(Func<string, CancellationToken, Task<decimal>> fetchFromProvider)
{
    private readonly ConcurrentDictionary<string, decimal> _rates = new();

    public int ProviderCalls { get; private set; }

    /// <summary>ValueTask: no allocation when the rate is already cached.</summary>
    public ValueTask<decimal> GetRateAsync(string currencyPair, CancellationToken cancellationToken)
    {
        if (_rates.TryGetValue(currencyPair, out var cached))
        {
            return ValueTask.FromResult(cached); // synchronous, allocation-free
        }

        return new ValueTask<decimal>(FetchAndCacheAsync(currencyPair, cancellationToken));
    }

    private async Task<decimal> FetchAndCacheAsync(string currencyPair, CancellationToken cancellationToken)
    {
        ProviderCalls++;
        var rate = await fetchFromProvider(currencyPair, cancellationToken);
        _rates[currencyPair] = rate;
        return rate;
    }
}

/// <summary>Async anti-patterns and their fixes, kept as compilable reference code.</summary>
public static class AsyncPitfalls
{
    // PITFALL 1: Sync-over-async. Blocks a thread; deadlocks under a SynchronizationContext
    // (WinForms/WPF/classic ASP.NET) and starves the thread pool under load in ASP.NET Core.
    public static decimal GetPriceBlocking(Func<Task<decimal>> fetch) => fetch().Result; // DON'T

    // FIX: async all the way up.
    public static async Task<decimal> GetPriceAsync(Func<Task<decimal>> fetch) => await fetch();

    // PITFALL 2: async void - exceptions crash the process, caller can't await it.
    // Only acceptable for UI event handlers.
    // public static async void SendReceipt() { ... }   // DON'T

    // PITFALL 3: fire-and-forget loses exceptions. FIX: observe the task.
    public static void FireAndForgetSafely(Task task, Action<Exception> onError) =>
        _ = task.ContinueWith(t => onError(t.Exception!.GetBaseException()), TaskContinuationOptions.OnlyOnFaulted);

    // PITFALL 4: sequential awaits for independent work. FIX: start both, then await both.
    public static async Task<(decimal Fare, int Seats)> LoadFlightDetailsAsync(Func<Task<decimal>> fare, Func<Task<int>> seats)
    {
        var fareTask = fare();
        var seatsTask = seats();
        await Task.WhenAll(fareTask, seatsTask);
        return (fareTask.Result, seatsTask.Result); // safe: both are already completed
    }

    // PITFALL 5: library code capturing context. FIX: ConfigureAwait(false) in libraries
    // (not needed in ASP.NET Core app code, which has no SynchronizationContext).
    public static async Task<string> ReadPartnerFeedAsync(Stream stream, CancellationToken token)
    {
        using var reader = new StreamReader(stream);
        return await reader.ReadToEndAsync(token).ConfigureAwait(false);
    }
}
