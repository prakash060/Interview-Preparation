// =====================================================================================
// gRPC server implementation of inventory.v1.InventoryService (see Protos/inventory.proto).
//
// Interview talking points:
//   - gRPC vs REST: binary Protobuf + HTTP/2 -> smaller, faster, streaming, contract-first,
//     generated clients. REST/JSON is better for browsers/public APIs (gRPC-Web or JSON
//     transcoding bridges the gap).
//   - Errors: throw RpcException with a StatusCode (NotFound, InvalidArgument,
//     FailedPrecondition...) - never leak exception details.
//   - Deadlines: clients SHOULD set one; the server observes context.CancellationToken.
//   - Streaming calls must honour cancellation and finish cleanly.
//   - Load balancing: HTTP/2 connections are long-lived -> use client-side LB or an L7 proxy.
// =====================================================================================

using CSharpConcepts.RealTime.GrpcAndSignalR.Inventory;
using Grpc.Core;

namespace CSharpConcepts.RealTime.GrpcAndSignalR.Grpc;

public sealed class InventoryGrpcService(InventoryStore store, ILogger<InventoryGrpcService> logger) : InventoryService.InventoryServiceBase
{
    // UNARY
    public override Task<StockLevelReply> GetStockLevel(StockLevelRequest request, ServerCallContext context)
    {
        if (string.IsNullOrWhiteSpace(request.Sku))
        {
            throw new RpcException(new Status(StatusCode.InvalidArgument, "sku is required"));
        }

        return Task.FromResult(store.Get(request.Sku) ?? throw new RpcException(new Status(StatusCode.NotFound, $"SKU '{request.Sku}' not found")));
    }

    // SERVER STREAMING: push every change for the requested SKUs until the client cancels.
    public override async Task WatchStockLevels(WatchStockRequest request, IServerStreamWriter<StockLevelReply> responseStream, ServerCallContext context)
    {
        var watched = request.Skus.Count == 0 ? null : request.Skus.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var (reader, subscription) = store.Subscribe();
        using (subscription)
        {
            // Send the current snapshot first so the client has an initial state.
            foreach (var sku in watched ?? store.Skus.ToHashSet())
            {
                if (store.Get(sku) is { } snapshot)
                {
                    await responseStream.WriteAsync(snapshot, context.CancellationToken);
                }
            }

            try
            {
                await foreach (var change in reader.ReadAllAsync(context.CancellationToken))
                {
                    if (watched is null || watched.Contains(change.Sku))
                    {
                        await responseStream.WriteAsync(change, context.CancellationToken);
                    }
                }
            }
            catch (OperationCanceledException)
            {
                logger.LogInformation("Stock watcher {Peer} disconnected", context.Peer);
            }
        }
    }

    // CLIENT STREAMING: receive all order lines, reply once with a summary.
    public override async Task<ReserveStockSummary> ReserveStock(IAsyncStreamReader<ReserveStockRequest> requestStream, ServerCallContext context)
    {
        var summary = new ReserveStockSummary();
        await foreach (var line in requestStream.ReadAllAsync(context.CancellationToken))
        {
            if (line.Quantity > 0 && store.Adjust(line.Sku, -line.Quantity, reservedDelta: line.Quantity) is not null)
            {
                summary.LinesReserved++;
            }
            else
            {
                summary.LinesRejected++;
                summary.RejectedSkus.Add(line.Sku);
            }
        }

        return summary;
    }

    // BIDIRECTIONAL: warehouse scanner sends adjustments, gets each resulting level back.
    public override async Task SyncWarehouse(IAsyncStreamReader<StockAdjustment> requestStream, IServerStreamWriter<StockLevelReply> responseStream, ServerCallContext context)
    {
        await foreach (var adjustment in requestStream.ReadAllAsync(context.CancellationToken))
        {
            var updated = store.Adjust(adjustment.Sku, adjustment.Delta)
                ?? throw new RpcException(new Status(StatusCode.FailedPrecondition, $"Adjustment rejected for '{adjustment.Sku}' ({adjustment.Reason})"));
            await responseStream.WriteAsync(updated, context.CancellationToken);
        }
    }
}
