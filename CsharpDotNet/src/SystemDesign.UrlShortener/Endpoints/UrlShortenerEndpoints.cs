using SystemDesign.UrlShortener.Analytics;
using SystemDesign.UrlShortener.Services;
using SystemDesign.UrlShortener.Storage;

namespace SystemDesign.UrlShortener.Endpoints;

public sealed record ShortUrlResponse(string Code, string ShortUrl, string LongUrl, bool IsCustomAlias, DateTimeOffset CreatedAtUtc, DateTimeOffset? ExpiresAtUtc, bool Reused);

public static class UrlShortenerEndpoints
{
    public const string CreateRateLimitPolicy = "create-short-url";

    public static IEndpointRouteBuilder MapUrlShortenerEndpoints(this IEndpointRouteBuilder app, IConfiguration configuration)
    {
        var publicBaseUrl = (configuration["UrlShortener:PublicBaseUrl"] ?? "http://localhost:5180").TrimEnd('/');
        var redirectStatus = configuration.GetValue("UrlShortener:RedirectStatusCode", StatusCodes.Status302Found);

        var api = app.MapGroup("/api/urls");

        api.MapPost("/", async (ShortenRequest request, UrlShorteningService service, HttpContext context, CancellationToken cancellationToken) =>
            {
                var ownerId = context.Request.Headers["X-User-Id"].FirstOrDefault(); // stand-in for an authenticated user
                return await service.ShortenAsync(request, ownerId, cancellationToken) switch
                {
                    ShortenOutcome.Created created when created.Reused => Results.Ok(ToResponse(created.ShortUrl, publicBaseUrl, reused: true)),
                    ShortenOutcome.Created created => Results.Created($"/api/urls/{created.ShortUrl.Code}", ToResponse(created.ShortUrl, publicBaseUrl, reused: false)),
                    ShortenOutcome.AliasTaken taken => Results.Conflict(new { error = $"Alias '{taken.Alias}' is already taken." }),
                    ShortenOutcome.Invalid invalid => Results.ValidationProblem(new Dictionary<string, string[]> { [invalid.Field] = [invalid.Error] }),
                    _ => Results.StatusCode(StatusCodes.Status500InternalServerError),
                };
            })
            .RequireRateLimiting(CreateRateLimitPolicy);

        api.MapGet("/{code}", async (string code, IShortUrlRepository repository, CancellationToken cancellationToken) =>
            await repository.GetByCodeAsync(code, cancellationToken) is { } shortUrl
                ? Results.Ok(ToResponse(shortUrl, publicBaseUrl, reused: false))
                : Results.NotFound());

        api.MapGet("/{code}/stats", (string code, ClickStatsStore stats) => Results.Ok(stats.Get(code)));

        api.MapDelete("/{code}", async (string code, UrlShorteningService service, CancellationToken cancellationToken) =>
            await service.DeleteAsync(code, cancellationToken) ? Results.NoContent() : Results.NotFound());

        // The hot path: redirect. Route constraint keeps it from swallowing other routes.
        // In route templates only { } need doubling; [ ] are literal (unlike [Route] token replacement).
        app.MapGet("/{code:regex(^[A-Za-z0-9_-]{{3,32}}$)}", async (string code, UrlShorteningService service, HttpContext context, CancellationToken cancellationToken) =>
            await service.ResolveAsync(code, context.Request.Headers.Referer, context.Request.Headers.UserAgent, cancellationToken) switch
            {
                ResolveOutcome.Found found => RedirectWithStatus(found.ShortUrl.LongUrl, redirectStatus, context),
                ResolveOutcome.Expired => Results.Problem(title: "This link has expired", statusCode: StatusCodes.Status410Gone),
                _ => Results.Problem(title: "Short link not found", statusCode: StatusCodes.Status404NotFound),
            });

        return app;
    }

    private static IResult RedirectWithStatus(string location, int statusCode, HttpContext context)
    {
        // 302 (default): every click reaches us -> accurate analytics, target can change.
        // 301: browsers cache it -> less load, but analytics/updates stop working after first visit.
        context.Response.Headers.CacheControl = statusCode == StatusCodes.Status301MovedPermanently ? "public, max-age=86400" : "no-store";
        return Results.Redirect(location, permanent: statusCode == StatusCodes.Status301MovedPermanently);
    }

    private static ShortUrlResponse ToResponse(ShortUrl shortUrl, string publicBaseUrl, bool reused) =>
        new(shortUrl.Code, $"{publicBaseUrl}/{shortUrl.Code}", shortUrl.LongUrl, shortUrl.IsCustomAlias, shortUrl.CreatedAtUtc, shortUrl.ExpiresAtUtc, reused);
}
