// =====================================================================================
// REAL-TIME SCENARIO: Legacy warehouse partners pushing stock levels
// -------------------------------------------------------------------------------------
// Partner warehouses run an old WMS that can only send HTTP Basic credentials
// (client id + secret) with each "stock update" request. We cannot change their software, so
// we implement a custom AuthenticationHandler for the Basic scheme.
//
// Interview talking points:
//   - Basic auth sends base64(clientId:secret) - NOT encrypted -> HTTPS is mandatory.
//   - Validate secrets with a constant-time comparison of HASHES (never store plain secrets).
//   - Return NoResult() when the header is absent (lets other schemes try), Fail() when it is
//     present but invalid. Challenge adds WWW-Authenticate so clients know what to send.
//   - Prefer OAuth2 client-credentials or mTLS for new integrations; Basic is for legacy.
// =====================================================================================

using System.Net.Http.Headers;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using Microsoft.AspNetCore.Authentication;
using Microsoft.Extensions.Options;
using Microsoft.Net.Http.Headers;

namespace CSharpConcepts.WebApi.Authentication.BasicAuthentication;

public sealed record PartnerAccount(string ClientId, string DisplayName, string WarehouseCode);

public interface IPartnerCredentialStore
{
    Task<PartnerAccount?> ValidateAsync(string clientId, string secret, CancellationToken cancellationToken);
}

/// <summary>Demo store: secrets come from configuration and are kept only as SHA-256 hashes.</summary>
public sealed class ConfigurationPartnerCredentialStore : IPartnerCredentialStore
{
    private readonly Dictionary<string, (PartnerAccount Account, byte[] SecretHash)> _partners;

    public ConfigurationPartnerCredentialStore(IConfiguration configuration)
    {
        _partners = configuration.GetSection("Authentication:BasicPartners").GetChildren()
            .Select(section => new
            {
                ClientId = section["ClientId"]!,
                Secret = section["Secret"]!,
                DisplayName = section["DisplayName"] ?? section["ClientId"]!,
                Warehouse = section["WarehouseCode"] ?? "UNKNOWN",
            })
            .ToDictionary(
                p => p.ClientId,
                p => (new PartnerAccount(p.ClientId, p.DisplayName, p.Warehouse), SHA256.HashData(Encoding.UTF8.GetBytes(p.Secret))),
                StringComparer.Ordinal);
    }

    public Task<PartnerAccount?> ValidateAsync(string clientId, string secret, CancellationToken cancellationToken)
    {
        var suppliedHash = SHA256.HashData(Encoding.UTF8.GetBytes(secret));
        if (_partners.TryGetValue(clientId, out var partner) && CryptographicOperations.FixedTimeEquals(partner.SecretHash, suppliedHash))
        {
            return Task.FromResult<PartnerAccount?>(partner.Account);
        }

        return Task.FromResult<PartnerAccount?>(null);
    }
}

public sealed class BasicAuthenticationHandler(
    IOptionsMonitor<AuthenticationSchemeOptions> options,
    ILoggerFactory loggerFactory,
    UrlEncoder encoder,
    IPartnerCredentialStore credentialStore)
    : AuthenticationHandler<AuthenticationSchemeOptions>(options, loggerFactory, encoder)
{
    protected override async Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        if (!AuthenticationHeaderValue.TryParse(Request.Headers[HeaderNames.Authorization], out var header) ||
            !AuthSchemes.Basic.Equals(header.Scheme, StringComparison.OrdinalIgnoreCase) ||
            string.IsNullOrEmpty(header.Parameter))
        {
            return AuthenticateResult.NoResult(); // not our scheme - let others try
        }

        string decoded;
        try
        {
            decoded = Encoding.UTF8.GetString(Convert.FromBase64String(header.Parameter));
        }
        catch (FormatException)
        {
            return AuthenticateResult.Fail("Malformed Basic credentials.");
        }

        var separator = decoded.IndexOf(':');
        if (separator <= 0)
        {
            return AuthenticateResult.Fail("Malformed Basic credentials.");
        }

        var partner = await credentialStore.ValidateAsync(decoded[..separator], decoded[(separator + 1)..], Context.RequestAborted);
        if (partner is null)
        {
            Logger.LogWarning("Invalid Basic credentials for client {ClientId}", decoded[..separator]);
            return AuthenticateResult.Fail("Invalid partner credentials.");
        }

        Claim[] claims =
        [
            new(AppClaimTypes.Subject, partner.ClientId),
            new(AppClaimTypes.Name, partner.DisplayName),
            new(AppClaimTypes.PartnerId, partner.WarehouseCode),
            new(AppClaimTypes.Role, "WarehousePartner"),
        ];
        var identity = new ClaimsIdentity(claims, Scheme.Name, AppClaimTypes.Name, AppClaimTypes.Role);
        return AuthenticateResult.Success(new AuthenticationTicket(new ClaimsPrincipal(identity), Scheme.Name));
    }

    protected override Task HandleChallengeAsync(AuthenticationProperties properties)
    {
        Response.Headers.WWWAuthenticate = "Basic realm=\"partner-stock-sync\", charset=\"UTF-8\"";
        return base.HandleChallengeAsync(properties);
    }
}
