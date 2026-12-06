// =====================================================================================
// REAL-TIME SCENARIO: Hardening the commerce API before a PCI / security audit
// -------------------------------------------------------------------------------------
// Checklist implemented here (OWASP API Top 10 oriented):
//   1. Transport: HTTPS redirection + HSTS (outside Development), no "Server" header.
//   2. Security response headers: nosniff, frame-ancestors/X-Frame-Options, Referrer-Policy,
//      a restrictive Content-Security-Policy for a JSON API, Permissions-Policy.
//   3. CORS: only the known storefront origins, explicit methods/headers - never
//      AllowAnyOrigin together with credentials.
//   4. Data Protection API: time-limited, tamper-proof payment links (no home-grown crypto).
//   5. Input validation + DTOs (ValidationFilter.cs), request size limits.
//   6. AuthN/AuthZ: policies per endpoint, least privilege, tenant isolation (other folders).
//   7. Secrets: options validated on start; real secrets come from user-secrets (dev) and
//      Azure Key Vault / managed identity (prod) - appsettings holds DEMO values only.
//   8. Brute-force protection: rate-limited login (15_RateLimiting).
//   9. Logging hygiene: no tokens/passwords/PII in logs; correlation ids for forensics.
// Other talking points: SQL injection (parameterise), XSS (encode output), CSRF (antiforgery
// for cookie-auth forms; bearer-token APIs are not vulnerable to classic CSRF), SSRF (allow-
// list outbound hosts), BOLA/IDOR (always check the caller owns the resource), dependency
// scanning (dotnet list package --vulnerable), least-privilege managed identities.
// =====================================================================================

using Microsoft.AspNetCore.DataProtection;

namespace CSharpConcepts.WebApi.SecurityEssentials;

public sealed class SecurityHeadersMiddleware(RequestDelegate next)
{
    public Task InvokeAsync(HttpContext context)
    {
        context.Response.OnStarting(() =>
        {
            var headers = context.Response.Headers;
            headers.XContentTypeOptions = "nosniff";
            headers.XFrameOptions = "DENY";
            headers["Referrer-Policy"] = "no-referrer";
            headers["Permissions-Policy"] = "camera=(), microphone=(), geolocation=()";
            headers.ContentSecurityPolicy = "default-src 'none'; frame-ancestors 'none'";
            headers["Cross-Origin-Resource-Policy"] = "same-site";
            headers.Remove("X-Powered-By");
            return Task.CompletedTask;
        });

        return next(context);
    }
}

public sealed record PaymentLinkRequest(string OrderId, decimal Amount);

/// <summary>Creates tamper-proof, expiring payment links using the Data Protection API.</summary>
public sealed class PaymentLinkProtector(IDataProtectionProvider provider)
{
    // Purpose string isolates this payload from every other protector in the app.
    private readonly ITimeLimitedDataProtector _protector = provider.CreateProtector("Checkout.PaymentLinks.v1").ToTimeLimitedDataProtector();

    public string CreateToken(PaymentLinkRequest request, TimeSpan lifetime) =>
        _protector.Protect($"{request.OrderId}|{request.Amount}", lifetime);

    public PaymentLinkRequest? TryRead(string token)
    {
        try
        {
            var parts = _protector.Unprotect(token, out _).Split('|');
            return new PaymentLinkRequest(parts[0], decimal.Parse(parts[1], System.Globalization.CultureInfo.InvariantCulture));
        }
        catch (System.Security.Cryptography.CryptographicException)
        {
            return null; // tampered, expired or from another purpose
        }
    }
}

public static class SecurityEssentialsSetup
{
    public const string StorefrontCorsPolicy = "Storefront";

    public static IServiceCollection AddSecurityEssentials(this IServiceCollection services, IConfiguration configuration)
    {
        var allowedOrigins = configuration.GetSection("Security:AllowedCorsOrigins").Get<string[]>() ?? [];
        services.AddCors(options => options.AddPolicy(StorefrontCorsPolicy, policy => policy
            .WithOrigins(allowedOrigins)
            .WithMethods("GET", "POST", "PUT", "DELETE")
            .WithHeaders("Authorization", "Content-Type", "X-Tenant-Id", "X-Api-Version", "X-Correlation-Id")
            .WithExposedHeaders("X-Correlation-Id", "api-supported-versions", "Retry-After")
            .AllowCredentials()
            .SetPreflightMaxAge(TimeSpan.FromMinutes(10))));

        services.AddHsts(options =>
        {
            options.MaxAge = TimeSpan.FromDays(365);
            options.IncludeSubDomains = true;
            options.Preload = true;
        });

        // Production: .PersistKeysToAzureBlobStorage(...).ProtectKeysWithAzureKeyVault(...)
        services.AddDataProtection().SetApplicationName("CSharpConcepts.WebApi");
        services.AddSingleton<PaymentLinkProtector>();
        return services;
    }

    public static IApplicationBuilder UseSecurityHeaders(this IApplicationBuilder app) => app.UseMiddleware<SecurityHeadersMiddleware>();

    public static IEndpointRouteBuilder MapSecurityEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/security").WithTags("Security essentials");

        group.MapPost("/payment-links", (PaymentLinkRequest request, PaymentLinkProtector protector, HttpContext context) =>
        {
            var token = protector.CreateToken(request, TimeSpan.FromMinutes(15));
            return Results.Ok(new { link = $"{context.Request.Scheme}://{context.Request.Host}/api/security/payment-links/{token}", expiresInMinutes = 15 });
        });

        group.MapGet("/payment-links/{token}", (string token, PaymentLinkProtector protector) =>
            protector.TryRead(token) is { } payment
                ? Results.Ok(new { payment.OrderId, payment.Amount, status = "Valid - render payment page" })
                : Results.Problem(title: "Invalid or expired payment link", statusCode: StatusCodes.Status400BadRequest));

        group.MapGet("/headers", () => Results.Ok("Inspect the response headers of this call."));
        return app;
    }
}
