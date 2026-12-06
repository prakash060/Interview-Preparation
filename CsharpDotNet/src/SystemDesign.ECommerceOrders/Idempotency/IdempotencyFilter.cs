// =====================================================================================
// IDEMPOTENCY KEYS for POST /api/orders
// -------------------------------------------------------------------------------------
// Mobile networks drop responses. The client retries "place order" and, without protection,
// we create a second order and charge twice. Stripe-style idempotency:
//   - Client sends a unique Idempotency-Key header per logical operation.
//   - First request: record key + hash of the body as "in progress", execute, store response.
//   - Retry with same key + same body  -> replay the stored response (no new order).
//   - Same key + DIFFERENT body        -> 422 (client bug).
//   - Same key while still in progress -> 409 (retry later).
// Production: store in Redis/SQL with a TTL (e.g. 24 h), keyed per user/tenant.
// =====================================================================================

using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace SystemDesign.ECommerceOrders.Idempotency;

public sealed class IdempotencyStore
{
    public sealed record Entry(string RequestHash, bool Completed, int StatusCode, string? ResponseJson, string? Location);

    private readonly ConcurrentDictionary<string, Entry> _entries = new();

    public bool TryBegin(string key, string requestHash, out Entry existing)
    {
        var started = new Entry(requestHash, Completed: false, 0, null, null);
        existing = _entries.GetOrAdd(key, started);
        return ReferenceEquals(existing, started);
    }

    public void Complete(string key, Entry entry) => _entries[key] = entry;

    public void Abandon(string key) => _entries.TryRemove(key, out _);
}

public static class IdempotencyHeaders
{
    public const string Key = "Idempotency-Key";
    public const string Replayed = "Idempotent-Replayed";
}

public sealed class IdempotencyFilter<TRequest>(IdempotencyStore store) : IEndpointFilter
    where TRequest : class
{
    public async ValueTask<object?> InvokeAsync(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        var http = context.HttpContext;
        var key = http.Request.Headers[IdempotencyHeaders.Key].ToString();
        if (string.IsNullOrWhiteSpace(key) || key.Length > 100)
        {
            return Results.Problem(title: $"{IdempotencyHeaders.Key} header is required (max 100 chars).", statusCode: StatusCodes.Status400BadRequest);
        }

        var body = context.Arguments.OfType<TRequest>().FirstOrDefault();
        var requestHash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(body))));

        if (!store.TryBegin(key, requestHash, out var existing))
        {
            if (existing.RequestHash != requestHash)
            {
                return Results.Problem(title: "Idempotency-Key was already used with a different request body.", statusCode: StatusCodes.Status422UnprocessableEntity);
            }

            if (!existing.Completed)
            {
                return Results.Problem(title: "A request with this Idempotency-Key is still being processed.", statusCode: StatusCodes.Status409Conflict);
            }

            http.Response.Headers[IdempotencyHeaders.Replayed] = "true";
            if (existing.Location is not null) http.Response.Headers.Location = existing.Location;
            return Results.Text(existing.ResponseJson ?? string.Empty, "application/json", statusCode: existing.StatusCode);
        }

        try
        {
            var result = await next(context);
            if (result is IValueHttpResult { Value: var value } and IStatusCodeHttpResult { StatusCode: var status and >= 200 and < 300 })
            {
                // The endpoint sets the Location header itself, so it is already on the response here.
                var location = http.Response.Headers.Location.FirstOrDefault();
                store.Complete(key, new IdempotencyStore.Entry(requestHash, true, status.Value, JsonSerializer.Serialize(value, JsonSerializerOptions.Web), location));
            }
            else
            {
                store.Abandon(key); // non-cacheable outcome (e.g. validation problem) - allow retry
            }

            return result;
        }
        catch
        {
            store.Abandon(key); // failed before completing: let the client retry safely
            throw;
        }
    }
}
