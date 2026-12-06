// =====================================================================================
// REAL-TIME SCENARIO: Server-rendered back-office portal for store managers
// -------------------------------------------------------------------------------------
// Store managers sign in with their corporate Microsoft Entra ID account. The web app uses
// the OpenID Connect Authorization Code flow + PKCE; after login the identity is kept in an
// encrypted, HttpOnly session COOKIE (no tokens in browser JavaScript).
//
// Flow: GET /account/login -> Challenge(Oidc) -> 302 to IdP /authorize -> user signs in ->
//       IdP redirects to /signin-oidc with ?code -> handler redeems code for id/access tokens
//       (back channel) -> SignIn(WebCookie) -> redirect to returnUrl.
//
// Interview talking points:
//   - Cookie scheme = session; OIDC scheme = how we obtain the identity (challenge).
//   - ResponseType "code" + UsePkce; never implicit flow for new apps.
//   - SaveTokens = true stores tokens in the auth cookie (for calling downstream APIs);
//     keep the cookie small or use a server-side ITicketStore.
//   - Cookie hardening: HttpOnly, Secure, SameSite=Lax (needed for the OIDC redirect POST),
//     sliding expiration, short lifetime for privileged apps.
//   - Sign-out must clear BOTH: local cookie and IdP session (end_session_endpoint).
//   - Microsoft.Identity.Web wraps all this for Entra ID (AddMicrosoftIdentityWebApp).
// =====================================================================================

using System.Security.Claims;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;

namespace CSharpConcepts.WebApi.Authentication.OidcWebLogin;

public sealed class OidcWebLoginOptions
{
    public const string PlaceholderClientId = "00000000-0000-0000-0000-000000000000";

    public string Authority { get; set; } = "https://login.microsoftonline.com/YOUR_TENANT_ID/v2.0";

    public string ClientId { get; set; } = PlaceholderClientId;

    public string? ClientSecret { get; set; }

    public bool IsConfigured => ClientId != PlaceholderClientId;
}

public static class OidcCookieWebLoginSetup
{
    public static AuthenticationBuilder AddBackOfficeCookieAndOidc(this AuthenticationBuilder builder, OidcWebLoginOptions oidc)
    {
        builder.AddCookie(AuthSchemes.WebCookie, options =>
        {
            options.Cookie.Name = "__Host-backoffice";
            options.Cookie.HttpOnly = true;
            options.Cookie.SecurePolicy = CookieSecurePolicy.Always;
            options.Cookie.SameSite = SameSiteMode.Lax;
            options.ExpireTimeSpan = TimeSpan.FromHours(8);
            options.SlidingExpiration = true;
            options.ForwardChallenge = AuthSchemes.Oidc; // unauthenticated -> go to the IdP
            options.Events.OnRedirectToAccessDenied = context =>
            {
                context.Response.StatusCode = StatusCodes.Status403Forbidden;
                return Task.CompletedTask;
            };
        });

        builder.AddOpenIdConnect(AuthSchemes.Oidc, options =>
        {
            options.SignInScheme = AuthSchemes.WebCookie;
            options.Authority = oidc.Authority;
            options.ClientId = oidc.ClientId;
            options.ClientSecret = oidc.ClientSecret;
            options.ResponseType = OpenIdConnectResponseType.Code;
            options.UsePkce = true;
            options.SaveTokens = true;
            options.MapInboundClaims = false;
            options.GetClaimsFromUserInfoEndpoint = true;
            options.CallbackPath = "/signin-oidc";
            options.SignedOutCallbackPath = "/signout-callback-oidc";
            options.Scope.Clear();
            options.Scope.Add("openid");
            options.Scope.Add("profile");
            options.Scope.Add("email");
            options.TokenValidationParameters.NameClaimType = "name";
            options.TokenValidationParameters.RoleClaimType = "roles";
            options.Events = new OpenIdConnectEvents
            {
                OnTokenValidated = context =>
                {
                    // Enrich the session with app-specific claims (e.g. store assignments from our DB).
                    var identity = (ClaimsIdentity)context.Principal!.Identity!;
                    identity.AddClaim(new Claim("store_region", "SOUTH"));
                    return Task.CompletedTask;
                },
            };
        });

        return builder;
    }

    public static IEndpointRouteBuilder MapBackOfficeAccountEndpoints(this IEndpointRouteBuilder app, OidcWebLoginOptions oidc)
    {
        var group = app.MapGroup("/account").WithTags("Authentication - OIDC web login");

        group.MapGet("/login", (string? returnUrl) =>
            oidc.IsConfigured
                ? Results.Challenge(new AuthenticationProperties { RedirectUri = SafeLocalUrl(returnUrl) }, [AuthSchemes.Oidc])
                : Results.Problem(
                    title: "OIDC is not configured",
                    detail: "Set Authentication:Oidc:Authority/ClientId/ClientSecret (Entra ID app registration with redirect URI https://localhost:7297/signin-oidc).",
                    statusCode: StatusCodes.Status501NotImplemented));

        group.MapGet("/profile", (ClaimsPrincipal user) => Results.Ok(new
            {
                user.Identity?.Name,
                Claims = user.Claims.Select(c => new { c.Type, c.Value }),
            }))
            .RequireAuthorization(AuthPolicies.BackOfficeWeb);

        group.MapPost("/logout", () => Results.SignOut(
                new AuthenticationProperties { RedirectUri = "/" },
                [AuthSchemes.WebCookie, AuthSchemes.Oidc]))
            .RequireAuthorization(AuthPolicies.BackOfficeWeb);

        return app;
    }

    // Prevent open redirects: only allow local paths.
    private static string SafeLocalUrl(string? returnUrl) =>
        !string.IsNullOrEmpty(returnUrl) && returnUrl.StartsWith('/') && !returnUrl.StartsWith("//") && !returnUrl.StartsWith("/\\")
            ? returnUrl
            : "/account/profile";
}
