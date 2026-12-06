// =====================================================================================
// REAL-TIME SCENARIO: We ARE the identity provider for our own SPA and mobile app
// -------------------------------------------------------------------------------------
// Small/medium products often authenticate their own users (email + password) and issue
// their own short-lived JWT access tokens plus long-lived refresh tokens.
//
// Interview talking points:
//   - Access token: short-lived (5-15 min), self-contained JWT, validated without a DB call.
//   - Refresh token: opaque random value stored server-side (hashed), long-lived, ROTATED on
//     every use; reuse of an already-rotated token => token theft => revoke the whole family.
//   - Sign with HMAC-SHA256 (shared secret, single service) or RSA/ECDSA (asymmetric, when
//     other services must validate tokens - publish public keys via JWKS).
//   - Keys belong in Key Vault / user-secrets, never in source control; support key rotation
//     with a "kid" header.
//   - Passwords: PasswordHasher<T> (PBKDF2 with salt + iterations) - never plain SHA hashes.
//   - When NOT to do this yourself: if you need SSO, MFA, social login, federation -> use an
//     IdP (Entra ID / External ID, Auth0, Duende IdentityServer, Keycloak).
// =====================================================================================

using System.Collections.Concurrent;
using System.ComponentModel.DataAnnotations;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;

namespace CSharpConcepts.WebApi.Authentication.TokenIssuance;

public sealed class JwtIssuerOptions
{
    public const string SectionName = "Authentication:LocalJwt";

    [Required]
    public string Issuer { get; set; } = string.Empty;

    [Required]
    public string Audience { get; set; } = string.Empty;

    /// <summary>HMAC key - at least 256 bits (32 bytes). Load from a secret store in production.</summary>
    [Required, MinLength(32)]
    public string SigningKey { get; set; } = string.Empty;

    [Range(1, 60)]
    public int AccessTokenMinutes { get; set; } = 10;

    [Range(1, 90)]
    public int RefreshTokenDays { get; set; } = 14;

    public SymmetricSecurityKey CreateSigningKey() => new(Encoding.UTF8.GetBytes(SigningKey)) { KeyId = "local-hmac-v1" };
}

public sealed class AppUser
{
    public required string Id { get; init; }

    public required string Email { get; init; }

    public required string DisplayName { get; init; }

    public required string TenantId { get; init; }

    public required IReadOnlyList<string> Roles { get; init; }

    public string PasswordHash { get; set; } = string.Empty;
}

/// <summary>Demo user store; passwords are hashed with ASP.NET Core Identity's PasswordHasher.</summary>
public sealed class InMemoryUserStore
{
    private readonly Dictionary<string, AppUser> _usersByEmail = new(StringComparer.OrdinalIgnoreCase);
    private readonly PasswordHasher<AppUser> _hasher = new();

    public InMemoryUserStore(IConfiguration configuration)
    {
        foreach (var section in configuration.GetSection("Authentication:DemoUsers").GetChildren())
        {
            var user = new AppUser
            {
                Id = section["Id"]!,
                Email = section["Email"]!,
                DisplayName = section["DisplayName"]!,
                TenantId = section["TenantId"]!,
                Roles = section.GetSection("Roles").Get<string[]>() ?? [],
            };
            user.PasswordHash = _hasher.HashPassword(user, section["Password"]!);
            _usersByEmail[user.Email] = user;
        }
    }

    public AppUser? ValidateCredentials(string email, string password)
    {
        if (!_usersByEmail.TryGetValue(email, out var user))
        {
            _hasher.HashPassword(null!, password); // equalise timing for unknown users
            return null;
        }

        return _hasher.VerifyHashedPassword(user, user.PasswordHash, password) is PasswordVerificationResult.Failed ? null : user;
    }

    public AppUser? FindById(string id) => _usersByEmail.Values.FirstOrDefault(u => u.Id == id);
}

public sealed record IssuedTokens(string AccessToken, DateTimeOffset AccessTokenExpiresAtUtc, string RefreshToken, DateTimeOffset RefreshTokenExpiresAtUtc)
{
    public string TokenType => "Bearer";
}

public sealed class JwtTokenIssuer(IOptions<JwtIssuerOptions> options, TimeProvider timeProvider)
{
    private readonly JsonWebTokenHandler _handler = new();

    public (string Token, DateTimeOffset ExpiresAtUtc) CreateAccessToken(AppUser user)
    {
        var settings = options.Value;
        var now = timeProvider.GetUtcNow();
        var expires = now.AddMinutes(settings.AccessTokenMinutes);

        var claims = new List<Claim>
        {
            new(JwtRegisteredClaimNames.Sub, user.Id),
            new(JwtRegisteredClaimNames.Email, user.Email),
            new(JwtRegisteredClaimNames.Name, user.DisplayName),
            new(JwtRegisteredClaimNames.Jti, Guid.NewGuid().ToString("N")),
            new(AppClaimTypes.TenantId, user.TenantId),
        };
        claims.AddRange(user.Roles.Select(role => new Claim(AppClaimTypes.Role, role)));

        var token = _handler.CreateToken(new SecurityTokenDescriptor
        {
            Issuer = settings.Issuer,
            Audience = settings.Audience,
            Subject = new ClaimsIdentity(claims),
            IssuedAt = now.UtcDateTime,
            NotBefore = now.UtcDateTime,
            Expires = expires.UtcDateTime,
            SigningCredentials = new SigningCredentials(settings.CreateSigningKey(), SecurityAlgorithms.HmacSha256),
        });

        return (token, expires);
    }
}

/// <summary>
/// Refresh tokens: random, stored HASHED, rotated on each use, with reuse detection that
/// revokes the whole token family (all descendants of the original login).
/// </summary>
public sealed class RefreshTokenService(IOptions<JwtIssuerOptions> options, TimeProvider timeProvider)
{
    private sealed record StoredRefreshToken(string UserId, Guid FamilyId, DateTimeOffset ExpiresAtUtc, bool IsUsed);

    private readonly ConcurrentDictionary<string, StoredRefreshToken> _tokensByHash = new();
    private readonly ConcurrentDictionary<Guid, bool> _revokedFamilies = new();

    public (string Token, DateTimeOffset ExpiresAtUtc) Issue(string userId, Guid? familyId = null)
    {
        var token = Base64UrlEncoder.Encode(RandomNumberGenerator.GetBytes(64));
        var expires = timeProvider.GetUtcNow().AddDays(options.Value.RefreshTokenDays);
        _tokensByHash[Hash(token)] = new StoredRefreshToken(userId, familyId ?? Guid.NewGuid(), expires, IsUsed: false);
        return (token, expires);
    }

    /// <summary>Returns the user id and a NEW refresh token, or null if invalid/reused.</summary>
    public (string UserId, string Token, DateTimeOffset ExpiresAtUtc)? Rotate(string presentedToken)
    {
        var hash = Hash(presentedToken);
        if (!_tokensByHash.TryGetValue(hash, out var stored) || _revokedFamilies.ContainsKey(stored.FamilyId))
        {
            return null;
        }

        if (stored.IsUsed)
        {
            _revokedFamilies[stored.FamilyId] = true; // reuse detected -> assume theft
            return null;
        }

        if (stored.ExpiresAtUtc <= timeProvider.GetUtcNow() ||
            !_tokensByHash.TryUpdate(hash, stored with { IsUsed = true }, stored))
        {
            return null;
        }

        var (token, expires) = Issue(stored.UserId, stored.FamilyId);
        return (stored.UserId, token, expires);
    }

    private static string Hash(string token) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(token)));
}
