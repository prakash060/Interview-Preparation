// =====================================================================================
// REAL-TIME SCENARIO: Tracing one customer complaint across 6 microservices
// -------------------------------------------------------------------------------------
// Support receives "my checkout failed at 10:42". Without a correlation id flowing through
// gateway -> order API -> payment API -> logs, finding the right log lines is guesswork.
// This middleware accepts an incoming X-Correlation-Id (or creates one), echoes it in the
// response, and pushes it into a logging scope so EVERY log line of the request carries it.
//
// CONVENTION-BASED middleware (this file):
//   - Constructor takes RequestDelegate (+ singleton dependencies); created ONCE per app.
//   - InvokeAsync(HttpContext, ...scoped services as method parameters).
//   - Do NOT inject scoped services in the constructor (captive dependency).
// FACTORY-BASED middleware (IMiddleware) - see RequestTimingMiddleware.cs.
// INLINE middleware: app.Use(async (context, next) => { ...; await next(context); });
//
// Interview talking points:
//   - Middleware order matters: exception handler first, then HSTS/HTTPS, static files,
//     routing, CORS, authentication, authorization, rate limiting, endpoints.
//   - Call next() exactly once; don't write to the response after next() if it has started
//     (use Response.OnStarting to add headers safely).
//   - Short-circuit by NOT calling next (e.g. maintenance mode, IP block list).
// =====================================================================================

using System.Diagnostics;

namespace CSharpConcepts.WebApi.CustomMiddleware;

public sealed class CorrelationIdMiddleware(RequestDelegate next, ILogger<CorrelationIdMiddleware> logger)
{
    public const string HeaderName = "X-Correlation-Id";
    public const string ItemKey = "CorrelationId";

    public async Task InvokeAsync(HttpContext context)
    {
        var correlationId = context.Request.Headers.TryGetValue(HeaderName, out var incoming) && IsSafe(incoming.ToString())
            ? incoming.ToString()
            : Activity.Current?.TraceId.ToString() ?? Guid.NewGuid().ToString("N");

        context.Items[ItemKey] = correlationId;
        Activity.Current?.SetTag("correlation.id", correlationId);

        context.Response.OnStarting(() =>
        {
            context.Response.Headers[HeaderName] = correlationId;
            return Task.CompletedTask;
        });

        using (logger.BeginScope(new Dictionary<string, object> { [ItemKey] = correlationId }))
        {
            await next(context);
        }
    }

    // Never trust client input blindly: bound length and charset (log-injection protection).
    private static bool IsSafe(string value) =>
        value.Length is > 0 and <= 64 && value.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_');
}

public static class CorrelationIdHttpContextExtensions
{
    public static string? GetCorrelationId(this HttpContext context) => context.Items[CorrelationIdMiddleware.ItemKey] as string;
}
