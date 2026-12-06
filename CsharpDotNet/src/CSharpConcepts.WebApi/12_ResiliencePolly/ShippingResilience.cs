// =====================================================================================
// REAL-TIME SCENARIO: Checkout depends on a flaky third-party shipping-rate provider
// -------------------------------------------------------------------------------------
// The courier aggregator's API is occasionally slow and returns 503s at peak hours. Checkout
// must stay up: retry transient failures, stop hammering the provider when it is clearly
// down (circuit breaker), bound waiting time (timeouts) and degrade gracefully (fallback to a
// flat shipping rate) instead of failing the whole order.
//
// Polly v8 via Microsoft.Extensions.Http.Resilience - pipeline (outer -> inner):
//   Total timeout (6 s) -> Retry (3x, exponential backoff + jitter) -> Circuit breaker
//   (opens at 50% failures over 30 s, min 5 calls, stays open 15 s) -> Attempt timeout (1 s)
// Plus a separate, non-HTTP ResiliencePipeline<ShippingQuote> with a FALLBACK strategy.
//
// Interview talking points:
//   - Retry ONLY transient & idempotent operations (GET, or POST with idempotency keys).
//   - Jitter prevents synchronized retry storms; respect Retry-After headers.
//   - Circuit states: Closed -> Open (fail fast) -> Half-Open (trial call) -> Closed.
//   - Timeouts: per-attempt vs overall; always propagate CancellationToken.
//   - AddStandardResilienceHandler() gives sensible defaults in one line; hedging
//     (AddStandardHedgingHandler) sends parallel requests for tail-latency-sensitive calls.
//   - Bulkhead/rate limiter strategies isolate resources.
// =====================================================================================

using System.Net;
using Microsoft.Extensions.Http.Resilience;
using Polly;
using Polly.CircuitBreaker;
using Polly.Fallback;
using Polly.Registry;
using Polly.Timeout;

namespace CSharpConcepts.WebApi.ResiliencePolly;

public sealed record ShippingQuote(string Pincode, decimal Amount, string Carrier, string Source);

/// <summary>Typed HttpClient whose handler pipeline contains the resilience strategies.</summary>
public sealed class ShippingRateClient(HttpClient httpClient)
{
    public async Task<ShippingQuote> GetQuoteAsync(string pincode, double failureRate, int delayMs, CancellationToken cancellationToken)
    {
        var url = $"/simulated/shipping-provider/rates?pincode={Uri.EscapeDataString(pincode)}&failureRate={failureRate}&delayMs={delayMs}";
        var quote = await httpClient.GetFromJsonAsync<ShippingQuote>(url, cancellationToken);
        return quote ?? throw new HttpRequestException("Empty response from shipping provider.");
    }
}

/// <summary>Business service: HTTP resilience inside, fallback pipeline outside.</summary>
public sealed class ShippingQuoteService(ShippingRateClient client, ResiliencePipelineProvider<string> pipelines)
{
    public const string FallbackPipelineName = "shipping-quote-fallback";

    public async Task<ShippingQuote> GetQuoteAsync(string pincode, double failureRate, int delayMs, CancellationToken cancellationToken)
    {
        var pipeline = pipelines.GetPipeline<ShippingQuote>(FallbackPipelineName);
        var context = ResilienceContextPool.Shared.Get(cancellationToken);
        context.Properties.Set(ShippingResilienceSetup.PincodeKey, pincode);
        try
        {
            return await pipeline.ExecuteAsync(
                static async (ctx, state) => await state.client.GetQuoteAsync(state.pincode, state.failureRate, state.delayMs, ctx.CancellationToken),
                context,
                (client, pincode, failureRate, delayMs));
        }
        finally
        {
            ResilienceContextPool.Shared.Return(context);
        }
    }
}

public static class ShippingResilienceSetup
{
    public static readonly ResiliencePropertyKey<string> PincodeKey = new("pincode");

