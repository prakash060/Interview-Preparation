// =====================================================================================
// REAL-TIME SCENARIO: Order & catalog domain errors that clients must be able to act on
// -------------------------------------------------------------------------------------
// A small, intentional exception hierarchy lets one global handler translate domain
// failures into consistent RFC 9457 ProblemDetails responses:
//   NotFoundException               -> 404 (product / order does not exist for this tenant)
//   BusinessRuleViolationException  -> 422 (e.g. "cannot cancel a shipped order")
//   ConcurrencyConflictException    -> 409 (optimistic concurrency, stale ETag)
// Anything else is a BUG -> 500 with no internal details leaked.
// =====================================================================================

namespace CSharpConcepts.WebApi.ExceptionHandling;

public abstract class DomainException(string errorCode, string message, Exception? innerException = null)
    : Exception(message, innerException)
{
    /// <summary>Stable, documented code clients can branch on (unlike messages).</summary>
    public string ErrorCode { get; } = errorCode;
}

public sealed class NotFoundException(string resource, string key)
    : DomainException($"{resource}.NotFound", $"{resource} '{key}' was not found.")
{
    public string Resource { get; } = resource;

    public string Key { get; } = key;
}

public sealed class BusinessRuleViolationException(string rule, string message)
    : DomainException($"BusinessRule.{rule}", message);

public sealed class ConcurrencyConflictException(string resource, string key, Exception? innerException = null)
    : DomainException($"{resource}.Conflict", $"{resource} '{key}' was modified by someone else. Reload and retry.", innerException);
