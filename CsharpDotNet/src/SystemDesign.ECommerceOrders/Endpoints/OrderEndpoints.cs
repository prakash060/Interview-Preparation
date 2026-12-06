using SystemDesign.ECommerceOrders.Domain;
using SystemDesign.ECommerceOrders.Idempotency;
using SystemDesign.ECommerceOrders.Persistence;
using SystemDesign.ECommerceOrders.Saga;
using SystemDesign.ECommerceOrders.Services;

namespace SystemDesign.ECommerceOrders.Endpoints;

public sealed record PlaceOrderLine(string Sku, int Quantity);

public sealed record PlaceOrderRequest(string CustomerId, IReadOnlyList<PlaceOrderLine> Lines, string PaymentMethod);

public sealed record OrderAcceptedResponse(Guid OrderId, string Status, decimal Total, string StatusUrl);

public sealed record OrderDetailsResponse(Guid OrderId, string Status, decimal Total, int Version, string? PaymentReference, string? TrackingNumber, IReadOnlyList<StatusChange> History);

public static class OrderEndpoints
{
    // Price list stands in for the Catalog service (synchronous query at checkout).
    private static readonly Dictionary<string, decimal> Prices = new(StringComparer.OrdinalIgnoreCase)
    {
        ["LAP-1001"] = 89_999m,
        ["PHN-2001"] = 54_999m,
        ["BOK-3001"] = 1_299m,
    };

    public static IEndpointRouteBuilder MapOrderEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/orders");

        // 202 Accepted: the saga completes asynchronously; the client polls the status URL.
        group.MapPost("/", (PlaceOrderRequest request, OrderStore orders, TimeProvider timeProvider, HttpContext http) =>
            {
                if (request.Lines is not { Count: > 0 } || request.Lines.Any(l => l.Quantity is < 1 or > 100 || !Prices.ContainsKey(l.Sku)))
                {
                    return Results.ValidationProblem(new Dictionary<string, string[]> { ["lines"] = ["1-100 units of known SKUs per line are required."] });
                }

                var lines = request.Lines.Select(l => new OrderLine(l.Sku.ToUpperInvariant(), l.Quantity, Prices[l.Sku])).ToList();
                var order = Order.Place(request.CustomerId, lines, request.PaymentMethod, timeProvider.GetUtcNow());
                orders.Save(order); // order + OrderPlaced outbox row in ONE transaction

                var statusUrl = $"/api/orders/{order.Id}";
                http.Response.Headers.Location = statusUrl;
                return Results.Json(new OrderAcceptedResponse(order.Id, order.Status.ToString(), order.Total, statusUrl), statusCode: StatusCodes.Status202Accepted);
            })
            .AddEndpointFilter<IdempotencyFilter<PlaceOrderRequest>>();

        group.MapGet("/{orderId:guid}", (Guid orderId, OrderStore orders) =>
            orders.Find(orderId) is { } order
                ? Results.Ok(new OrderDetailsResponse(order.Id, order.Status.ToString(), order.Total, order.Version, order.PaymentReference, order.TrackingNumber, order.History))
                : Results.NotFound());

        group.MapPost("/{orderId:guid}/cancel", (Guid orderId, OrderStore orders, TimeProvider timeProvider) =>
        {
            try
            {
                var order = orders.Update(orderId, o => o.Cancel("Cancelled by customer", timeProvider.GetUtcNow()));
                return Results.Ok(new { order.Id, Status = order.Status.ToString() });
            }
            catch (KeyNotFoundException)
            {
                return Results.NotFound();
            }
            catch (InvalidOrderTransitionException ex)
            {
                return Results.Problem(title: "Order can no longer be cancelled", detail: ex.Message, statusCode: StatusCodes.Status409Conflict);
            }
        });

        app.MapGet("/api/inventory", (InventoryService inventory) => Results.Ok(inventory.Snapshot()));

        app.MapGet("/api/diagnostics", (OrderStore orders, SagaMetrics metrics, PaymentService payments) =>
        {
            var (pending, published) = orders.OutboxStats();
            return Results.Ok(new
            {
                outbox = new { pending, published },
                saga = new { metrics.DuplicatesSkipped, metrics.Compensations },
                refunds = payments.RefundCount,
            });
        });

        return app;
    }
}
