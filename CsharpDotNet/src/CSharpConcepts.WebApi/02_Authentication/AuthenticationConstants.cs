namespace CSharpConcepts.WebApi.Authentication;

/// <summary>
/// One API, several kinds of callers - each with its own authentication scheme:
///   Basic           -> legacy warehouse partners pushing stock updates (machine-to-machine).
///   LocalJwt        -> our own SPA/mobile users; WE are the identity provider (token endpoint).
///   B2BPartners     -> employees of partner companies signing in with THEIR Entra ID tenant.
///   B2CCustomers    -> consumers signing in through Entra External ID (social / local accounts).
///   WebCookie + Oidc-> server-rendered back-office web app (cookie session + OpenID Connect).
///   ApiSelector     -> policy scheme that forwards each request to the right bearer scheme.
/// </summary>
public static class AuthSchemes
{
    public const string Basic = "Basic";
    public const string LocalJwt = "LocalJwt";
    public const string B2BPartners = "B2BPartners";
    public const string B2CCustomers = "B2CCustomers";
    public const string WebCookie = "WebCookie";
    public const string Oidc = "Oidc";
    public const string ApiSelector = "ApiSelector";
}

public static class AuthPolicies
{
    public const string WarehousePartner = "WarehousePartner";
    public const string Admin = "Admin";
    public const string Customer = "Customer";
    public const string B2BPartnerApi = "B2BPartnerApi";
    public const string B2CCustomerApi = "B2CCustomerApi";
    public const string BackOfficeWeb = "BackOfficeWeb";
}

public static class AppClaimTypes
{
    public const string Subject = "sub";
    public const string Name = "name";
    public const string Email = "email";
    public const string Role = "role";
    public const string TenantId = "tenant_id";
    public const string PartnerId = "partner_id";
    public const string Scope = "scp";
}
