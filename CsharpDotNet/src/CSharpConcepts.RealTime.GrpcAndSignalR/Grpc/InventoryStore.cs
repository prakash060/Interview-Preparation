// In-memory inventory with change notifications. A background service randomly simulates
// sales and restocks so the streaming gRPC calls always have something to push.

using System.Collections.Concurrent;
using System.Threading.Channels;
using CSharpConcepts.RealTime.GrpcAndSignalR.Inventory;
using Google.Protobuf.WellKnownTypes;

namespace CSharpConcepts.RealTime.GrpcAndSignalR.Grpc;

public sealed class InventoryStore
{
    private readonly ConcurrentDictionary<string, StockLevelReply> _stock = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<Guid, Channel<StockLevelReply>> _subscribers = new();
    private readonly Lock _writeLock = new();

    public InventoryStore()
    {
        foreach (var (sku, available) in new[] { ("LAP-1001", 25), ("PHN-2001", 120), ("BOK-3001", 300), ("HOM-4001", 40) })
        {
            _stock[sku] = new StockLevelReply { Sku = sku, WarehouseCode = "WH-BLR-01", Available = available, UpdatedAt = Timestamp.FromDateTime(DateTime.UtcNow) };
        }
    }

    public IReadOnlyCollection<string> Skus => [.. _stock.Keys];

    public StockLevelReply? Get(string sku) => _stock.TryGetValue(sku, out var level) ? level.Clone() : null;

    /// <summary>Applies an adjustment atomically and notifies watchers. Returns null for unknown SKUs.</summary>
    public StockLevelReply? Adjust(string sku, int availableDelta, int reservedDelta = 0)
    {
        StockLevelReply updated;
        lock (_writeLock)
        {
            if (!_stock.TryGetValue(sku, out var current) || current.Available + availableDelta < 0)
            {
                return null;
            }

            updated = current.Clone();
            updated.Available += availableDelta;
            updated.Reserved += reservedDelta;
            updated.UpdatedAt = Timestamp.FromDateTime(DateTime.UtcNow);
            _stock[sku] = updated;
        }

        foreach (var subscriber in _subscribers.Values)
        {
            subscriber.Writer.TryWrite(updated.Clone()); // bounded, DropOldest: slow watchers never block writers
        }

        return updated;
    }

    /// <summary>Subscribe to changes; dispose the returned handle to unsubscribe.</summary>
    public (ChannelReader<StockLevelReply> Reader, IDisposable Subscription) Subscribe()
    {
        var id = Guid.NewGuid();
        var channel = Channel.CreateBounded<StockLevelReply>(new BoundedChannelOptions(100) { FullMode = BoundedChannelFullMode.DropOldest });
        _subscribers[id] = channel;
        return (channel.Reader, new Unsubscriber(() =>
        {
            if (_subscribers.TryRemove(id, out var removed))
            {
                removed.Writer.TryComplete();
            }
        }));
    }

    private sealed class Unsubscriber(Action onDispose) : IDisposable
    {
        public void Dispose() => onDispose();
    }
}

/// <summary>Simulates store sales and warehouse restocks every second.</summary>
public sealed class InventoryActivitySimulator(InventoryStore store) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(1));
        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            var skus = store.Skus.ToArray();
            var sku = skus[Random.Shared.Next(skus.Length)];
            store.Adjust(sku, Random.Shared.Next(0, 4) == 0 ? 10 : -1); // mostly sales, occasional restock
        }
    }
}
