// =====================================================================================
// REAL-TIME SCENARIO: Live order tracking page ("Your order is out for delivery")
// -------------------------------------------------------------------------------------
// Customers keep the order page open; the server PUSHES status changes and driver location
// the moment they happen - no polling. SignalR negotiates the best transport (WebSockets ->
// Server-Sent Events -> Long Polling) and handles reconnection.
//
// Interview talking points:
//   - Strongly typed hubs (Hub<IOrderTrackingClient>) avoid magic method-name strings.
//   - Groups: one group per order id; only watchers of that order receive its updates.
//   - Push from OUTSIDE a hub (background jobs, controllers) with IHubContext<THub, TClient>.
//   - Hubs are transient: never store state in hub fields; use a service/store.
//   - Auth: [Authorize] on the hub; browsers send the JWT as ?access_token=... for WebSockets
//     (read it in JwtBearerEvents.OnMessageReceived).
//   - Scale-out: sticky sessions + Redis backplane, or Azure SignalR Service.
//   - Streaming: hub methods can return IAsyncEnumerable<T> (server -> client streams).
// =====================================================================================

using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using Microsoft.AspNetCore.SignalR;

namespace CSharpConcepts.RealTime.GrpcAndSignalR.SignalR;

public sealed record OrderStatusUpdate(string OrderId, string Status, string Message, DateTimeOffset AtUtc);

public sealed record DriverLocation(string OrderId, double Latitude, double Longitude, int EtaMinutes);

/// <summary>Methods the SERVER can invoke on connected clients.</summary>
public interface IOrderTrackingClient
{
    Task OrderStatusChanged(OrderStatusUpdate update);

    Task DriverLocationUpdated(DriverLocation location);
}

/// <summary>Current state of tracked orders (hubs are transient, so state lives here).</summary>
public sealed class OrderTrackingStore
{
    private readonly ConcurrentDictionary<string, OrderStatusUpdate> _latest = new(StringComparer.OrdinalIgnoreCase);

    public OrderStatusUpdate Current(string orderId) =>
        _latest.GetValueOrDefault(orderId) ?? new OrderStatusUpdate(orderId, "Unknown", "No updates yet", DateTimeOffset.UtcNow);

    public void Set(OrderStatusUpdate update) => _latest[update.OrderId] = update;
}

public sealed class OrderTrackingHub(OrderTrackingStore store, ILogger<OrderTrackingHub> logger) : Hub<IOrderTrackingClient>
{
    public static string GroupFor(string orderId) => $"order:{orderId.ToUpperInvariant()}";

    // Client -> server: start watching an order.
    public async Task TrackOrder(string orderId)
    {
        await Groups.AddToGroupAsync(Context.ConnectionId, GroupFor(orderId));
        await Clients.Caller.OrderStatusChanged(store.Current(orderId)); // initial state to the caller only
    }

    public Task StopTracking(string orderId) => Groups.RemoveFromGroupAsync(Context.ConnectionId, GroupFor(orderId));

    // Server -> client STREAM: countdown of ETA minutes for the delivery widget.
    public async IAsyncEnumerable<int> EtaCountdown(int fromMinutes, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        for (var minutes = fromMinutes; minutes >= 0; minutes--)
        {
            yield return minutes;
            await Task.Delay(500, cancellationToken); // 1 "minute" = 0.5 s in the demo
        }
    }

    public override Task OnConnectedAsync()
    {
        logger.LogInformation("Tracking client connected: {ConnectionId}", Context.ConnectionId);
        return base.OnConnectedAsync();
    }

    public override Task OnDisconnectedAsync(Exception? exception)
    {
        logger.LogInformation("Tracking client disconnected: {ConnectionId} ({Reason})", Context.ConnectionId, exception?.Message ?? "closed");
        return base.OnDisconnectedAsync(exception); // group membership is cleaned up automatically
    }
}

/// <summary>Background job pushing order progress through IHubContext (outside the hub).</summary>
public sealed class OrderStatusSimulator(IHubContext<OrderTrackingHub, IOrderTrackingClient> hub, OrderTrackingStore store) : BackgroundService
{
    private static readonly string[] Stages = ["Placed", "Packed", "Shipped", "OutForDelivery", "Delivered"];
    private static readonly string[] DemoOrders = ["ORD-1001", "ORD-1002"];

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var step = 0;
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(3));
        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            foreach (var (orderId, index) in DemoOrders.Select((id, i) => (id, i)))
            {
                var stage = Stages[(step + index) % Stages.Length];
                var update = new OrderStatusUpdate(orderId, stage, $"Order {orderId} is now {stage}", DateTimeOffset.UtcNow);
                store.Set(update);
                await hub.Clients.Group(OrderTrackingHub.GroupFor(orderId)).OrderStatusChanged(update);

                if (stage == "OutForDelivery")
                {
                    await hub.Clients.Group(OrderTrackingHub.GroupFor(orderId)).DriverLocationUpdated(
                        new DriverLocation(orderId, 12.9716 + Random.Shared.NextDouble() / 100, 77.5946 + Random.Shared.NextDouble() / 100, Random.Shared.Next(5, 20)));
                }
            }

            step++;
        }
    }
}
