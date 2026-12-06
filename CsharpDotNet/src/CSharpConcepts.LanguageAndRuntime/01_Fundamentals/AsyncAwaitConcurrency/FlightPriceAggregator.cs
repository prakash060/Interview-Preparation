// =====================================================================================
// REAL-TIME SCENARIO: Travel meta-search (like a flight comparison site)
// -------------------------------------------------------------------------------------
// When a user searches BLR -> DEL we must query N airline/aggregator suppliers.
//   - Query them CONCURRENTLY (Task.WhenAll), not one after the other.
//   - Each supplier gets its own timeout; one slow supplier must not slow the whole page.
//   - One failing supplier must not fail the whole search (isolate exceptions).
//   - The user may navigate away -> honour the caller's CancellationToken.
//   - When refreshing prices for 500 routes, limit concurrency (SemaphoreSlim /
//     Parallel.ForEachAsync) so we do not hammer suppliers or exhaust sockets.
//   - Stream results as they arrive with IAsyncEnumerable (Task.WhenEach, .NET 9+).
//
// Interview talking points:
//   - async/await is about NOT BLOCKING threads during I/O, not about parallel CPU work.
//   - The compiler turns an async method into a state machine; the continuation runs on the
//     captured SynchronizationContext (UI/legacy ASP.NET) or the thread pool (ASP.NET Core).
//   - Task.WhenAll vs await in a loop: concurrent vs sequential.
//   - Linked CancellationTokenSource + CancelAfter = per-operation timeout.
//   - Use Task.Run only for CPU-bound work, never to "make" I/O async.
// =====================================================================================

using System.Diagnostics;
using System.Runtime.CompilerServices;

namespace CSharpConcepts.LanguageAndRuntime.Fundamentals.AsyncAwaitConcurrency;

public sealed record FlightQuote(string Supplier, string Route, decimal Fare);

public sealed record SupplierOutcome(string Supplier, FlightQuote? Quote, string Status, TimeSpan Elapsed);

public interface IFlightSupplier
{
    string Name { get; }

    Task<FlightQuote> GetQuoteAsync(string route, CancellationToken cancellationToken);
}

/// <summary>Simulates a remote supplier with configurable latency and failure.</summary>
public sealed class SimulatedFlightSupplier(string name, TimeSpan latency, decimal baseFare, bool fails = false) : IFlightSupplier
{
    public string Name { get; } = name;

    public async Task<FlightQuote> GetQuoteAsync(string route, CancellationToken cancellationToken)
    {
        await Task.Delay(latency, cancellationToken); // I/O wait - no thread is blocked here
        if (fails)
        {
            throw new HttpRequestException($"{Name} returned 503 Service Unavailable");
        }

        return new FlightQuote(Name, route, baseFare + route.Length * 10);
    }
}

public sealed class FlightPriceAggregator(IReadOnlyList<IFlightSupplier> suppliers, TimeSpan perSupplierTimeout)
{
    /// <summary>Concurrent fan-out with per-supplier timeout and failure isolation.</summary>
    public async Task<IReadOnlyList<SupplierOutcome>> SearchAsync(string route, CancellationToken cancellationToken)
    {
        var tasks = suppliers.Select(supplier => QuerySupplierSafelyAsync(supplier, route, cancellationToken));
        return await Task.WhenAll(tasks);
    }

    /// <summary>Streams each supplier's outcome as soon as it completes (Task.WhenEach, .NET 9+).</summary>
    public async IAsyncEnumerable<SupplierOutcome> StreamAsync(string route, [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        var tasks = suppliers.Select(supplier => QuerySupplierSafelyAsync(supplier, route, cancellationToken)).ToList();
        await foreach (var completed in Task.WhenEach(tasks).WithCancellation(cancellationToken))
        {
            yield return await completed;
        }
    }

    /// <summary>Bounded parallelism when refreshing a large number of routes.</summary>
    public async Task<int> RefreshRoutesAsync(IEnumerable<string> routes, int maxConcurrency, CancellationToken cancellationToken)
    {
        var refreshed = 0;
        await Parallel.ForEachAsync(
            routes,
            new ParallelOptions { MaxDegreeOfParallelism = maxConcurrency, CancellationToken = cancellationToken },
            async (route, token) =>
            {
                await SearchAsync(route, token);
                Interlocked.Increment(ref refreshed);
            });

        return refreshed;
    }

    private async Task<SupplierOutcome> QuerySupplierSafelyAsync(IFlightSupplier supplier, string route, CancellationToken cancellationToken)
    {
        var stopwatch = Stopwatch.StartNew();

        // Linked token: cancelled if EITHER the caller cancels OR the supplier times out.
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutCts.CancelAfter(perSupplierTimeout);

        try
        {
            var quote = await supplier.GetQuoteAsync(route, timeoutCts.Token).ConfigureAwait(false);
            return new SupplierOutcome(supplier.Name, quote, "OK", stopwatch.Elapsed);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            // Exception filter: only swallow OUR timeout, rethrow genuine caller cancellation.
            return new SupplierOutcome(supplier.Name, null, "Timed out", stopwatch.Elapsed);
        }
        catch (HttpRequestException ex)
        {
            return new SupplierOutcome(supplier.Name, null, $"Failed: {ex.Message}", stopwatch.Elapsed);
        }
    }
}

/// <summary>SemaphoreSlim: throttle concurrent calls to a rate-limited partner API.</summary>
public sealed class ThrottledSupplierClient(IFlightSupplier inner, int maxConcurrentCalls) : IDisposable
{
    private readonly SemaphoreSlim _gate = new(maxConcurrentCalls, maxConcurrentCalls);
    private int _inFlight;
    private int _peakInFlight;

    public int PeakConcurrency => _peakInFlight;

    public async Task<FlightQuote> GetQuoteAsync(string route, CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            var current = Interlocked.Increment(ref _inFlight);
            InterlockedMax(ref _peakInFlight, current);
            return await inner.GetQuoteAsync(route, cancellationToken);
        }
        finally
        {
            Interlocked.Decrement(ref _inFlight);
            _gate.Release(); // ALWAYS release in finally
        }
    }

    public void Dispose() => _gate.Dispose();

    private static void InterlockedMax(ref int target, int value)
    {
        int snapshot;
        do
        {
            snapshot = Volatile.Read(ref target);
            if (value <= snapshot) return;
        }
        while (Interlocked.CompareExchange(ref target, value, snapshot) != snapshot);
    }
}
