// =====================================================================================
// REAL-TIME SCENARIO: Month-end order export & catalog API under heavy load
// -------------------------------------------------------------------------------------
// API-level performance techniques (CPU/memory micro-optimisations live in the
// LanguageAndRuntime project, 14_PerformanceTuning):
//   1. Response compression (Brotli/Gzip) - large JSON payloads shrink 5-10x.
//   2. Streaming with IAsyncEnumerable - export 50,000 orders without materialising a giant
//      List in memory; the client receives data as it is produced (low TTFB, flat memory).
//   3. Keyset (seek) pagination instead of OFFSET/Skip for deep pages (O(1) vs O(n)).
//   4. Async all the way + CancellationToken: abandoned requests stop consuming resources.
//   5. Caching (11_CachingTechniques), output caching, ETags; rate limiting protects capacity.
//   6. Data access (talking points): avoid N+1 (Include/projection), AsNoTracking for reads,
//      compiled queries, proper indexes, batch writes, connection pooling.
//   7. Hosting: Server GC/DATAS, ReadyToRun/Native AOT for startup, Kestrel limits,
//      HTTP/2/3, IHttpClientFactory (socket reuse), object pooling (ObjectPool<T>).
// =====================================================================================

using System.IO.Compression;
using System.Runtime.CompilerServices;
using CSharpConcepts.WebApi.SharedDomain;
using Microsoft.AspNetCore.ResponseCompression;

namespace CSharpConcepts.WebApi.PerformanceTuning;

public sealed record OrderExportRow(Guid OrderId, string TenantId, string CustomerId, decimal Total, DateTimeOffset CreatedAtUtc);

public sealed record KeysetPage<T>(IReadOnlyList<T> Items, string? NextCursor);

public static class ApiPerformanceTuning
{
    public static IServiceCollection AddApiPerformanceFeatures(this IServiceCollection services)
    {
        services.AddResponseCompression(options =>
        {
            options.EnableForHttps = true; // review BREACH risk for responses mixing secrets + user input
            options.Providers.Add<BrotliCompressionProvider>();
            options.Providers.Add<GzipCompressionProvider>();
            options.MimeTypes = ResponseCompressionDefaults.MimeTypes.Concat(["application/problem+json"]);
        });
        services.Configure<BrotliCompressionProviderOptions>(o => o.Level = CompressionLevel.Fastest);
        services.Configure<GzipCompressionProviderOptions>(o => o.Level = CompressionLevel.Fastest);
        return services;
    }

    public static IEndpointRouteBuilder MapPerformanceEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/performance").WithTags("Performance tuning");

        // Streaming JSON array: memory stays flat regardless of row count.
        group.MapGet("/orders/export-stream", (OrderRepository orders, CancellationToken cancellationToken) =>
            StreamOrdersAsync(orders, cancellationToken));

        // Keyset pagination: "give me 100 orders after cursor (CreatedAt, Id)".
        // The Id tie-breaker keeps paging correct when several orders share a timestamp.
        // SQL equivalent: WHERE (CreatedAt, Id) > (@createdAt, @id) ORDER BY CreatedAt, Id  -- indexed
        group.MapGet("/orders", (OrderRepository orders, string? cursor, int pageSize = 100) =>
        {
            pageSize = Math.Clamp(pageSize, 1, 500);
            var (afterTicks, afterId) = ParseCursor(cursor);
            var page = orders.All()
                .Where(o => o.CreatedAtUtc.UtcTicks > afterTicks || (o.CreatedAtUtc.UtcTicks == afterTicks && o.Id.CompareTo(afterId) > 0))
                .Take(pageSize)
                .Select(o => new OrderExportRow(o.Id, o.TenantId, o.CustomerId, o.Total, o.CreatedAtUtc))
                .ToList();
            var next = page.Count == pageSize ? $"{page[^1].CreatedAtUtc.UtcTicks}_{page[^1].OrderId:N}" : null;
            return Results.Ok(new KeysetPage<OrderExportRow>(page, next));
        });

        return app;
    }

    private static (long Ticks, Guid Id) ParseCursor(string? cursor)
    {
        var parts = cursor?.Split('_');
        return parts is [var ticks, var id] && long.TryParse(ticks, out var parsedTicks) && Guid.TryParse(id, out var parsedId)
            ? (parsedTicks, parsedId)
            : (long.MinValue, Guid.Empty);
    }

    private static async IAsyncEnumerable<OrderExportRow> StreamOrdersAsync(OrderRepository orders, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        var count = 0;
        foreach (var order in orders.All())
        {
            cancellationToken.ThrowIfCancellationRequested();
            yield return new OrderExportRow(order.Id, order.TenantId, order.CustomerId, order.Total, order.CreatedAtUtc);
            if (++count % 1_000 == 0)
            {
                await Task.Yield(); // simulate reading the next DB batch
            }
        }
    }
}
