// =====================================================================================
// Integration events exchanged between services through the broker. Each carries a unique
// MessageId so consumers can de-duplicate (at-least-once delivery => idempotent consumers).
// =====================================================================================

namespace SystemDesign.ECommerceOrders.Domain;

public abstract record IntegrationEvent
{
    public Guid MessageId { get; init; } = Guid.NewGuid();

    public DateTimeOffset OccurredAtUtc { get; init; } = DateTimeOffset.UtcNow;

    public abstract Guid OrderId { get; }
}

// Order service
public sealed record OrderPlaced(Guid OrderId, OrderLine[] Lines, decimal Total, string PaymentMethod) : IntegrationEvent
{
    public override Guid OrderId { get; } = OrderId;
}

public sealed record OrderCancelled(Guid OrderId, OrderLine[] Lines, string Reason, string? RefundPayment, bool ReleaseInventory) : IntegrationEvent
{
    public override Guid OrderId { get; } = OrderId;
}

// Inventory service
public sealed record InventoryReserved(Guid OrderId) : IntegrationEvent
{
    public override Guid OrderId { get; } = OrderId;
}

public sealed record InventoryReservationFailed(Guid OrderId, string Reason) : IntegrationEvent
{
    public override Guid OrderId { get; } = OrderId;
}

// Payment service
public sealed record PaymentSucceeded(Guid OrderId, string PaymentReference) : IntegrationEvent
{
    public override Guid OrderId { get; } = OrderId;
}

public sealed record PaymentFailed(Guid OrderId, string Reason) : IntegrationEvent
{
    public override Guid OrderId { get; } = OrderId;
}

// Shipping service
public sealed record ShipmentCreated(Guid OrderId, string TrackingNumber) : IntegrationEvent
{
    public override Guid OrderId { get; } = OrderId;
}
