// =====================================================================================
// REAL-TIME SCENARIO: Public product catalog consumed by web, mobile and price comparators
// -------------------------------------------------------------------------------------
// MINIMAL APIs: lightweight, low-ceremony endpoints - ideal for focused micro-services and
// high-throughput read APIs. Highlights shown here:
//   - Route groups (MapGroup) to share prefix, tags, filters, auth and versioning.
//   - TypedResults + Results<T1,T2> unions: compile-time checked responses + accurate OpenAPI.
//   - Endpoint filters (validation) instead of MVC action filters.
//   - Parameter binding from route/query/body/services, CancellationToken injection.
//   - v1 returns a flat array (deprecated), v2 returns a paged envelope (breaking change).
//
// Minimal APIs vs Controllers (interview):
//   Minimal: less code, faster startup, AOT-friendly, great for small/medium services.
//   Controllers: conventions, model binding/validation filters, attribute routing, large teams
//   used to MVC patterns, rich filter pipeline. Both share routing, DI, auth, middleware.
// =====================================================================================

using System.ComponentModel.DataAnnotations;
using Asp.Versioning;
using CSharpConcepts.WebApi.Authentication;
using CSharpConcepts.WebApi.SecurityEssentials;
using CSharpConcepts.WebApi.SharedDomain;
using Microsoft.AspNetCore.Http.HttpResults;

namespace CSharpConcepts.WebApi.ApiStylesAndVersioning.MinimalApis;

public sealed record ProductDtoV1(string Sku, string Name, decimal Price);

public sealed record ProductDtoV2(string Sku, string Name, string Category, Money Price, bool InStock);

public sealed record Money(decimal Amount, string Currency);

public sealed record PagedResponse<T>(IReadOnlyList<T> Items, int Page, int PageSize, int TotalCount);

public sealed record CreateProductRequest(
    [property: Required, RegularExpression("^[A-Z]{3}-[0-9]{4}$")] string Sku,
    [property: Required, StringLength(120, MinimumLength = 3)] string Name,
    [property: Required] string Category,
    [property: Range(1, 10_000_000)] decimal Price,
    [property: Range(0, 100_000)] int StockQuantity);

public static class ProductCatalogEndpoints
{
    public static IEndpointRouteBuilder MapProductCatalogEndpoints(this IEndpointRouteBuilder app)
    {
        var versionSet = app.NewApiVersionSet("Catalog")
            .HasDeprecatedApiVersion(ApiVersioningSetup.V1)
            .HasApiVersion(ApiVersioningSetup.V2)
            .ReportApiVersions()
            .Build();

        var catalog = app.MapGroup("/api/v{version:apiVersion}/products")
            .WithApiVersionSet(versionSet)
            .WithTags("Minimal APIs - catalog");

        catalog.MapGet("/", GetProductsV1).MapToApiVersion(ApiVersioningSetup.V1);
        catalog.MapGet("/", GetProductsV2).MapToApiVersion(ApiVersioningSetup.V2);

        catalog.MapGet("/{sku}", async Task<Results<Ok<ProductDtoV2>, NotFound>> (string sku, ProductCatalog products, CancellationToken cancellationToken) =>
            await products.FindAsync(sku, cancellationToken) is { } product
                ? TypedResults.Ok(ToV2(product))
                : TypedResults.NotFound())
            .WithName("GetProductBySku");

        catalog.MapPost("/", Results<CreatedAtRoute<ProductDtoV2>, ValidationProblem> (CreateProductRequest request, ProductCatalog products) =>
            {
                var product = products.Add(request.Sku, request.Name, request.Category, request.Price, request.StockQuantity);
                return TypedResults.CreatedAtRoute(ToV2(product), "GetProductBySku", new { sku = product.Sku, version = "2" });
            })
            .AddEndpointFilter<ValidationFilter<CreateProductRequest>>()
            .RequireAuthorization(AuthPolicies.Admin)
            .MapToApiVersion(ApiVersioningSetup.V2);

        return app;
    }

    // v1 (deprecated): flat list, price as a bare number.
    private static async Task<Ok<ProductDtoV1[]>> GetProductsV1(ProductCatalog products, CancellationToken cancellationToken)
    {
        var items = await products.ListAsync(category: null, cancellationToken);
        return TypedResults.Ok(items.Select(p => new ProductDtoV1(p.Sku, p.Name, p.Price)).ToArray());
    }

    // v2: paging envelope, category filter, money object, stock flag.
    private static async Task<Ok<PagedResponse<ProductDtoV2>>> GetProductsV2(
        ProductCatalog products, string? category, int page = 1, int pageSize = 20, CancellationToken cancellationToken = default)
    {
        page = Math.Max(1, page);
        pageSize = Math.Clamp(pageSize, 1, 100); // never let clients request unbounded pages
        var items = await products.ListAsync(category, cancellationToken);
        var pageItems = items.Skip((page - 1) * pageSize).Take(pageSize).Select(ToV2).ToList();
        return TypedResults.Ok(new PagedResponse<ProductDtoV2>(pageItems, page, pageSize, items.Count));
    }

    private static ProductDtoV2 ToV2(Product product) =>
        new(product.Sku, product.Name, product.Category, new Money(product.Price, "INR"), product.StockQuantity > 0);
}
