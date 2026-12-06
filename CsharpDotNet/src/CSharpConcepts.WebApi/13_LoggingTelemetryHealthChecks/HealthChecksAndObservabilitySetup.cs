// =====================================================================================
// REAL-TIME SCENARIO: Kubernetes / Azure App Service probes for the order API
// -------------------------------------------------------------------------------------
//   /health/live   LIVENESS  - "is the process alive?" No dependency checks (a DB outage must
//                  NOT cause the orchestrator to restart every pod).
//   /health/ready  READINESS - "can I take traffic?" Checks DB + critical dependencies; a
//                  failing pod is removed from the load balancer until it recovers.
//   /health        Detailed JSON report for dashboards (protect it in production).
// Health statuses: Healthy, Degraded (works but impaired, e.g. high memory), Unhealthy.
//
// OpenTelemetry wiring: ASP.NET Core + HttpClient instrumentation + our custom ActivitySource
// and Meter. Console exporter is opt-in (Observability:EnableConsoleExporter) to keep the
// console readable; in production use .UseOtlpExporter() / Azure Monitor exporter.
// =====================================================================================

using System.Diagnostics;
using System.Text.Json;
using CSharpConcepts.WebApi.CustomMiddleware;
using CSharpConcepts.WebApi.SharedDomain;
using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using OpenTelemetry.Metrics;
using OpenTelemetry.Resources;
using OpenTelemetry.Trace;

namespace CSharpConcepts.WebApi.LoggingTelemetryHealthChecks;

public sealed class CatalogDatabaseHealthCheck(ProductCatalog catalog) : IHealthCheck
{
    public async Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default)
    {
        var stopwatch = Stopwatch.StartNew();
        try
        {
            await catalog.FindAsync("health-probe", cancellationToken); // "SELECT 1" equivalent
            var data = new Dictionary<string, object> { ["latencyMs"] = stopwatch.ElapsedMilliseconds };
            return stopwatch.ElapsedMilliseconds > 1_000
                ? HealthCheckResult.Degraded("Catalog database is slow.", data: data)
                : HealthCheckResult.Healthy("Catalog database reachable.", data);
        }
        catch (Exception ex)
        {
            return HealthCheckResult.Unhealthy("Catalog database unreachable.", ex);
        }
    }
}

public sealed class ProcessMemoryHealthCheck(IConfiguration configuration) : IHealthCheck
{
    public Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default)
    {
        var thresholdMb = configuration.GetValue("Observability:MemoryDegradedThresholdMb", 1024);
        var allocatedMb = GC.GetTotalMemory(forceFullCollection: false) / 1024 / 1024;
        var data = new Dictionary<string, object> { ["allocatedMb"] = allocatedMb, ["gen2Collections"] = GC.CollectionCount(2) };
        return Task.FromResult(allocatedMb > thresholdMb
            ? HealthCheckResult.Degraded($"Managed heap {allocatedMb} MB exceeds {thresholdMb} MB.", data: data)
            : HealthCheckResult.Healthy($"Managed heap {allocatedMb} MB.", data));
    }
}

public static class HealthChecksAndObservabilitySetup
{
    public static IServiceCollection AddObservability(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddSingleton<OrderTelemetry>();

        services.AddHealthChecks()
            .AddCheck<CatalogDatabaseHealthCheck>("catalog-db", tags: ["ready"])
            .AddCheck<ProcessMemoryHealthCheck>("memory", failureStatus: HealthStatus.Degraded, tags: ["ready"]);

        var exportToConsole = configuration.GetValue<bool>("Observability:EnableConsoleExporter");
        services.AddOpenTelemetry()
            .ConfigureResource(resource => resource.AddService("CSharpConcepts.WebApi", serviceVersion: "1.0.0"))
            .WithTracing(tracing =>
            {
                tracing.AddAspNetCoreInstrumentation(options => options.Filter = ctx => !ctx.Request.Path.StartsWithSegments("/health"))
                    .AddHttpClientInstrumentation()
                    .AddSource(OrderTelemetry.SourceName);
                if (exportToConsole) tracing.AddConsoleExporter();
            })
            .WithMetrics(metrics =>
            {
                metrics.AddAspNetCoreInstrumentation()
                    .AddHttpClientInstrumentation()
                    .AddMeter(OrderTelemetry.SourceName);
                if (exportToConsole) metrics.AddConsoleExporter();
            });

        return services;
    }

    public static IEndpointRouteBuilder MapObservabilityEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapHealthChecks("/health/live", new HealthCheckOptions { Predicate = _ => false }); // no dependency checks
        app.MapHealthChecks("/health/ready", new HealthCheckOptions { Predicate = check => check.Tags.Contains("ready") });
        app.MapHealthChecks("/health", new HealthCheckOptions { ResponseWriter = WriteDetailedJsonAsync });

        // Simulated checkout instrumented with logs, metrics and a custom trace span.
        app.MapPost("/api/observability/checkout", async (CheckoutSimulation request, TenantContext tenant, OrderRepository orders,
                OrderTelemetry telemetry, ILoggerFactory loggerFactory, CancellationToken cancellationToken) =>
            {
                var logger = loggerFactory.CreateLogger("Checkout");
                var stopwatch = Stopwatch.StartNew();
                using var inFlight = telemetry.TrackInFlight();
                using var activity = OrderTelemetry.ActivitySource.StartActivity("checkout.place_order");
                activity?.SetTag("tenant.id", tenant.TenantId);
                activity?.SetTag("order.item_count", request.ItemCount);

                CheckoutLog.CheckoutStarted(logger, tenant.TenantId, request.ItemCount);

                using (OrderTelemetry.ActivitySource.StartActivity("payment.authorize"))
                {
                    await Task.Delay(Random.Shared.Next(40, 120), cancellationToken); // payment provider call
                }

                if (request.PaymentMethod == "expired-card")
                {
                    CheckoutLog.PaymentDeclined(logger, tenant.TenantId, "Card expired");
                    activity?.SetStatus(ActivityStatusCode.Error, "Payment declined");
                    return Results.Problem(title: "Payment declined", statusCode: StatusCodes.Status402PaymentRequired);
                }

                var order = orders.Place(tenant.TenantId, "CUST-OBS", [new OrderLine("BOK-3001", request.ItemCount, 1_299m)]);
                telemetry.RecordOrderPlaced(tenant.TenantId, request.PaymentMethod, order.Total);
                CheckoutLog.OrderPlaced(logger, order.Id, order.Total, request.PaymentMethod, stopwatch.Elapsed.TotalMilliseconds);
                activity?.SetTag("order.id", order.Id);

                return Results.Ok(new { order.Id, order.Total, TraceId = Activity.Current?.TraceId.ToString() });
            })
            .WithTags("Logging, telemetry & health checks");

        return app;
    }

    private static Task WriteDetailedJsonAsync(HttpContext context, HealthReport report)
    {
        context.Response.ContentType = "application/json";
        var payload = new
        {
            status = report.Status.ToString(),
            totalDurationMs = report.TotalDuration.TotalMilliseconds,
            checks = report.Entries.Select(e => new
            {
                name = e.Key,
                status = e.Value.Status.ToString(),
                description = e.Value.Description,
                durationMs = e.Value.Duration.TotalMilliseconds,
                data = e.Value.Data,
            }),
        };
        return context.Response.WriteAsync(JsonSerializer.Serialize(payload, JsonSerializerOptions.Web));
    }
}

public sealed record CheckoutSimulation(int ItemCount, string PaymentMethod);
