// =====================================================================================
// REAL-TIME SCENARIO: Protecting a multi-tenant commerce API from abuse and noisy neighbours
// -------------------------------------------------------------------------------------
// Built-in Microsoft.AspNetCore.RateLimiting middleware (.NET 7+) with four algorithms:
//   Fixed window     -> login attempts: 5 per minute per IP (brute-force protection).
//   Sliding window   -> product search: smoother than fixed window, no burst at boundaries.
//   Token bucket     -> checkout: allows short bursts, refills steadily (fair for real users).
//   Concurrency      -> heavy report exports: at most 2 running at once, small queue.
//   Partitioned      -> per-tenant quotas by plan: premium 100 req/10 s, free 5 req/10 s.
//   Global limiter   -> safety net per client IP across the whole API.
// Rejections return 429 + Retry-After + ProblemDetails.
//
// Interview talking points:
//   - In-process limiters are PER INSTANCE; for a global quota across a farm use the API
//     gateway (Azure API Management, YARP, Envoy) or a Redis-backed limiter.
//   - Partition keys: authenticated user/tenant beats IP (NAT, proxies). Behind a proxy, use
//     ForwardedHeaders middleware so RemoteIpAddress is the real client.
//   - Rate limiting (quotas) vs throttling (slowing down) vs load shedding (dropping).
// =====================================================================================

using System.Globalization;
using System.Threading.RateLimiting;
using CSharpConcepts.WebApi.CustomMiddleware;
using Microsoft.AspNetCore.RateLimiting;

namespace CSharpConcepts.WebApi.RateLimiting;

public static class RateLimitingPolicies
{
    public const string LoginAttempts = "login-attempts";
    public const string ProductSearch = "product-search";
    public const string Checkout = "checkout";
    public const string ReportExport = "report-export";
    public const string PerTenantPlan = "per-tenant-plan";

    public static IServiceCollection AddRateLimitingPolicies(this IServiceCollection services)
    {
        services.AddRateLimiter(options =>
        {
            options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
            options.OnRejected = async (context, cancellationToken) =>
            {
                if (context.Lease.TryGetMetadata(MetadataName.RetryAfter, out var retryAfter))
                {
                    context.HttpContext.Response.Headers.RetryAfter = ((int)Math.Ceiling(retryAfter.TotalSeconds)).ToString(CultureInfo.InvariantCulture);
                }

                await TypedResults.Problem(
                        title: "Too many requests",
                        detail: "Rate limit exceeded. Retry after the period in the Retry-After header.",
                        statusCode: StatusCodes.Status429TooManyRequests)
                    .ExecuteAsync(context.HttpContext);
            };

            options.AddPolicy(LoginAttempts, context => RateLimitPartition.GetFixedWindowLimiter(
                ClientIp(context),
                _ => new FixedWindowRateLimiterOptions { PermitLimit = 5, Window = TimeSpan.FromMinutes(1), QueueLimit = 0 }));

            options.AddSlidingWindowLimiter(ProductSearch, limiter =>
            {
                limiter.PermitLimit = 20;
                limiter.Window = TimeSpan.FromSeconds(10);
                limiter.SegmentsPerWindow = 5;
                limiter.QueueLimit = 0;
            });

            options.AddTokenBucketLimiter(Checkout, limiter =>
            {
                limiter.TokenLimit = 10;                      // burst capacity
                limiter.TokensPerPeriod = 2;                  // steady refill
                limiter.ReplenishmentPeriod = TimeSpan.FromSeconds(5);
                limiter.QueueLimit = 2;
                limiter.QueueProcessingOrder = QueueProcessingOrder.OldestFirst;
                limiter.AutoReplenishment = true;
            });

            options.AddConcurrencyLimiter(ReportExport, limiter =>
            {
                limiter.PermitLimit = 2;
                limiter.QueueLimit = 2;
                limiter.QueueProcessingOrder = QueueProcessingOrder.OldestFirst;
            });

            options.AddPolicy(PerTenantPlan, context =>
            {
                var tenant = context.RequestServices.GetRequiredService<TenantContext>();
                var permits = tenant.Tier == "premium" ? 100 : 5;
                return RateLimitPartition.GetFixedWindowLimiter(
                    $"{tenant.TenantId}:{tenant.Tier}",
                    _ => new FixedWindowRateLimiterOptions { PermitLimit = permits, Window = TimeSpan.FromSeconds(10), QueueLimit = 0 });
            });

            options.GlobalLimiter = PartitionedRateLimiter.Create<HttpContext, string>(context =>
                RateLimitPartition.GetFixedWindowLimiter(
                    ClientIp(context),
                    _ => new FixedWindowRateLimiterOptions { PermitLimit = 1_000, Window = TimeSpan.FromMinutes(1), QueueLimit = 0 }));
        });

        return services;
    }

    public static IEndpointRouteBuilder MapRateLimitingEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/rate-limiting").WithTags("Rate limiting");

        group.MapGet("/search", (string q) => Results.Ok(new { query = q, results = Array.Empty<string>() }))
            .RequireRateLimiting(ProductSearch);

        group.MapPost("/checkout", () => Results.Ok(new { status = "Order placed" }))
            .RequireRateLimiting(Checkout);

        group.MapGet("/reports/sales-export", async (CancellationToken cancellationToken) =>
            {
                await Task.Delay(2_000, cancellationToken); // expensive report
                return Results.Ok(new { status = "Report ready" });
            })
            .RequireRateLimiting(ReportExport);

        group.MapGet("/tenant-quota", (TenantContext tenant) => Results.Ok(new { tenant.TenantId, tenant.Tier }))
            .RequireRateLimiting(PerTenantPlan);

        group.MapGet("/unlimited-health-style", () => Results.Ok("Not rate limited"))
            .DisableRateLimiting();

        return app;
    }

    private static string ClientIp(HttpContext context) => context.Connection.RemoteIpAddress?.ToString() ?? "unknown";
}
