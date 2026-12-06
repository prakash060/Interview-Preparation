// =====================================================================================
// CSharpConcepts.WebApi - multi-tenant commerce API demonstrating ASP.NET Core concepts:
//   02 Authentication (Basic, JWT bearer, own token issuer, OIDC cookie login, B2B/B2C)
//   06 Custom middleware            07 Exception handling
//   10 Minimal APIs, controllers & API versioning
//   11 Caching   12 Resilience (Polly)   13 Logging, telemetry, health checks
//   14 Performance tuning   15 Rate limiting   16 Security essentials
//
// Run:  dotnet run --launch-profile https     then use CSharpConcepts.WebApi.http
// =====================================================================================

using CSharpConcepts.WebApi.ApiStylesAndVersioning;
using CSharpConcepts.WebApi.ApiStylesAndVersioning.MinimalApis;
using CSharpConcepts.WebApi.Authentication;
using CSharpConcepts.WebApi.CachingTechniques;
using CSharpConcepts.WebApi.CustomMiddleware;
using CSharpConcepts.WebApi.ExceptionHandling;
using CSharpConcepts.WebApi.LoggingTelemetryHealthChecks;
using CSharpConcepts.WebApi.PerformanceTuning;
using CSharpConcepts.WebApi.RateLimiting;
using CSharpConcepts.WebApi.ResiliencePolly;
using CSharpConcepts.WebApi.SecurityEssentials;
using CSharpConcepts.WebApi.SharedDomain;

var builder = WebApplication.CreateBuilder(args);

// ---- Hosting & logging ---------------------------------------------------------------
builder.WebHost.ConfigureKestrel(options =>
{
    options.AddServerHeader = false;                       // don't advertise the server
    options.Limits.MaxRequestBodySize = 1 * 1024 * 1024;   // 1 MB is plenty for this API
});
builder.Logging.AddSimpleConsole(options =>
{
    options.IncludeScopes = true; // shows the CorrelationId scope on every log line
    options.SingleLine = true;
    options.TimestampFormat = "HH:mm:ss ";
});

// ---- Services ------------------------------------------------------------------------
builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddSingleton<ProductCatalog>();
builder.Services.AddSingleton<OrderRepository>();

builder.Services.AddGlobalExceptionHandling();                       // 07
builder.Services.AddCustomMiddleware(builder.Configuration);         // 06
builder.Services.AddDemoAuthentication(builder.Configuration);       // 02
builder.Services.AddControllers();                                   // 10 (controllers)
builder.Services.AddApiVersioningSetup();                            // 10 (versioning)
builder.Services.AddCachingTechniques();                             // 11
builder.Services.AddShippingResilience(builder.Configuration);       // 12
builder.Services.AddObservability(builder.Configuration);            // 13
builder.Services.AddApiPerformanceFeatures();                        // 14
builder.Services.AddRateLimitingPolicies();                          // 15
builder.Services.AddSecurityEssentials(builder.Configuration);       // 16

var app = builder.Build();

app.Services.GetRequiredService<OrderRepository>().SeedDemoOrders(2_500);

// ---- Middleware pipeline (ORDER MATTERS) ------------------------------------------------
app.UseExceptionHandler();          // 1. catch everything below and produce ProblemDetails
app.UseStatusCodePages();           // 2. ProblemDetails for bare 401/403/404/405 responses
if (!app.Environment.IsDevelopment())
{
    app.UseHsts();                  // 3. transport security
}

app.UseHttpsRedirection();
app.UseSecurityHeaders();           // 4. security headers on every response
app.UseResponseCompression();       // 5. compress what follows
app.UseCorrelationId();             // 6. custom middleware: correlation id + log scope
app.UseRequestTiming();             //    custom IMiddleware: Server-Timing + slow-request log
app.UseCors(SecurityEssentialsSetup.StorefrontCorsPolicy);
app.UseAuthentication();            // 7. who are you?
app.UseTenantResolution();          //    which tenant? (needs the authenticated user)
app.UseAuthorization();             // 8. are you allowed?
app.UseRateLimiter();               // 9. after auth so policies can partition by user/tenant
app.UseOutputCache();               // 10. serve cached responses

// ---- Endpoints -----------------------------------------------------------------------
app.MapGet("/", () => Results.Ok(new
{
    service = "CSharpConcepts.WebApi",
    tryThese = new[] { "/api/v2/products", "/api/v1/products", "/health", "/api/caching/memory/products/LAP-1001", "/api/resilience/shipping-quote?pincode=560001&failureRate=0.5" },
})).ExcludeFromDescription();

app.MapAuthenticationEndpoints();      // 02
app.MapMiddlewareDemoEndpoints();      // 06
app.MapExceptionDemoEndpoints();       // 07
app.MapProductCatalogEndpoints();      // 10 minimal APIs
app.MapControllers();                  // 10 controllers
app.MapCachingEndpoints();             // 11
app.MapResilienceEndpoints();          // 12
app.MapObservabilityEndpoints();       // 13
app.MapPerformanceEndpoints();         // 14
app.MapRateLimitingEndpoints();        // 15
app.MapSecurityEndpoints();            // 16

app.Run();
