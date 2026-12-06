// =====================================================================================
// Composition root for every authentication scheme and authorization policy in this API.
// See the scenario comments in each sub-folder for the "why" behind each scheme.
// =====================================================================================

using System.Security.Claims;
using CSharpConcepts.WebApi.Authentication.B2BAndB2C;
using CSharpConcepts.WebApi.Authentication.BasicAuthentication;
using CSharpConcepts.WebApi.Authentication.JwtBearer;
using CSharpConcepts.WebApi.Authentication.OidcWebLogin;
using CSharpConcepts.WebApi.Authentication.TokenIssuance;
using Microsoft.AspNetCore.Authentication;

namespace CSharpConcepts.WebApi.Authentication;

public static class AuthenticationServiceExtensions
{
    public static IServiceCollection AddDemoAuthentication(this IServiceCollection services, IConfiguration configuration)
    {
        // Strongly typed + validated at startup: a weak signing key fails fast, not at first login.
        services.AddOptions<JwtIssuerOptions>()
            .Bind(configuration.GetSection(JwtIssuerOptions.SectionName))
            .ValidateDataAnnotations()
            .ValidateOnStart();

        services.AddSingleton<IPartnerCredentialStore, ConfigurationPartnerCredentialStore>();
        services.AddSingleton<InMemoryUserStore>();
        services.AddSingleton<JwtTokenIssuer>();
        services.AddSingleton<RefreshTokenService>();

        var localIssuer = configuration[$"{JwtIssuerOptions.SectionName}:Issuer"] ?? string.Empty;
        var oidc = configuration.GetSection("Authentication:Oidc").Get<OidcWebLoginOptions>() ?? new OidcWebLoginOptions();
        var b2b = configuration.GetSection("Authentication:B2BPartners").Get<B2BPartnerOptions>() ?? new B2BPartnerOptions();
        var b2c = configuration.GetSection("Authentication:B2CCustomers").Get<B2CCustomerOptions>() ?? new B2CCustomerOptions();
        services.AddSingleton(oidc);

        var authentication = services.AddAuthentication(options =>
        {
            options.DefaultScheme = AuthSchemes.ApiSelector;
            options.DefaultChallengeScheme = AuthSchemes.ApiSelector;
        });

        // Policy scheme: routes each request to the scheme that can validate its credentials.
        authentication.AddPolicyScheme(AuthSchemes.ApiSelector, "API scheme selector", options =>
            options.ForwardDefaultSelector = context => B2BAndB2CAuthenticationSetup.SelectScheme(context, localIssuer));

        authentication.AddScheme<AuthenticationSchemeOptions, BasicAuthenticationHandler>(AuthSchemes.Basic, displayName: "Partner Basic auth", _ => { });
        authentication.AddJwtBearer(AuthSchemes.LocalJwt);
        LocalJwtBearerSetup.ConfigureLocalJwtBearer(services);
        authentication.AddB2BPartnerJwt(b2b);
        authentication.AddB2CCustomerJwt(b2c);
        authentication.AddBackOfficeCookieAndOidc(oidc);

        services.AddAuthorizationBuilder()
            .AddPolicy(AuthPolicies.WarehousePartner, policy => policy
                .AddAuthenticationSchemes(AuthSchemes.Basic)
                .RequireRole("WarehousePartner"))
            .AddPolicy(AuthPolicies.Admin, policy => policy
                .AddAuthenticationSchemes(AuthSchemes.LocalJwt)
                .RequireRole("Admin"))
            .AddPolicy(AuthPolicies.Customer, policy => policy
                .AddAuthenticationSchemes(AuthSchemes.LocalJwt)
                .RequireRole("Customer", "Admin")
                .RequireClaim(AppClaimTypes.TenantId))
            .AddPolicy(AuthPolicies.B2BPartnerApi, policy => policy
                .AddAuthenticationSchemes(AuthSchemes.B2BPartners)
                .RequireRole("Partner.Orders.Read"))
            .AddPolicy(AuthPolicies.B2CCustomerApi, policy => policy
                .AddAuthenticationSchemes(AuthSchemes.B2CCustomers)
                .RequireAssertion(context => HasScope(context.User, b2c.RequiredScope)))
            .AddPolicy(AuthPolicies.BackOfficeWeb, policy => policy
                .AddAuthenticationSchemes(AuthSchemes.WebCookie)
                .RequireAuthenticatedUser());

        return services;
    }

    public static IEndpointRouteBuilder MapAuthenticationEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapTokenEndpoints();
        app.MapBackOfficeAccountEndpoints(app.ServiceProvider.GetRequiredService<OidcWebLoginOptions>());

        // Basic auth: legacy warehouse pushes stock levels.
        app.MapPost("/api/partners/stock-levels", (StockLevelUpdate update, ClaimsPrincipal partner) =>
                Results.Accepted(value: new { Warehouse = partner.FindFirstValue(AppClaimTypes.PartnerId), update.Sku, update.Quantity, Status = "Queued" }))
            .RequireAuthorization(AuthPolicies.WarehousePartner)
            .WithTags("Authentication - Basic");

        // B2B: partner employees from onboarded Entra ID tenants.
        app.MapGet("/api/b2b/orders", (ClaimsPrincipal user) =>
                Results.Ok(new { PartnerTenant = user.FindFirstValue("tid"), User = user.Identity?.Name, Orders = Array.Empty<object>() }))
            .RequireAuthorization(AuthPolicies.B2BPartnerApi)
            .WithTags("Authentication - B2B");

        // B2C: consumers from Entra External ID with the orders.read scope.
        app.MapGet("/api/b2c/my-orders", (ClaimsPrincipal user) =>
                Results.Ok(new { Customer = user.FindFirstValue("sub"), Orders = Array.Empty<object>() }))
            .RequireAuthorization(AuthPolicies.B2CCustomerApi)
            .WithTags("Authentication - B2C");

        return app;
    }

    private static bool HasScope(ClaimsPrincipal user, string scope) =>
        user.FindAll(AppClaimTypes.Scope).SelectMany(c => c.Value.Split(' ')).Contains(scope, StringComparer.Ordinal);
}

public sealed record StockLevelUpdate(string Sku, int Quantity);
