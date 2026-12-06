// =====================================================================================
// Storage layer: repository abstraction + in-memory "KV database" + cache decorator.
// In production: DynamoDB / Cosmos DB / Cassandra partitioned by Code, Redis in front.
// =====================================================================================

using System.Collections.Concurrent;
using Microsoft.Extensions.Caching.Memory;

namespace SystemDesign.UrlShortener.Storage;

public sealed record ShortUrl(
    string Code,
    string LongUrl,
    string LongUrlHash,
    string? OwnerId,
    bool IsCustomAlias,
    DateTimeOffset CreatedAtUtc,
    DateTimeOffset? ExpiresAtUtc)
{
    public bool IsExpired(DateTimeOffset now) => ExpiresAtUtc is { } expires && expires <= now;
}

public interface IShortUrlRepository
{
    /// <summary>Conditional insert - false if the code already exists (custom alias taken).</summary>
    Task<bool> TryAddAsync(ShortUrl shortUrl, CancellationToken cancellationToken);

    Task<ShortUrl?> GetByCodeAsync(string code, CancellationToken cancellationToken);

    Task<ShortUrl?> FindByLongUrlHashAsync(string longUrlHash, string? ownerId, CancellationToken cancellationToken);

    Task<bool> DeleteAsync(string code, CancellationToken cancellationToken);
}

/// <summary>Simulated distributed KV store (~20 ms per call).</summary>
public sealed class InMemoryShortUrlRepository : IShortUrlRepository
{
    private static readonly TimeSpan SimulatedLatency = TimeSpan.FromMilliseconds(20);
    private readonly ConcurrentDictionary<string, ShortUrl> _byCode = new(StringComparer.Ordinal); // codes are case-sensitive
    private readonly ConcurrentDictionary<(string Hash, string? Owner), string> _byLongUrl = new();

    public int Reads { get; private set; }

    public async Task<bool> TryAddAsync(ShortUrl shortUrl, CancellationToken cancellationToken)
    {
        await Task.Delay(SimulatedLatency, cancellationToken);
        if (!_byCode.TryAdd(shortUrl.Code, shortUrl)) // like DynamoDB attribute_not_exists(code)
        {
            return false;
        }

        if (!shortUrl.IsCustomAlias)
        {
            _byLongUrl.TryAdd((shortUrl.LongUrlHash, shortUrl.OwnerId), shortUrl.Code);
        }

        return true;
    }

    public async Task<ShortUrl?> GetByCodeAsync(string code, CancellationToken cancellationToken)
    {
        Reads++;
        await Task.Delay(SimulatedLatency, cancellationToken);
        return _byCode.GetValueOrDefault(code);
    }

    public async Task<ShortUrl?> FindByLongUrlHashAsync(string longUrlHash, string? ownerId, CancellationToken cancellationToken)
    {
        await Task.Delay(SimulatedLatency, cancellationToken);
        return _byLongUrl.TryGetValue((longUrlHash, ownerId), out var code) ? _byCode.GetValueOrDefault(code) : null;
    }

    public async Task<bool> DeleteAsync(string code, CancellationToken cancellationToken)
    {
        await Task.Delay(SimulatedLatency, cancellationToken);
        if (!_byCode.TryRemove(code, out var removed))
        {
            return false;
        }

        _byLongUrl.TryRemove((removed.LongUrlHash, removed.OwnerId), out _);
        return true;
    }
}

/// <summary>
/// Decorator: cache-aside in front of the repository. Caches MISSES briefly as well, so bots
/// probing random codes cannot overload the database (cache penetration protection).
/// </summary>
public sealed class CachedShortUrlRepository(IShortUrlRepository inner, IMemoryCache cache) : IShortUrlRepository
{
    private static readonly TimeSpan HitTtl = TimeSpan.FromHours(1);
    private static readonly TimeSpan MissTtl = TimeSpan.FromSeconds(30);

    public int CacheHits { get; private set; }

    public async Task<ShortUrl?> GetByCodeAsync(string code, CancellationToken cancellationToken)
    {
        var key = $"code:{code}";
        if (cache.TryGetValue(key, out CacheEntry? entry))
        {
            CacheHits++;
            return entry!.Value;
        }

        var value = await inner.GetByCodeAsync(code, cancellationToken);
        cache.Set(key, new CacheEntry(value), value is null ? MissTtl : HitTtl);
        return value;
    }

    public async Task<bool> TryAddAsync(ShortUrl shortUrl, CancellationToken cancellationToken)
    {
        var added = await inner.TryAddAsync(shortUrl, cancellationToken);
        if (added)
        {
            cache.Remove($"code:{shortUrl.Code}"); // drop a cached "miss" for a newly created alias
        }

        return added;
    }

    public Task<ShortUrl?> FindByLongUrlHashAsync(string longUrlHash, string? ownerId, CancellationToken cancellationToken) =>
        inner.FindByLongUrlHashAsync(longUrlHash, ownerId, cancellationToken);

    public async Task<bool> DeleteAsync(string code, CancellationToken cancellationToken)
    {
        var deleted = await inner.DeleteAsync(code, cancellationToken);
        cache.Remove($"code:{code}");
        return deleted;
    }

    private sealed record CacheEntry(ShortUrl? Value);
}
