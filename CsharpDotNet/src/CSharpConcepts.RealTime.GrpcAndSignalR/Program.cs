// =====================================================================================
// CSharpConcepts.RealTime.GrpcAndSignalR
//   - gRPC inventory service (all four call types) on an HTTP/2 endpoint  : http://localhost:5076
//   - SignalR live order tracking hub + browser page on HTTP/1.1          : http://localhost:5075
//   - /demo/grpc-client/{sku} : calls the gRPC service through a generated, factory-managed client
//
// Why two ports? Over plain HTTP (no TLS) Kestrel cannot negotiate HTTP/2 via ALPN, so gRPC
// needs an HTTP/2-only ("prior knowledge") endpoint while browsers use HTTP/1.1. With HTTPS a
// single Http1AndHttp2 endpoint serves both.
// =====================================================================================

using CSharpConcepts.RealTime.GrpcAndSignalR.Grpc;
using CSharpConcepts.RealTime.GrpcAndSignalR.Inventory;
using CSharpConcepts.RealTime.GrpcAndSignalR.SignalR;
using Grpc.Core;

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddGrpc(options =>
{
    options.EnableDetailedErrors = builder.Environment.IsDevelopment();
    options.MaxReceiveMessageSize = 4 * 1024 * 1024;
});
builder.Services.AddSingleton<InventoryStore>();
builder.Services.AddHostedService<InventoryActivitySimulator>();

builder.Services.AddSignalR(options =>
{
    options.EnableDetailedErrors = builder.Environment.IsDevelopment();
    options.KeepAliveInterval = TimeSpan.FromSeconds(15);
});
builder.Services.AddSingleton<OrderTrackingStore>();
builder.Services.AddHostedService<OrderStatusSimulator>();

// Typed gRPC client via the client factory (channel reuse, DI, deadlines, interceptors).
builder.Services.AddGrpcClient<InventoryService.InventoryServiceClient>(options =>
    options.Address = new Uri(builder.Configuration["Grpc:InventoryAddress"] ?? "http://localhost:5076"));

var app = builder.Build();

app.UseDefaultFiles();
app.UseStaticFiles(); // wwwroot/index.html = SignalR order tracking demo page

app.MapGrpcService<InventoryGrpcService>();
app.MapHub<OrderTrackingHub>("/hubs/order-tracking");

// gRPC CLIENT usage: unary call with a deadline, then a few server-streamed updates.
app.MapGet("/demo/grpc-client/{sku}", async (string sku, InventoryService.InventoryServiceClient client, CancellationToken cancellationToken) =>
{
    try
    {
        var level = await client.GetStockLevelAsync(new StockLevelRequest { Sku = sku }, deadline: DateTime.UtcNow.AddSeconds(2), cancellationToken: cancellationToken);

        var reservation = client.ReserveStock(cancellationToken: cancellationToken);
        await reservation.RequestStream.WriteAsync(new ReserveStockRequest { OrderId = "ORD-DEMO", Sku = sku, Quantity = 1 }, cancellationToken);
        await reservation.RequestStream.WriteAsync(new ReserveStockRequest { OrderId = "ORD-DEMO", Sku = "UNKNOWN-SKU", Quantity = 1 }, cancellationToken);
        await reservation.RequestStream.CompleteAsync();
        var summary = await reservation;

        var streamed = new List<string>();
        using var watchCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        watchCts.CancelAfter(TimeSpan.FromSeconds(4));
        using var watch = client.WatchStockLevels(new WatchStockRequest(), cancellationToken: watchCts.Token);
        try
        {
            await foreach (var update in watch.ResponseStream.ReadAllAsync(watchCts.Token))
            {
                streamed.Add($"{update.Sku}: {update.Available} available");
                if (streamed.Count >= 6) break;
            }
        }
        catch (RpcException ex) when (ex.StatusCode == StatusCode.Cancelled)
        {
            // stopped watching after 4 s - expected
        }

        return Results.Ok(new
        {
            unary = new { level.Sku, level.Available, level.Reserved, updatedAt = level.UpdatedAt.ToDateTime() },
            clientStreaming = new { summary.LinesReserved, summary.LinesRejected, rejected = summary.RejectedSkus },
            serverStreaming = streamed,
        });
    }
    catch (RpcException ex) when (ex.StatusCode == StatusCode.NotFound)
    {
        return Results.NotFound(new { error = ex.Status.Detail });
    }
});

app.Run();
