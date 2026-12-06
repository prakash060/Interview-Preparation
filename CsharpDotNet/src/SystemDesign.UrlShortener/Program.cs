// =====================================================================================
// System Design Q1 - URL shortener. Read DESIGN.md first; this host wires the components.
// =====================================================================================

using System.Threading.RateLimiting;
using Microsoft.Extensions.Caching.Memory;
using SystemDesign.UrlShortener.Analytics;
using SystemDesign.UrlShortener.Endpoints;
using SystemDesign.UrlShortener.IdGeneration;
using SystemDesign.UrlShortener.Services;
using SystemDesign.UrlShortener.Storage;

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddMemoryCache();

// Storage: KV store decorated with a cache (decorator registered manually - no Scrutor needed).
builder.Services.AddSingleton<InMemoryShortUrlRepository>();
builder.Services.AddSingleton<IShortUrlRepository>(sp =>
    new CachedShortUrlRepository(sp.GetRequiredService<InMemoryShortUrlRepository>(), sp.GetRequiredService<IMemoryCache>()));

// Code generation strategy is configurable: "RangeCounter" (7 chars) or "Snowflake" (11 chars).
builder.Services.AddSingleton<CentralRangeCoordinator>();
builder.Services.AddSingleton<IShortCodeGenerator>(sp => builder.Configuration["UrlShortener:CodeStrategy"] switch
{
    "Snowflake" => new SnowflakeCodeGenerator(builder.Configuration.GetValue("UrlShortener:WorkerId", 1L), sp.GetRequiredService<TimeProvider>()),
    _ => new RangeAllocatingCounterCodeGenerator(sp.GetRequiredService<CentralRangeCoordinator>()),
});

builder.Services.AddSingleton<ClickEventQueue>();
builder.Services.AddSingleton<ClickStatsStore>();
builder.Services.AddHostedService<ClickAggregationWorker>();
builder.Services.AddSingleton<UrlShorteningService>();

builder.Services.AddProblemDetails();
builder.Services.AddRateLimiter(options =>
{
    options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
    options.AddPolicy(UrlShortenerEndpoints.CreateRateLimitPolicy, context => RateLimitPartition.GetFixedWindowLimiter(
        context.Connection.RemoteIpAddress?.ToString() ?? "unknown",
        _ => new FixedWindowRateLimiterOptions { PermitLimit = 30, Window = TimeSpan.FromMinutes(1) }));
});

var app = builder.Build();

app.UseExceptionHandler();
app.UseStatusCodePages();
app.UseRateLimiter();

app.MapGet("/", (IShortCodeGenerator generator) => Results.Ok(new
{
    service = "URL shortener (System Design Q1)",
    codeStrategy = generator.Strategy,
    design = "See DESIGN.md",
}));
app.MapUrlShortenerEndpoints(builder.Configuration);

app.Run();
