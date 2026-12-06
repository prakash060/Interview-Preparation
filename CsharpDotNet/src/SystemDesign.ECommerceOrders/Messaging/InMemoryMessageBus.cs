// =====================================================================================
// Stand-in for Kafka / Azure Service Bus / RabbitMQ. Semantics modelled on a real broker:
//   - asynchronous, decoupled publish/consume
//   - AT-LEAST-ONCE: to prove consumers are idempotent, the bus occasionally redelivers a
//     message (configurable duplicate rate) - exactly what happens after consumer crashes or
//     lost acknowledgements in production.
// =====================================================================================

using System.Threading.Channels;
using SystemDesign.ECommerceOrders.Domain;

namespace SystemDesign.ECommerceOrders.Messaging;

public interface IMessageBus
{
    ValueTask PublishAsync(IntegrationEvent message, CancellationToken cancellationToken);
}

public sealed class InMemoryMessageBus(IConfiguration configuration) : IMessageBus
{
    private readonly Channel<IntegrationEvent> _channel = Channel.CreateUnbounded<IntegrationEvent>(new UnboundedChannelOptions { SingleReader = true });
    private readonly double _duplicateDeliveryRate = configuration.GetValue("Messaging:DuplicateDeliveryRate", 0.2);

    public ChannelReader<IntegrationEvent> Reader => _channel.Reader;

    public async ValueTask PublishAsync(IntegrationEvent message, CancellationToken cancellationToken)
    {
        await _channel.Writer.WriteAsync(message, cancellationToken);
        if (Random.Shared.NextDouble() < _duplicateDeliveryRate)
        {
            await _channel.Writer.WriteAsync(message, cancellationToken); // simulated redelivery
        }
    }
}
