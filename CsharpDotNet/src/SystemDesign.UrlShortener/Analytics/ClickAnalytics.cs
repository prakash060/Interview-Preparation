// =====================================================================================
// Asynchronous click analytics: the redirect path only ENQUEUES an event (microseconds);
// a background worker aggregates in batches. In production the queue is Kafka/Event Hubs and
// the aggregates land in an OLAP store (ClickHouse, Druid, Azure Data Explorer).
//
// Bounded channel with DropOldest: under extreme load we lose a few analytics events rather
// than slow down or fail redirects - an explicit, documented trade-off.
// =====================================================================================

using System.Collections.Concurrent;
using System.Threading.Channels;

namespace SystemDesign.UrlShortener.Analytics;

public sealed record ClickEvent(string Code, DateTimeOffset AtUtc, string? Referrer, string? UserAgent);

public sealed record ClickStats(string Code, long TotalClicks, IReadOnlyDictionary<string, long> ClicksByDay, IReadOnlyDictionary<string, long> TopReferrers, DateTimeOffset? LastClickUtc);

public sealed class ClickEventQueue
{
    private readonly Channel<ClickEvent> _channel = Channel.CreateBounded<ClickEvent>(new BoundedChannelOptions(10_000)
    {
        FullMode = BoundedChannelFullMode.DropOldest,
        SingleReader = true,
    });

    public ChannelReader<ClickEvent> Reader => _channel.Reader;

    public void Enqueue(ClickEvent click) => _channel.Writer.TryWrite(click); // never blocks the redirect
}

public sealed class ClickStatsStore
{
    private sealed class MutableStats
    {
        public long Total;
        public readonly ConcurrentDictionary<string, long> ByDay = new();
        public readonly ConcurrentDictionary<string, long> ByReferrer = new();
        public DateTimeOffset? LastClick;
    }

    private readonly ConcurrentDictionary<string, MutableStats> _stats = new(StringComparer.Ordinal);

    public void Apply(IReadOnlyCollection<ClickEvent> batch)
    {
        foreach (var click in batch)
        {
            var stats = _stats.GetOrAdd(click.Code, _ => new MutableStats());
            Interlocked.Increment(ref stats.Total);
            stats.ByDay.AddOrUpdate(click.AtUtc.ToString("yyyy-MM-dd"), 1, (_, count) => count + 1);
            stats.ByReferrer.AddOrUpdate(ReferrerHost(click.Referrer), 1, (_, count) => count + 1);
            stats.LastClick = click.AtUtc;
        }
    }

    public ClickStats Get(string code) =>
        _stats.TryGetValue(code, out var stats)
            ? new ClickStats(code, stats.Total,
                stats.ByDay.OrderBy(kv => kv.Key).ToDictionary(),
                stats.ByReferrer.OrderByDescending(kv => kv.Value).Take(5).ToDictionary(),
                stats.LastClick)
            : new ClickStats(code, 0, new Dictionary<string, long>(), new Dictionary<string, long>(), null);

    public void Remove(string code) => _stats.TryRemove(code, out _);

    private static string ReferrerHost(string? referrer) =>
        Uri.TryCreate(referrer, UriKind.Absolute, out var uri) ? uri.Host : "(direct)";
}

/// <summary>Drains the queue in batches (up to 500 events or every 500 ms).</summary>
public sealed class ClickAggregationWorker(ClickEventQueue queue, ClickStatsStore store, ILogger<ClickAggregationWorker> logger) : BackgroundService
{
    private const int MaxBatchSize = 500;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var batch = new List<ClickEvent>(MaxBatchSize);
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                using var flushWindow = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
                flushWindow.CancelAfter(TimeSpan.FromMilliseconds(500));
                while (batch.Count < MaxBatchSize && await queue.Reader.WaitToReadAsync(flushWindow.Token))
                {
                    while (batch.Count < MaxBatchSize && queue.Reader.TryRead(out var click))
                    {
                        batch.Add(click);
                    }
                }
            }
            catch (OperationCanceledException) when (!stoppingToken.IsCancellationRequested)
            {
                // flush window elapsed
            }

            if (batch.Count > 0)
            {
                store.Apply(batch);
                logger.LogDebug("Aggregated {Count} click events", batch.Count);
                batch.Clear();
            }
        }
    }
}