    public static IServiceCollection AddShippingResilience(this IServiceCollection services, IConfiguration configuration)
    {
        var baseUrl = configuration["Resilience:ShippingProviderBaseUrl"] ?? "http://localhost:5122";

        services.AddHttpClient<ShippingRateClient>(client => client.BaseAddress = new Uri(baseUrl))
            .AddResilienceHandler("shipping-rates", (builder, context) =>
            {
                var logger = context.ServiceProvider.GetRequiredService<ILoggerFactory>().CreateLogger("ShippingResilience");

                builder
                    .AddTimeout(TimeSpan.FromSeconds(6)) // total budget for all attempts
                    .AddRetry(new HttpRetryStrategyOptions
                    {
                        MaxRetryAttempts = 3,
                        BackoffType = DelayBackoffType.Exponential,
                        UseJitter = true,
                        Delay = TimeSpan.FromMilliseconds(200),
                        // Default ShouldHandle: 5xx, 408, 429, HttpRequestException, TimeoutRejectedException.
                        OnRetry = args =>
                        {
                            logger.LogWarning("Shipping provider retry #{Attempt} after {Delay} ms ({Outcome})",
                                args.AttemptNumber + 1, args.RetryDelay.TotalMilliseconds,
                                args.Outcome.Result?.StatusCode.ToString() ?? args.Outcome.Exception?.GetType().Name);
                            return ValueTask.CompletedTask;
                        },
                    })
                    .AddCircuitBreaker(new HttpCircuitBreakerStrategyOptions
                    {
                        FailureRatio = 0.5,
                        MinimumThroughput = 5,
                        SamplingDuration = TimeSpan.FromSeconds(30),
                        BreakDuration = TimeSpan.FromSeconds(15),
                        OnOpened = args =>
                        {
                            logger.LogError("Shipping provider circuit OPENED for {BreakDuration}", args.BreakDuration);
                            return ValueTask.CompletedTask;
                        },
                        OnClosed = _ =>
                        {
                            logger.LogInformation("Shipping provider circuit CLOSED");
                            return ValueTask.CompletedTask;
                        },
                    })
                    .AddTimeout(TimeSpan.FromSeconds(1)); // per attempt
            });

        // Non-HTTP pipeline: degrade to a flat rate when live quoting is impossible.
        services.AddResiliencePipeline<string, ShippingQuote>(ShippingQuoteService.FallbackPipelineName, builder =>
            builder.AddFallback(new FallbackStrategyOptions<ShippingQuote>
            {
                ShouldHandle = new PredicateBuilder<ShippingQuote>()
                    .Handle<HttpRequestException>()
                    .Handle<BrokenCircuitException>()
                    .Handle<TimeoutRejectedException>(),
                FallbackAction = args =>
                {
                    var pincode = args.Context.Properties.GetValue(PincodeKey, "unknown");
                    var reason = args.Outcome.Exception?.GetType().Name ?? "unknown";
                    return Outcome.FromResultAsValueTask(new ShippingQuote(pincode, 99m, "StandardFlatRate", $"fallback ({reason})"));
                },
            }));

        services.AddScoped<ShippingQuoteService>();
        return services;
    }

    public static IEndpointRouteBuilder MapResilienceEndpoints(this IEndpointRouteBuilder app)
    {
        // The flaky "third-party" provider, simulated inside this app.
        app.MapGet("/simulated/shipping-provider/rates", async (string pincode, double? failureRate, int? delayMs, CancellationToken cancellationToken) =>
            {
                if (delayMs is > 0)
                {
                    await Task.Delay(delayMs.Value, cancellationToken);
                }

                return Random.Shared.NextDouble() < (failureRate ?? 0)
                    ? Results.StatusCode((int)HttpStatusCode.ServiceUnavailable)
                    : Results.Ok(new ShippingQuote(pincode, 40m + pincode.Sum(c => c - '0'), "BlueCourier", "live"));
            })
            .ExcludeFromDescription()
            .WithTags("Resilience (simulated provider)");

        // Try: ?failureRate=0.5 (retries succeed), 1.0 (circuit opens, fallback), delayMs=1500 (timeouts).
        app.MapGet("/api/resilience/shipping-quote", async (string pincode, double? failureRate, int? delayMs, ShippingQuoteService quotes, CancellationToken cancellationToken) =>
                Results.Ok(await quotes.GetQuoteAsync(pincode, failureRate ?? 0.3, delayMs ?? 0, cancellationToken)))
            .WithTags("Resilience (Polly)");

        return app;
    }
}
