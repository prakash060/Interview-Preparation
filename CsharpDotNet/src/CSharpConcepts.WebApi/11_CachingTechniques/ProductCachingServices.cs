// =====================================================================================
// REAL-TIME SCENARIO: Flash sale on the product catalog
// -------------------------------------------------------------------------------------
// During a flash sale the product-detail and price endpoints receive 50x normal traffic. The
// catalog database (150 ms per read here) would melt. We layer several caching techniques:
//
//  1. IMemoryCache (in-process, cache-aside)  : product details per instance; size-limited,
//     absolute + sliding expiry, stampede protection with a per-key SemaphoreSlim.
//  2. HybridCache (.NET 9+)                    : L1 in-memory + optional L2 distributed (Redis),
//     built-in stampede protection, TAG-based invalidation (e.g. all "category:electronics").
//  3. IDistributedCache                        : shopping carts shared by ALL instances behind
//     the load balancer (in-memory here; swap for Redis with AddStackExchangeRedisCache).
//  4. Output caching (server-side response cache) : whole HTTP responses for anonymous
//     catalog listing, varied by query, evicted by tag when a price changes.
//  5. HTTP caching (ETag / Cache-Control / 304)   : lets browsers & CDNs skip downloading
//     unchanged product details.
//
// Interview talking points:
//   - Cache-aside vs read-through vs write-through vs write-behind.
//   - Invalidation strategies: TTL, explicit eviction, tags, versioned keys, events.
//   - Cache stampede / thundering herd, cache penetration (cache "not found" too),
//     hot keys, consistency vs freshness trade-offs, multi-tenant key prefixes.
//   - In-memory caches are per-instance -> stale across a farm; use distributed or HybridCache.
// =====================================================================================

using System.Collections.Concurrent;
using System.Text.Json;
using CSharpConcepts.WebApi.SharedDomain;
using Microsoft.Extensions.Caching.Distributed;
using Microsoft.Extensions.Caching.Hybrid;
using Microsoft.Extensions.Caching.Memory;

namespace CSharpConcepts.WebApi.CachingTechniques;

/// <summary>(1) Cache-aside with IMemoryCache + per-key lock to prevent a stampede.</summary>
public sealed class ProductMemoryCacheService(IMemoryCache cache, ProductCatalog catalog, ILogger<ProductMemoryCacheService> logger)
{
    private static readonly ConcurrentDictionary<string, SemaphoreSlim> KeyLocks = new();

    public async Task<(Product? Product, bool FromCache)> GetProductAsync(string sku, CancellationToken cancellationToken)
    {
        var key = $"product:{sku}";
        if (cache.TryGetValue(key, out Product? cached))
        {
            return (cached, true);
        }

        var keyLock = KeyLocks.GetOrAdd(key, _ => new SemaphoreSlim(1, 1));
        await keyLock.WaitAsync(cancellationToken);
        try
        {
            // Double-check: another request may have populated it while we waited.
            if (cache.TryGetValue(key, out cached))
            {
                return (cached, true);
            }

            var product = await catalog.FindAsync(sku, cancellationToken);
            cache.Set(key, product, new MemoryCacheEntryOptions
            {
                AbsoluteExpirationRelativeToNow = TimeSpan.FromMinutes(5), // hard upper bound on staleness
                SlidingExpiration = TimeSpan.FromMinutes(1),               // evict cold items early
                Size = 1,                                                 // required when SizeLimit is set
                Priority = CacheItemPriority.Normal,
            }.RegisterPostEvictionCallback((evictedKey, _, reason, _) =>
                logger.LogDebug("Evicted {Key} because {Reason}", evictedKey, reason)));

            // NOTE: caching null too (negative caching) protects the DB from "cache penetration".
            return (product, false);
        }
        finally
        {
            keyLock.Release();
        }
    }

    public void Invalidate(string sku) => cache.Remove($"product:{sku}");
}

/// <summary>(2) HybridCache: stampede protection + tag invalidation out of the box.</summary>
public sealed class CategoryListingHybridCacheService(HybridCache cache, ProductCatalog catalog)
{
    public async Task<IReadOnlyList<Product>> GetCategoryAsync(string category, CancellationToken cancellationToken) =>
        await cache.GetOrCreateAsync(
            $"category:{category.ToLowerInvariant()}",
            async token => await catalog.ListAsync(category, token),
            new HybridCacheEntryOptions { Expiration = TimeSpan.FromMinutes(10), LocalCacheExpiration = TimeSpan.FromMinutes(2) },
            tags: [$"category:{category.ToLowerInvariant()}", "catalog"],
            cancellationToken: cancellationToken);

    public ValueTask InvalidateCategoryAsync(string category, CancellationToken cancellationToken) =>
        cache.RemoveByTagAsync($"category:{category.ToLowerInvariant()}", cancellationToken);
}

public sealed record CartItem(string Sku, int Quantity);

/// <summary>(3) Distributed cache for state shared across instances (shopping carts).</summary>
public sealed class ShoppingCartStore(IDistributedCache cache)
{
    private static readonly DistributedCacheEntryOptions CartLifetime = new() { SlidingExpiration = TimeSpan.FromDays(3) };

    public async Task<IReadOnlyList<CartItem>> GetAsync(string tenantId, string cartId, CancellationToken cancellationToken)
    {
        var json = await cache.GetStringAsync(Key(tenantId, cartId), cancellationToken);
        return json is null ? [] : JsonSerializer.Deserialize<List<CartItem>>(json) ?? [];
    }

    public async Task<IReadOnlyList<CartItem>> AddAsync(string tenantId, string cartId, CartItem item, CancellationToken cancellationToken)
    {
        var items = (await GetAsync(tenantId, cartId, cancellationToken)).ToList();
        var existing = items.FindIndex(i => i.Sku == item.Sku);
        if (existing >= 0)
        {
            items[existing] = items[existing] with { Quantity = items[existing].Quantity + item.Quantity };
        }
        else
        {
            items.Add(item);
        }

        await cache.SetStringAsync(Key(tenantId, cartId), JsonSerializer.Serialize(items), CartLifetime, cancellationToken);
        return items;
    }

    // Tenant prefix in the key: one tenant can never read another tenant's cart.
    private static string Key(string tenantId, string cartId) => $"cart:{tenantId}:{cartId}";
}
