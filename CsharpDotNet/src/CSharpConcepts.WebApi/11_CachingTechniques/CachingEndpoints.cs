using System.Diagnostics;
using CSharpConcepts.WebApi.Authentication;
using CSharpConcepts.WebApi.CustomMiddleware;
using CSharpConcepts.WebApi.SharedDomain;
using Microsoft.AspNetCore.OutputCaching;
using Microsoft.Net.Http.Headers;

namespace CSharpConcepts.WebApi.CachingTechniques;

public static class CachingEndpoints
{
    public const string CatalogOutputCachePolicy = "CatalogListing";
    public const string CatalogTag = "catalog";

    public static IServiceCollection AddCachingTechniques(this IServiceCollection services)
    {
        services.AddMemoryCache(options => options.SizeLimit = 10_000); // entries, since each has Size = 1
        services.AddDistributedMemoryCache(); // production: services.AddStackExchangeRedisCache(o => o.Configuration = "...")
        services.AddHybridCache(options =>
        {
            options.MaximumPayloadBytes = 1024 * 1024;
            options.DefaultEntryOptions = new() { Expiration = TimeSpan.FromMinutes(5) };
        });

        services.AddOutputCache(options =>
        {
            // No AddBasePolicy on purpose: a base policy applies to EVERY GET endpoint, which would
            // silently cache personalised or diagnostic responses. Opt in per endpoint instead.
            options.AddPolicy(CatalogOutputCachePolicy, policy => policy
                .Expire(TimeSpan.FromSeconds(60))
                .SetVaryByQuery("category")
                .SetVaryByHeader(TenantResolutionMiddleware.HeaderName) // per-tenant pricing
                .Tag(CatalogTag));
        });

        services.AddSingleton<ProductMemoryCacheService>();
        services.AddSingleton<CategoryListingHybridCacheService>();
        services.AddSingleton<ShoppingCartStore>();
        return services;
    }

    public static IEndpointRouteBuilder MapCachingEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/caching").WithTags("Caching techniques");

        // (1) IMemoryCache cache-aside: 2nd call is ~0 ms instead of ~150 ms.
        group.MapGet("/memory/products/{sku}", async (string sku, ProductMemoryCacheService service, CancellationToken cancellationToken) =>
        {
            var stopwatch = Stopwatch.StartNew();
            var (product, fromCache) = await service.GetProductAsync(sku, cancellationToken);
            return product is null
                ? Results.NotFound()
                : Results.Ok(new { product, fromCache, elapsedMs = stopwatch.ElapsedMilliseconds });
        });

        // (2) HybridCache with tag invalidation.
        group.MapGet("/hybrid/categories/{category}", async (string category, CategoryListingHybridCacheService service, ProductCatalog catalog, CancellationToken cancellationToken) =>
        {
            var readsBefore = catalog.DatabaseReads;
            var products = await service.GetCategoryAsync(category, cancellationToken);
            return Results.Ok(new { category, products, databaseHit = catalog.DatabaseReads > readsBefore });
        });

        // Price change: update DB, then invalidate every cache layer that may hold the product.
        group.MapPut("/products/{sku}/price", async (string sku, decimal newPrice, ProductCatalog catalog, ProductMemoryCacheService memory,
            CategoryListingHybridCacheService hybrid, IOutputCacheStore outputCache, CancellationToken cancellationToken) =>
        {
            var updated = catalog.UpdatePrice(sku, newPrice);
            memory.Invalidate(sku);
            await hybrid.InvalidateCategoryAsync(updated.Category, cancellationToken);
            await outputCache.EvictByTagAsync(CatalogTag, cancellationToken);
            return Results.Ok(updated);
        }).RequireAuthorization(AuthPolicies.Admin);

        // (3) Distributed cache: cart survives instance restarts / works across the farm.
        group.MapPost("/carts/{cartId}/items", async (string cartId, CartItem item, ShoppingCartStore carts, TenantContext tenant, CancellationToken cancellationToken) =>
            Results.Ok(await carts.AddAsync(tenant.TenantId, cartId, item, cancellationToken)));
        group.MapGet("/carts/{cartId}", async (string cartId, ShoppingCartStore carts, TenantContext tenant, CancellationToken cancellationToken) =>
            Results.Ok(await carts.GetAsync(tenant.TenantId, cartId, cancellationToken)));

        // (4) Output caching: the whole response is cached server-side for 60 s.
        group.MapGet("/output/catalog", async (string? category, ProductCatalog catalog, CancellationToken cancellationToken) =>
            Results.Ok(new { generatedAtUtc = DateTime.UtcNow, products = await catalog.ListAsync(category, cancellationToken) }))
            .CacheOutput(CatalogOutputCachePolicy);

        // (5) HTTP caching with ETag + Cache-Control: returns 304 when the client copy is current.
        group.MapGet("/http/products/{sku}", async (string sku, HttpContext context, ProductCatalog catalog, CancellationToken cancellationToken) =>
        {
            var product = await catalog.GetRequiredAsync(sku, cancellationToken);
            var etag = new EntityTagHeaderValue($"\"{product.Sku}-{product.LastModifiedUtc.UtcTicks}\"");

            context.Response.GetTypedHeaders().ETag = etag;
            context.Response.GetTypedHeaders().CacheControl = new CacheControlHeaderValue { Public = true, MaxAge = TimeSpan.FromSeconds(30) };

            var ifNoneMatch = context.Request.GetTypedHeaders().IfNoneMatch;
            return ifNoneMatch.Any(tag => tag.Compare(etag, useStrongComparison: false))
                ? Results.StatusCode(StatusCodes.Status304NotModified)
                : Results.Ok(product);
        });

        return app;
    }
}
