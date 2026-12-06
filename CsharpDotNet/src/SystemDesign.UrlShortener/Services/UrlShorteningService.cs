// =====================================================================================
// Application service: validation, custom aliases, expiry and de-duplication.
// =====================================================================================

using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using SystemDesign.UrlShortener.Analytics;
using SystemDesign.UrlShortener.IdGeneration;
using SystemDesign.UrlShortener.Storage;

namespace SystemDesign.UrlShortener.Services;

public sealed record ShortenRequest(string LongUrl, string? CustomAlias, int? ExpiresInDays);

public abstract record ShortenOutcome
{
    public sealed record Created(ShortUrl ShortUrl, bool Reused) : ShortenOutcome;

    public sealed record Invalid(string Field, string Error) : ShortenOutcome;

    public sealed record AliasTaken(string Alias) : ShortenOutcome;
}

public abstract record ResolveOutcome
{
    public sealed record Found(ShortUrl ShortUrl) : ResolveOutcome;

    public sealed record NotFound : ResolveOutcome;

    public sealed record Expired : ResolveOutcome;
}

public sealed partial class UrlShorteningService(
    IShortUrlRepository repository,
    IShortCodeGenerator codeGenerator,
    ClickEventQueue clicks,
    ClickStatsStore stats,
    TimeProvider timeProvider)
{
    private const int MaxUrlLength = 2_048;
    private static readonly HashSet<string> BlockedHosts = new(StringComparer.OrdinalIgnoreCase) { "malware.example", "phishing.example" };
    private static readonly HashSet<string> ReservedAliases = new(StringComparer.OrdinalIgnoreCase) { "api", "health", "admin", "login" };

    public async Task<ShortenOutcome> ShortenAsync(ShortenRequest request, string? ownerId, CancellationToken cancellationToken)
    {
        if (Validate(request) is { } invalid)
        {
            return invalid;
        }

        var normalizedUrl = new Uri(request.LongUrl).AbsoluteUri; // lower-cases scheme/host, normalises
        var urlHash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(normalizedUrl)));
        var now = timeProvider.GetUtcNow();
        DateTimeOffset? expiresAt = request.ExpiresInDays is { } days ? now.AddDays(days) : null;

        // De-duplicate: the same owner shortening the same URL gets the existing code back.
        if (request.CustomAlias is null && request.ExpiresInDays is null &&
            await repository.FindByLongUrlHashAsync(urlHash, ownerId, cancellationToken) is { } existing && !existing.IsExpired(now))
        {
            return new ShortenOutcome.Created(existing, Reused: true);
        }

        var isCustom = request.CustomAlias is not null;
        var shortUrl = new ShortUrl(request.CustomAlias ?? codeGenerator.NextCode(), normalizedUrl, urlHash, ownerId, isCustom, now, expiresAt);

        if (!await repository.TryAddAsync(shortUrl, cancellationToken))
        {
            // Only custom aliases can collide; generated codes are unique by construction.
            return new ShortenOutcome.AliasTaken(shortUrl.Code);
        }

        return new ShortenOutcome.Created(shortUrl, Reused: false);
    }

    public async Task<ResolveOutcome> ResolveAsync(string code, string? referrer, string? userAgent, CancellationToken cancellationToken)
    {
        var shortUrl = await repository.GetByCodeAsync(code, cancellationToken);
        if (shortUrl is null)
        {
            return new ResolveOutcome.NotFound();
        }

        var now = timeProvider.GetUtcNow();
        if (shortUrl.IsExpired(now))
        {
            return new ResolveOutcome.Expired();
        }

        clicks.Enqueue(new ClickEvent(code, now, referrer, userAgent)); // async analytics
        return new ResolveOutcome.Found(shortUrl);
    }

    public async Task<bool> DeleteAsync(string code, CancellationToken cancellationToken)
    {
        var deleted = await repository.DeleteAsync(code, cancellationToken);
        if (deleted)
        {
            stats.Remove(code);
        }

        return deleted;
    }

    private static ShortenOutcome.Invalid? Validate(ShortenRequest request)
    {
        if (string.IsNullOrWhiteSpace(request.LongUrl) || request.LongUrl.Length > MaxUrlLength)
        {
            return new("longUrl", $"URL is required and must be at most {MaxUrlLength} characters.");
        }

        if (!Uri.TryCreate(request.LongUrl, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https"))
        {
            return new("longUrl", "Only absolute http/https URLs can be shortened.");
        }

        if (BlockedHosts.Contains(uri.Host))
        {
            return new("longUrl", "This destination is blocked (malware/phishing list).");
        }

        if (request.CustomAlias is { } alias && (!AliasPattern().IsMatch(alias) || ReservedAliases.Contains(alias)))
        {
            return new("customAlias", "Alias must be 3-32 chars of letters, digits, '-' or '_' and not a reserved word.");
        }

        if (request.ExpiresInDays is < 1 or > 3_650)
        {
            return new("expiresInDays", "Expiry must be between 1 and 3650 days.");
        }

        return null;
    }

    [GeneratedRegex("^[A-Za-z0-9_-]{3,32}$")]
    private static partial Regex AliasPattern();
}
