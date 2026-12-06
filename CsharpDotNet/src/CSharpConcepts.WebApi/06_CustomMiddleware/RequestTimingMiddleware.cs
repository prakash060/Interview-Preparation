// =====================================================================================
// REAL-TIME SCENARIO: Detecting slow endpoints before customers complain
// -------------------------------------------------------------------------------------
// Operations wants (1) a Server-Timing header so the browser dev tools / RUM show backend
// time, and (2) a warning log whenever a request exceeds the SLA threshold (e.g. 500 ms).
//
// FACTORY-BASED middleware (IMiddleware):
//   - Registered in DI (services.AddTransient<RequestTimingMiddleware>()), resolved PER
//     REQUEST by IMiddlewareFactory -> can safely take SCOPED dependencies in the ctor.
//   - Strongly typed InvokeAsync(HttpContext, RequestDelegate) contract.
// =====================================================================================

using System.Diagnostics;
using Microsoft.Extensions.Options;

namespace CSharpConcepts.WebApi.CustomMiddleware;

public sealed class RequestTimingOptions
{
    public int SlowRequestThresholdMs { get; set; } = 500;
}

public sealed class RequestTimingMiddleware(IOptions<RequestTimingOptions> options, ILogger<RequestTimingMiddleware> logger, TenantContext tenant) : IMiddleware
{
    public async Task InvokeAsync(HttpContext context, RequestDelegate next)
    {
        var start = Stopwatch.GetTimestamp();

        context.Response.OnStarting(() =>
        {
            var elapsed = Stopwatch.GetElapsedTime(start);
            context.Response.Headers["Server-Timing"] = $"app;dur={elapsed.TotalMilliseconds:F1}";
            return Task.CompletedTask;
        });

        await next(context);

        var total = Stopwatch.GetElapsedTime(start);
        if (total.TotalMilliseconds > options.Value.SlowRequestThresholdMs)
        {
            logger.LogWarning("Slow request {Method} {Path} for tenant {Tenant} took {ElapsedMs:F0} ms (status {StatusCode})",
                context.Request.Method, context.Request.Path, tenant.TenantId, total.TotalMilliseconds, context.Response.StatusCode);
        }
    }
}
