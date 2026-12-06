using System.ComponentModel.DataAnnotations;
using System.Security.Claims;
using CSharpConcepts.WebApi.SecurityEssentials;
using Microsoft.AspNetCore.Http.HttpResults;

namespace CSharpConcepts.WebApi.Authentication.TokenIssuance;

public sealed record TokenRequest([property: Required, EmailAddress] string Email, [property: Required] string Password);

public sealed record RefreshRequest([property: Required] string RefreshToken);

public static class TokenEndpoints
{
    public static IEndpointRouteBuilder MapTokenEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/auth").WithTags("Authentication - token issuance");

        // POST /auth/token : resource-owner login for OUR first-party SPA/mobile app.
        group.MapPost("/token", Results<Ok<IssuedTokens>, UnauthorizedHttpResult> (
                TokenRequest request, InMemoryUserStore users, JwtTokenIssuer issuer, RefreshTokenService refreshTokens) =>
            {
                var user = users.ValidateCredentials(request.Email, request.Password);
                if (user is null)
                {
                    return TypedResults.Unauthorized(); // same response for unknown user & wrong password
                }

                var (accessToken, accessExpires) = issuer.CreateAccessToken(user);
                var (refreshToken, refreshExpires) = refreshTokens.Issue(user.Id);
                return TypedResults.Ok(new IssuedTokens(accessToken, accessExpires, refreshToken, refreshExpires));
            })
            .AddEndpointFilter<ValidationFilter<TokenRequest>>()
            .RequireRateLimiting(RateLimiting.RateLimitingPolicies.LoginAttempts) // brute-force protection
            .AllowAnonymous();

        // POST /auth/refresh : rotate refresh token, issue a new access token.
        group.MapPost("/refresh", Results<Ok<IssuedTokens>, UnauthorizedHttpResult> (
                RefreshRequest request, InMemoryUserStore users, JwtTokenIssuer issuer, RefreshTokenService refreshTokens) =>
            {
                var rotated = refreshTokens.Rotate(request.RefreshToken);
                var user = rotated is null ? null : users.FindById(rotated.Value.UserId);
                if (rotated is null || user is null)
                {
                    return TypedResults.Unauthorized();
                }

                var (accessToken, accessExpires) = issuer.CreateAccessToken(user);
                return TypedResults.Ok(new IssuedTokens(accessToken, accessExpires, rotated.Value.Token, rotated.Value.ExpiresAtUtc));
            })
            .AddEndpointFilter<ValidationFilter<RefreshRequest>>()
            .AllowAnonymous();

        // GET /auth/me : any authenticated caller, whichever scheme the ApiSelector chose.
        group.MapGet("/me", (ClaimsPrincipal user) => TypedResults.Ok(new
            {
                Scheme = user.Identity?.AuthenticationType,
                Name = user.Identity?.Name,
                Claims = user.Claims.Select(c => new { c.Type, c.Value }),
            }))
            .RequireAuthorization();

        group.MapGet("/admin-only", () => TypedResults.Ok("Welcome, administrator."))
            .RequireAuthorization(AuthPolicies.Admin);

        return app;
    }
}
