// =====================================================================================
// Order "database" with two critical guarantees:
//   1. TRANSACTIONAL OUTBOX: the order row and its outbox rows are written atomically (one
//      lock here = one DB transaction in SQL). There is no window where the order is saved but
//      its event is lost because the broker was unavailable ("dual-write problem").
//   2. OPTIMISTIC CONCURRENCY: Save fails if someone else saved a newer version first
//      (SQL: UPDATE ... WHERE Id = @id AND Version = @expected; 0 rows => conflict).
// =====================================================================================

using System.Text.Json;
using SystemDesign.ECommerceOrders.Domain;

namespace SystemDesign.ECommerceOrders.Persistence;

public sealed class ConcurrencyConflictException(Guid orderId) : Exception($"Order {orderId} was modified concurrently.");

public sealed record OutboxMessage(Guid Id, string EventType, string Payload, DateTimeOffset CreatedAtUtc)
{
    public DateTimeOffset? PublishedAtUtc { get; set; }

    public int PublishAttempts { get; set; }
}

public sealed class OrderStore(TimeProvider timeProvider)
{
    private readonly Lock _transaction = new();
    private readonly Dictionary<Guid, Order> _orders = [];
    private readonly Dictionary<Guid, int> _committedVersions = [];
    private readonly List<OutboxMessage> _outbox = [];

    public Order? Find(Guid orderId)
    {
        lock (_transaction)
        {
            return _orders.GetValueOrDefault(orderId);
        }
    }

    /// <summary>Saves the aggregate AND its pending events as outbox rows in one transaction.</summary>
    public void Save(Order order)
    {
        lock (_transaction) // BEGIN TRANSACTION
        {
            var committed = _committedVersions.GetValueOrDefault(order.Id, 0);
            if (committed != order.Version)
            {
                throw new ConcurrencyConflictException(order.Id); // ROLLBACK
            }

            foreach (var @event in order.DequeueEvents())
            {
                _outbox.Add(new OutboxMessage(@event.MessageId, @event.GetType().Name, JsonSerializer.Serialize(@event, @event.GetType()), timeProvider.GetUtcNow()));
            }

            order.Version = committed + 1;
            _committedVersions[order.Id] = order.Version;
            _orders[order.Id] = order;
        } // COMMIT
    }

    /// <summary>
    /// Load -> mutate through the aggregate -> save, as ONE unit of work (the saga and the cancel
    /// endpoint can touch the same order concurrently). System.Threading.Lock is re-entrant.
    /// </summary>
    public Order Update(Guid orderId, Action<Order> change)
    {
        lock (_transaction)
        {
            var order = _orders.GetValueOrDefault(orderId) ?? throw new KeyNotFoundException($"Order {orderId} not found.");
            change(order);
            Save(order);
            return order;
        }
    }

    public IReadOnlyList<OutboxMessage> GetUnpublished(int batchSize)
    {
        lock (_transaction)
        {
            return [.. _outbox.Where(m => m.PublishedAtUtc is null).OrderBy(m => m.CreatedAtUtc).Take(batchSize)];
        }
    }

    public void MarkPublished(Guid messageId)
    {
        lock (_transaction)
        {
            var message = _outbox.First(m => m.Id == messageId);
            message.PublishedAtUtc = timeProvider.GetUtcNow();
        }
    }

    public (int Pending, int Published) OutboxStats()
    {
        lock (_transaction)
        {
            return (_outbox.Count(m => m.PublishedAtUtc is null), _outbox.Count(m => m.PublishedAtUtc is not null));
        }
    }
}
