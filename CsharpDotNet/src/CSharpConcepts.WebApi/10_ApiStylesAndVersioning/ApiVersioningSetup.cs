// =====================================================================================
// REAL-TIME SCENARIO: Evolving the public catalog/order API without breaking mobile apps
// -------------------------------------------------------------------------------------
// Old mobile app versions stay installed for years. When v2 changes the response shape
// (paging envelope, renamed fields), v1 must keep working until it is sunset.
//
// Asp.Versioning supports several version readers - we accept all three here:
//   URL segment : /api/v2/products        (most visible, cache-friendly, used in routes below)
//   Header      : X-Api-Version: 2.0      (clean URLs)
//   Query       : ?api-version=2.0        (easy to test in a browser)
// ReportApiVersions adds "api-supported-versions" / "api-deprecated-versions" headers.
//
// Interview talking points:
//   - Version only on BREAKING changes; additive changes (new optional fields) are not breaking.
//   - Deprecate -> communicate (headers, docs, Sunset header) -> remove.
//   - Minimal APIs use ApiVersionSet + MapToApiVersion; controllers use [ApiVersion] attributes.
// =====================================================================================

using Asp.Versioning;

namespace CSharpConcepts.WebApi.ApiStylesAndVersioning;

public static class ApiVersioningSetup
{
    public static readonly ApiVersion V1 = new(1, 0);
    public static readonly ApiVersion V2 = new(2, 0);

    public static IServiceCollection AddApiVersioningSetup(this IServiceCollection services)
    {
        services.AddApiVersioning(options =>
            {
                options.DefaultApiVersion = V1;
                options.AssumeDefaultVersionWhenUnspecified = true;
                options.ReportApiVersions = true;
                options.ApiVersionReader = ApiVersionReader.Combine(
                    new UrlSegmentApiVersionReader(),
                    new HeaderApiVersionReader("X-Api-Version"),
                    new QueryStringApiVersionReader("api-version"));
            })
            .AddMvc() // enables [ApiVersion] on controllers
            .AddApiExplorer(options =>
            {
                options.GroupNameFormat = "'v'VVV";
                options.SubstituteApiVersionInUrl = true;
            });

        return services;
    }
}
