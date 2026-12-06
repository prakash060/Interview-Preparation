// =====================================================================================
// Order aggregate: the ONLY place that decides which status transitions are legal.
// Every state change appends to the history timeline and raises a domain event that the
// persistence layer turns into an outbox message in the same "transaction".
// =====================================================================================

namespace SystemDesign.ECommerceOrders.Domain;

public enum OrderStatus
{
    Pending,
    InventoryReserved,
    Paid,
    Shipped,
    Delivered,
    Cancelled,
}

public sealed record OrderLine(string Sku, int Quantity, decimal UnitPrice)
{
    public decimal LineTotal => Quantity * UnitPrice;
}

public sealed record StatusChange(OrderStatus Status, string Reason, DateTimeOffset AtUtc);

public sealed class InvalidOrderTransitionException(Guid orderId, OrderStatus from, OrderStatus to)
    : InvalidOperationException($"Order {orderId} cannot move from {from} to {to}.");

public sealed class Order
{
    private static readonly Dictionary<OrderStatus, OrderStatus[]> AllowedTransitions = new()
    {
        [OrderStatus.Pending] = [OrderStatus.InventoryReserved, OrderStatus.Cancelled],
        [OrderStatus.InventoryReserved] = [OrderStatus.Paid, OrderStatus.Cancelled],
        [OrderStatus.Paid] = [OrderStatus.Shipped, OrderStatus.Cancelled],
        [OrderStatus.Shipped] = [OrderStatus.Delivered],
        [OrderStatus.Delivered] = [],
        [OrderStatus.Cancelled] = [],
    };

    private readonly List<StatusChange> _history = [];
    private readonly List<IntegrationEvent> _pendingEvents = [];

    private Order(Guid id, string customerId, IReadOnlyList<OrderLine> lines, string paymentMethod, DateTimeOffset now)
    {
        Id = id;
        CustomerId = customerId;
        Lines = lines;
        PaymentMethod = paymentMethod;
        CreatedAtUtc = now;
        Status = OrderStatus.Pending;
        _history.Add(new StatusChange(OrderStatus.Pending, "Order placed", now));
    }

    public Guid Id { get; }

    public string CustomerId { get; }

    public IReadOnlyList<OrderLine> Lines { get; }

    public string PaymentMethod { get; }

    public DateTimeOffset CreatedAtUtc { get; }

    public OrderStatus Status { get; private set; }

    /// <summary>Optimistic concurrency token - incremented on every successful save.</summary>
    public int Version { get; internal set; }

    public string? PaymentReference { get; private set; }

    public string? TrackingNumber { get; private set; }

    public decimal Total => Lines.Sum(l => l.LineTotal);

    public IReadOnlyList<StatusChange> History => _history;

    public static Order Place(string customerId, IReadOnlyList<OrderLine> lines, string paymentMethod, DateTimeOffset now)
    {
        if (lines.Count == 0)
        {
            throw new ArgumentException("An order needs at least one line.", nameof(lines));
        }

        var order = new Order(Guid.NewGuid(), customerId, lines, paymentMethod, now);
        order._pendingEvents.Add(new OrderPlaced(order.Id, [.. lines], order.Total, paymentMethod));
        return order;
    }

    public void MarkInventoryReserved(DateTimeOffset now) => TransitionTo(OrderStatus.InventoryReserved, "Inventory reserved", now);

    public void MarkPaid(string paymentReference, DateTimeOffset now)
    {
        TransitionTo(OrderStatus.Paid, $"Payment captured ({paymentReference})", now);
        PaymentReference = paymentReference;
    }

    public void MarkShipped(string trackingNumber, DateTimeOffset now)
    {
        TransitionTo(OrderStatus.Shipped, $"Shipped with tracking {trackingNumber}", now);
        TrackingNumber = trackingNumber;
    }

    public void Cancel(string reason, DateTimeOffset now)
    {
        var wasPaid = Status == OrderStatus.Paid;
        var hadReservation = Status is OrderStatus.InventoryReserved or OrderStatus.Paid;
        TransitionTo(OrderStatus.Cancelled, reason, now);
        _pendingEvents.Add(new OrderCancelled(Id, [.. Lines], reason, RefundPayment: wasPaid ? PaymentReference : null, ReleaseInventory: hadReservation));
    }

    public IReadOnlyList<IntegrationEvent> DequeueEvents()
    {
        var events = _pendingEvents.ToList();
        _pendingEvents.Clear();
        return events;
    }

    private void TransitionTo(OrderStatus target, string reason, DateTimeOffset now)
    {
        if (!AllowedTransitions[Status].Contains(target))
        {
            throw new InvalidOrderTransitionException(Id, Status, target);
        }

        Status = target;
        _history.Add(new StatusChange(target, reason, now));
    }
}
