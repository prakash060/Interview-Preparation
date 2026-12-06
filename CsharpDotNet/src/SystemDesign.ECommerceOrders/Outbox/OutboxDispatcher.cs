// =====================================================================================
// Outbox relay: polls unpublished outbox rows and publishes them to the broker, then marks
// them as published. If publishing fails (broker down) the row stays and is retried -> the
// event is delayed, never lost. Because "publish succeeded but mark failed" can happen,
// delivery is AT-LEAST-ONCE and consumers must be idempotent.
// Production alternatives: CDC (Debezium) tailing the outbox table, or a library such as
// MassTransit / NServiceBus / Wolverine that implements outbox + inbox for you.
// =====================================================================================

using System.Text.Json;
using SystemDesign.ECommerceOrders.Domain;
using SystemDesign.ECommerceOrders.Messaging;
using SystemDesign.ECommerceOrders.Persistence;

namespace SystemDesign.ECommerceOrders.Outbox;

public sealed class OutboxDispatcher(OrderStore store, IMessageBus bus, ILogger<OutboxDispatcher> logger) : BackgroundService
{
    private static readonly Dictionary<string, Type> EventTypes = typeof(IntegrationEvent).Assembly.GetTypes()
        .Where(t => t.IsSubclassOf(typeof(IntegrationEvent)) && !t.IsAbstract)
        .ToDictionary(t => t.Name);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(200));
        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            foreach (var message in store.GetUnpublished(batchSize: 100))
            {
                try
                {
                    var @event = (IntegrationEvent)JsonSerializer.Deserialize(message.Payload, EventTypes[message.EventType])!;
                    await bus.PublishAsync(@event, stoppingToken);
                    store.MarkPublished(message.Id);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    message.PublishAttempts++;
                    logger.LogWarning(ex, "Publishing outbox message {MessageId} failed (attempt {Attempt}); will retry", message.Id, message.PublishAttempts);
                    break; // keep ordering: retry this message first on the next tick
                }
            }
        }
    }
}
