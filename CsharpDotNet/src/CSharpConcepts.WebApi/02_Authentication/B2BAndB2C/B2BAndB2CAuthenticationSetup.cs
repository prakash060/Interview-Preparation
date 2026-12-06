// =====================================================================================
// REAL-TIME SCENARIO: One order API serving business partners (B2B) and consumers (B2C)
// -------------------------------------------------------------------------------------
// B2B: Employees of distributor companies (each with its own Microsoft Entra ID tenant) call
//      our partner API from their ERP/portal. Our app registration is MULTI-TENANT; we must
//      accept tokens ONLY from tenants we have onboarded (allow-list on the "tid"/issuer)
//      and authorize with APP ROLES (e.g. "Partner.Orders.Read") assigned by their admins.
// B2C: Consumers sign up with e-mail / Google / Apple through Microsoft Entra External ID
//      (the successor of Azure AD B2C). Tokens carry delegated SCOPES ("scp": "orders.read").
//
// A policy scheme (ApiSelector) peeks at the token's issuer WITHOUT validating it and
// forwards to the scheme that will fully validate it. Authorization policies then pin each
// endpoint to the schemes and claims it accepts.
//
// Interview talking points:
//   - Multi-tenant validation: issuer differs per tenant -> custom IssuerValidator that
//     checks the tenant id against an allow-list; never set ValidateIssuer = false blindly.
//   - App roles (application permissions / role claims) vs scopes (delegated permissions).
//   - Audience = your API's App ID URI / client id.
//   - B2B guest accounts vs multi-tenant apps vs Entra ID B2B direct connect.
//   - External ID authority format: https://{subdomain}.ciamlogin.com/{tenantId}/v2.0
//   Placeholder values live in appsettings.json; the handlers download signing keys from the
//   authority's discovery document only when a matching token actually arrives.
// =====================================================================================

using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;
using Microsoft.Net.Http.Headers;

namespace CSharpConcepts.WebApi.Authentication.B2BAndB2C;

public sealed class B2BPartnerOptions
{
    public string Authority { get; set; } = "https://login.microsoftonline.com/organizations/v2.0";

    public string Audience { get; set; } = string.Empty;

    public string[] AllowedTenantIds { get; set; } = [];
}

public sealed class B2CCustomerOptions
{
    public string Authority { get; set; } = string.Empty;

    public string Audience { get; set; } = string.Empty;

    public string RequiredScope { get; set; } = "orders.read";
}

public static class B2BAndB2CAuthenticationSetup
{
    public static void AddB2BPartnerJwt(this Microsoft.AspNetCore.Authentication.AuthenticationBuilder builder, B2BPartnerOptions partnerOptions)
    {
        builder.AddJwtBearer(AuthSchemes.B2BPartners, options =>
        {
            options.Authority = partnerOptions.Authority;
            options.Audience = partnerOptions.Audience;
            options.MapInboundClaims = false;
            options.TokenValidationParameters = new TokenValidationParameters
            {
                ValidateIssuer = true,
                // Multi-tenant: accept only onboarded partner tenants.
                IssuerValidator = (issuer, token, _) =>
                {
                    var tenantId = (token as JsonWebToken)?.GetPayloadValue<string>("tid");
                    if (tenantId is not null &&
                        partnerOptions.AllowedTenantIds.Contains(tenantId, StringComparer.OrdinalIgnoreCase) &&
                        issuer.Contains(tenantId, StringComparison.OrdinalIgnoreCase))
                    {
                        return issuer;
                    }

                    throw new SecurityTokenInvalidIssuerException($"Tenant '{tenantId}' is not an onboarded partner.");
                },
                NameClaimType = "name",
                RoleClaimType = "roles",
            };
        });
    }

    public static void AddB2CCustomerJwt(this Microsoft.AspNetCore.Authentication.AuthenticationBuilder builder, B2CCustomerOptions customerOptions)
    {
        builder.AddJwtBearer(AuthSchemes.B2CCustomers, options =>
        {
            options.Authority = customerOptions.Authority;
            options.Audience = customerOptions.Audience;
            options.MapInboundClaims = false;
            options.TokenValidationParameters.NameClaimType = "name";
        });
    }

    /// <summary>
    /// Forward-selector: choose the validating scheme from the Authorization header.
    /// Reading the token here is NOT validation - the target scheme validates it fully.
    /// </summary>
    public static string SelectScheme(HttpContext context, string localIssuer)
    {
        string authorization = context.Request.Headers[HeaderNames.Authorization].ToString();
        if (authorization.StartsWith("Basic ", StringComparison.OrdinalIgnoreCase))
        {
            return AuthSchemes.Basic;
        }

        if (!authorization.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase))
        {
            return AuthSchemes.LocalJwt;
        }

        var handler = new JsonWebTokenHandler();
        var rawToken = authorization["Bearer ".Length..].Trim();
        if (!handler.CanReadToken(rawToken))
        {
            return AuthSchemes.LocalJwt;
        }

        var issuer = handler.ReadJsonWebToken(rawToken).Issuer;
        return issuer switch
        {
            _ when issuer == localIssuer => AuthSchemes.LocalJwt,
            _ when issuer.Contains(".ciamlogin.com", StringComparison.OrdinalIgnoreCase) => AuthSchemes.B2CCustomers,
            _ when issuer.Contains("login.microsoftonline.com", StringComparison.OrdinalIgnoreCase)
                || issuer.Contains("sts.windows.net", StringComparison.OrdinalIgnoreCase) => AuthSchemes.B2BPartners,
            _ => AuthSchemes.LocalJwt,
        };
    }
}
