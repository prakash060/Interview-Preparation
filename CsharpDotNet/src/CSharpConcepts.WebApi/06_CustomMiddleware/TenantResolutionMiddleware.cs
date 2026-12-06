// =====================================================================================
// REAL-TIME SCENARIO: Multi-tenant SaaS store (each retailer is a tenant)
// -------------------------------------------------------------------------------------
// Every request must be associated with a tenant: from the authenticated user's tenant_id
// claim (trusted) or, for anonymous catalog browsing, from the X-Tenant-Id header.
// The resolved tenant is stored in a SCOPED TenantContext service that downstream code
// (repositories, caching keys, rate limiting partitions) consumes - so business code never
// parses headers itself.
//
// Placement: AFTER UseAuthentication (needs the user) and BEFORE authorization/endpoints.
// It also SHORT-CIRCUITS: requests to /api/tenant-required/* without a tenant get 400.
// =====================================================================================

namespace CSharpConcepts.WebApi.CustomMiddleware;

public sealed class TenantContext
{
    public const string DefaultTenant = "tenant-public";

    public string TenantId { get; set; } = DefaultTenant;

    public string Tier { get; set; } = "free";

    public bool IsResolved => TenantId != DefaultTenant;
}

public sealed class TenantResolutionMiddleware(RequestDelegate next)
{
    public const string HeaderName = "X-Tenant-Id";

    private static readonly Dictionary<string, string> TenantTiers = new(StringComparer.OrdinalIgnoreCase)
    {
        ["tenant-acme"] = "premium",
        ["tenant-globex"] = "free",
    };

    // Scoped service injected into InvokeAsync, NOT the constructor (middleware is a singleton).
    public async Task InvokeAsync(HttpContext context, TenantContext tenant)
    {
        var fromClaim = context.User.FindFirst(Authentication.AppClaimTypes.TenantId)?.Value;
        var fromHeader = context.Request.Headers[HeaderName].ToString();
        var tenantId = fromClaim ?? (string.IsNullOrWhiteSpace(fromHeader) ? null : fromHeader);

        if (tenantId is not null && TenantTiers.TryGetValue(tenantId, out var tier))
        {
            tenant.TenantId = tenantId;
            tenant.Tier = tier;
        }

        if (!tenant.IsResolved && context.Request.Path.StartsWithSegments("/api/tenant-required"))
        {
            context.Response.StatusCode = StatusCodes.Status400BadRequest;
            await context.Response.WriteAsJsonAsync(new { error = $"Missing or unknown {HeaderName} header." });
            return; // short-circuit: the rest of the pipeline never runs
        }

        await next(context);
    }
}

public static class CustomMiddlewareExtensions
{
    public static IServiceCollection AddCustomMiddleware(this IServiceCollection services, IConfiguration configuration)
    {
        services.Configure<RequestTimingOptions>(configuration.GetSection("Middleware:RequestTiming"));
        services.AddScoped<TenantContext>();
        services.AddTransient<RequestTimingMiddleware>(); // IMiddleware must be registered
        return services;
    }

    public static IApplicationBuilder UseCorrelationId(this IApplicationBuilder app) => app.UseMiddleware<CorrelationIdMiddleware>();

    public static IApplicationBuilder UseRequestTiming(this IApplicationBuilder app) => app.UseMiddleware<RequestTimingMiddleware>();

    public static IApplicationBuilder UseTenantResolution(this IApplicationBuilder app) => app.UseMiddleware<TenantResolutionMiddleware>();

    public static IEndpointRouteBuilder MapMiddlewareDemoEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapGet("/api/tenant-required/dashboard", (TenantContext tenant, HttpContext context) =>
                Results.Ok(new { tenant.TenantId, tenant.Tier, CorrelationId = context.GetCorrelationId() }))
            .WithTags("Custom middleware");

        app.MapGet("/api/middleware/slow", async (int? delayMs, CancellationToken cancellationToken) =>
            {
                await Task.Delay(delayMs ?? 800, cancellationToken);
                return Results.Ok("Check the Server-Timing header and the slow-request warning in the logs.");
            })
            .WithTags("Custom middleware");

        return app;
    }
}
