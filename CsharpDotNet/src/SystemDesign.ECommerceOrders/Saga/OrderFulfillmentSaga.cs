// =====================================================================================
// ORCHESTRATED SAGA: the coordinator consumes events and drives the next step, running
// compensations when a step fails.
//
//   OrderPlaced          -> reserve inventory  -> InventoryReserved | InventoryReservationFailed
//   InventoryReserved    -> mark order, charge  -> PaymentSucceeded  | PaymentFailed
//   PaymentSucceeded     -> mark paid, ship     -> ShipmentCreated
//   ShipmentCreated      -> mark shipped, commit stock
//   InventoryReservationFailed -> cancel order
//   PaymentFailed        -> cancel order (OrderCancelled carries "release inventory")
//   OrderCancelled       -> COMPENSATE: release inventory, refund payment if captured
//
// IDEMPOTENT CONSUMER (inbox pattern): processed MessageIds are remembered, so the duplicate
// deliveries injected by the bus are detected and skipped. Downstream calls are idempotent too.
// In this single process the services publish their result events directly; across services they
// would write their own outbox.
// =====================================================================================

using System.Collections.Concurrent;
using SystemDesign.ECommerceOrders.Domain;
using SystemDesign.ECommerceOrders.Messaging;
using SystemDesign.ECommerceOrders.Persistence;
using SystemDesign.ECommerceOrders.Services;

namespace SystemDesign.ECommerceOrders.Saga;

public sealed class SagaMetrics
{
    private int _duplicatesSkipped;
    private int _compensations;

    public int DuplicatesSkipped => _duplicatesSkipped;

    public int Compensations => _compensations;

    public void DuplicateSkipped() => Interlocked.Increment(ref _duplicatesSkipped);

    public void CompensationRun() => Interlocked.Increment(ref _compensations);
}

public sealed class OrderFulfillmentSaga(
    InMemoryMessageBus bus,
    OrderStore orders,
    InventoryService inventory,
    PaymentService payments,
    ShippingService shipping,
    SagaMetrics metrics,
    TimeProvider timeProvider,
    ILogger<OrderFulfillmentSaga> logger) : BackgroundService
{
    private readonly ConcurrentDictionary<Guid, bool> _processedMessages = new(); // the "inbox"

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await foreach (var message in bus.Reader.ReadAllAsync(stoppingToken))
        {
            if (!_processedMessages.TryAdd(message.MessageId, true))
            {
                metrics.DuplicateSkipped();
                logger.LogDebug("Duplicate delivery of {Type} {MessageId} skipped", message.GetType().Name, message.MessageId);
                continue;
            }

            try
            {
                await HandleAsync(message, stoppingToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // Production: retry with backoff, then dead-letter queue + alert.
                logger.LogError(ex, "Saga step {Type} failed for order {OrderId}", message.GetType().Name, message.OrderId);
                _processedMessages.TryRemove(message.MessageId, out _);
            }
        }
    }

    private async Task HandleAsync(IntegrationEvent message, CancellationToken cancellationToken)
    {
        var now = timeProvider.GetUtcNow();
        switch (message)
        {
            case OrderPlaced placed:
                if (inventory.TryReserve(placed.OrderId, placed.Lines, out var reason))
                {
                    await bus.PublishAsync(new InventoryReserved(placed.OrderId), cancellationToken);
                }
                else
                {
                    await bus.PublishAsync(new InventoryReservationFailed(placed.OrderId, reason), cancellationToken);
                }

                break;

            case InventoryReserved reserved:
                var order = Update(reserved.OrderId, o => o.MarkInventoryReserved(now));
                var (success, referenceOrReason) = await payments.ChargeAsync(order.Id, order.Total, order.PaymentMethod, cancellationToken);
                await bus.PublishAsync(success
                    ? new PaymentSucceeded(order.Id, referenceOrReason)
                    : new PaymentFailed(order.Id, referenceOrReason), cancellationToken);
                break;

            case PaymentSucceeded paid:
                Update(paid.OrderId, o => o.MarkPaid(paid.PaymentReference, now));
                var tracking = await shipping.CreateShipmentAsync(paid.OrderId, cancellationToken);
                await bus.PublishAsync(new ShipmentCreated(paid.OrderId, tracking), cancellationToken);
                break;

            case ShipmentCreated shipped:
                Update(shipped.OrderId, o => o.MarkShipped(shipped.TrackingNumber, now));
                inventory.Commit(shipped.OrderId);
                break;

            case InventoryReservationFailed failed:
                Update(failed.OrderId, o => o.Cancel($"Inventory unavailable: {failed.Reason}", now));
                break;

            case PaymentFailed failed:
                Update(failed.OrderId, o => o.Cancel($"Payment failed: {failed.Reason}", now));
                break;

            case OrderCancelled cancelled:
                // COMPENSATING ACTIONS - each is idempotent.
                if (cancelled.ReleaseInventory)
                {
                    inventory.Release(cancelled.OrderId);
                }

                if (cancelled.RefundPayment is { } paymentReference)
                {
                    payments.Refund(paymentReference, cancelled.Lines.Sum(l => l.LineTotal));
                }

                metrics.CompensationRun();
                logger.LogInformation("Order {OrderId} compensated: {Reason}", cancelled.OrderId, cancelled.Reason);
                break;
        }
    }

    /// <summary>Load -> mutate via the aggregate -> save (with outbox + optimistic concurrency).</summary>
    private Order Update(Guid orderId, Action<Order> change) => orders.Update(orderId, change);
}
