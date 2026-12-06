// =====================================================================================
// REAL-TIME SCENARIO: Validating the access tokens our SPA/mobile app sends on every call
// -------------------------------------------------------------------------------------
// The JWT Bearer handler validates signature, issuer, audience and lifetime of tokens issued
// by TokenIssuance/JwtTokenIssuer. For external IdPs (Entra ID) you set Authority instead of
// a key and the handler downloads signing keys from the OIDC discovery document (JWKS).
//
// Interview talking points:
//   - Always validate issuer, audience, lifetime and signing key. Keep ClockSkew small.
//   - MapInboundClaims = false keeps short JWT claim names ("sub", "role") instead of the
//     legacy SOAP-style URIs; set NameClaimType / RoleClaimType accordingly.
//   - JwtBearerEvents: OnMessageReceived (e.g. read token from query for SignalR),
//     OnTokenValidated (extra checks such as revocation/tenant status), OnChallenge,
//     OnAuthenticationFailed (logging).
//   - Configure options via AddOptions<JwtBearerOptions>(scheme).Configure<TDep>() so the
//     options can use DI services (e.g. strongly typed, validated JwtIssuerOptions).
// =====================================================================================

using CSharpConcepts.WebApi.Authentication.TokenIssuance;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Tokens;

namespace CSharpConcepts.WebApi.Authentication.JwtBearer;

public static class LocalJwtBearerSetup
{
    public static void ConfigureLocalJwtBearer(IServiceCollection services)
    {
        services.AddOptions<JwtBearerOptions>(AuthSchemes.LocalJwt)
            .Configure<IOptions<JwtIssuerOptions>, ILoggerFactory>((options, issuerOptions, loggerFactory) =>
            {
                var issuer = issuerOptions.Value;
                var logger = loggerFactory.CreateLogger("LocalJwtBearer");

                options.MapInboundClaims = false;
                options.TokenValidationParameters = new TokenValidationParameters
                {
                    ValidateIssuer = true,
                    ValidIssuer = issuer.Issuer,
                    ValidateAudience = true,
                    ValidAudience = issuer.Audience,
                    ValidateIssuerSigningKey = true,
                    IssuerSigningKey = issuer.CreateSigningKey(),
                    ValidateLifetime = true,
                    RequireExpirationTime = true,
                    ClockSkew = TimeSpan.FromSeconds(30),
                    NameClaimType = AppClaimTypes.Name,
                    RoleClaimType = AppClaimTypes.Role,
                    AuthenticationType = AuthSchemes.LocalJwt, // shows which scheme authenticated the user
                };

                options.Events = new JwtBearerEvents
                {
                    OnAuthenticationFailed = context =>
                    {
                        logger.LogWarning("Local JWT rejected: {Reason}", context.Exception.GetType().Name);
                        return Task.CompletedTask;
                    },
                    OnChallenge = context =>
                    {
                        // Tell clients WHY: expired tokens should trigger a refresh, not a re-login.
                        if (context.AuthenticateFailure is SecurityTokenExpiredException)
                        {
                            context.Response.Headers["X-Token-Expired"] = "true";
                        }

                        return Task.CompletedTask;
                    },
                };
            });
    }
}
