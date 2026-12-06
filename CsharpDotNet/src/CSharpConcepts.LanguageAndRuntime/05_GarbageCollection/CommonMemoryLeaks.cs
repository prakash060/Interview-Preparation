// =====================================================================================
// REAL-TIME SCENARIO: Trading dashboard memory leaks (yes, even with a GC!)
// -------------------------------------------------------------------------------------
// A GC frees objects that are UNREACHABLE. A "leak" in .NET = objects that are still
// reachable from a root even though the app no longer needs them.
//
// Leaks demonstrated (each with a fix):
//   1. Event handler leak: dashboard widgets subscribe to a long-lived (static) stock ticker
//      and are never unsubscribed -> the publisher's delegate list keeps every closed widget.
//      FIX: unsubscribe in Dispose, or use weak events.
//   2. Unbounded static cache: "cache everything forever" in a static Dictionary.
//      FIX: bounded cache with eviction (MemoryCache with SizeLimit, LRU) or
//      ConditionalWeakTable for per-object metadata.
//   3. Timers: a System.Threading.Timer callback captures `this` and the timer is never
//      disposed -> the object lives as long as the timer is rooted.
//      FIX: dispose timers (IDisposable owner) / use PeriodicTimer with cancellation.
// Other common causes (discussion): captured closures in long-lived lambdas, static
// collections of HttpClient/DbContext, unbounded Channel/queues, string interning,
// Task completion sources never completed, IServiceProvider scopes not disposed,
// pinned buffers fragmenting the heap. Tools: dotnet-counters, dotnet-gcdump, dotnet-dump,
// Visual Studio diagnostic tools, PerfView.
// =====================================================================================

using System.Runtime.CompilerServices;

namespace CSharpConcepts.LanguageAndRuntime.GarbageCollection;

public sealed class StockTicker
{
    public static StockTicker Shared { get; } = new(); // long-lived root (static)

    public event EventHandler<decimal>? PriceChanged;

    public int SubscriberCount => PriceChanged?.GetInvocationList().Length ?? 0;

    public void Publish(decimal price) => PriceChanged?.Invoke(this, price);
}

/// <summary>LEAKY: subscribes but never unsubscribes.</summary>
public sealed class LeakyPriceWidget
{
    private readonly byte[] _chartBuffer = new byte[50_000]; // makes the leak expensive

    public LeakyPriceWidget(StockTicker ticker) => ticker.PriceChanged += OnPriceChanged;

    public decimal LastPrice { get; private set; }

    private void OnPriceChanged(object? sender, decimal price) => LastPrice = price + _chartBuffer.Length * 0;
}

/// <summary>FIXED: unsubscribes when disposed (closing the widget).</summary>
public sealed class DisposablePriceWidget : IDisposable
{
    private readonly StockTicker _ticker;
    private readonly byte[] _chartBuffer = new byte[50_000];

    public DisposablePriceWidget(StockTicker ticker)
    {
        _ticker = ticker;
        _ticker.PriceChanged += OnPriceChanged;
    }

    public decimal LastPrice { get; private set; }

    public void Dispose() => _ticker.PriceChanged -= OnPriceChanged;

    private void OnPriceChanged(object? sender, decimal price) => LastPrice = price + _chartBuffer.Length * 0;
}

/// <summary>LEAKY: static cache with no eviction policy.</summary>
public static class UnboundedQuoteCache
{
    private static readonly Dictionary<string, byte[]> Cache = [];

    public static int Count => Cache.Count;

    public static void Add(string key) => Cache[key] = new byte[1_024];

    public static void Clear() => Cache.Clear();
}

/// <summary>FIXED: bounded LRU cache - memory use has a hard upper limit.</summary>
public sealed class BoundedLruQuoteCache(int capacity)
{
    private readonly Dictionary<string, LinkedListNode<(string Key, byte[] Value)>> _map = [];
    private readonly LinkedList<(string Key, byte[] Value)> _usageOrder = new();

    public int Count => _map.Count;

    public void Add(string key)
    {
        if (_map.Remove(key, out var existing))
        {
            _usageOrder.Remove(existing);
        }
        else if (_map.Count >= capacity)
        {
            var leastRecentlyUsed = _usageOrder.Last!;
            _usageOrder.RemoveLast();
            _map.Remove(leastRecentlyUsed.Value.Key);
        }

        _map[key] = _usageOrder.AddFirst((key, new byte[1_024]));
    }
}

/// <summary>
/// ConditionalWeakTable: attach metadata to objects WITHOUT keeping them alive. When the
/// key object is collected, the entry disappears automatically.
/// </summary>
public static class WidgetMetadata
{
    private static readonly ConditionalWeakTable<object, string> Table = new();

    public static void Tag(object widget, string metadata) => Table.AddOrUpdate(widget, metadata);

    public static int Count => Table.Count();
}

/// <summary>FIXED timer usage: the owner disposes its timer.</summary>
public sealed class PortfolioRefresher : IDisposable
{
    private readonly Timer _timer;

    public PortfolioRefresher() => _timer = new Timer(_ => Refreshes++, null, TimeSpan.Zero, TimeSpan.FromMilliseconds(10));

    public int Refreshes { get; private set; }

    public void Dispose() => _timer.Dispose();
}
