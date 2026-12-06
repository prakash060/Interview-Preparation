// =====================================================================================
// REAL-TIME SCENARIO: Never trust input from mobile apps, partners or browsers
// -------------------------------------------------------------------------------------
// Minimal APIs do not run MVC model validation automatically. This reusable endpoint filter
// validates any request DTO decorated with DataAnnotations and returns a standard 400
// ValidationProblem before the handler runs (fail fast, consistent error format).
//
// Security angle: validation is the first line of defence against over-posting, absurd
// values (negative quantities, 10 MB names), and injection payloads. Combine with:
//   - DTOs that expose ONLY bindable fields (prevents mass assignment of e.g. "IsAdmin").
//   - Parameterised queries / EF Core (never string-concatenate SQL).
//   - Output encoding (Razor encodes by default) to prevent XSS.
//   - Request size limits (Kestrel MaxRequestBodySize, [RequestSizeLimit]).
// =====================================================================================

using System.ComponentModel.DataAnnotations;

namespace CSharpConcepts.WebApi.SecurityEssentials;

public sealed class ValidationFilter<TRequest> : IEndpointFilter
    where TRequest : class
{
    public async ValueTask<object?> InvokeAsync(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        var request = context.Arguments.OfType<TRequest>().FirstOrDefault();
        if (request is null)
        {
            return TypedResults.Problem(title: "Request body is required.", statusCode: StatusCodes.Status400BadRequest);
        }

        var results = new List<ValidationResult>();
        if (!Validator.TryValidateObject(request, new ValidationContext(request), results, validateAllProperties: true))
        {
            var errors = results
                .SelectMany(r => r.MemberNames.DefaultIfEmpty(string.Empty), (r, member) => (member, r.ErrorMessage ?? "Invalid value."))
                .GroupBy(e => e.member, e => e.Item2)
                .ToDictionary(g => g.Key, g => g.ToArray());
            return TypedResults.ValidationProblem(errors);
        }

        return await next(context);
    }
}
