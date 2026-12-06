// =====================================================================================
// REAL-TIME SCENARIO: Order API used by the storefront and customer-service tools
// -------------------------------------------------------------------------------------
// CONTROLLERS: [ApiController] gives automatic 400 ValidationProblemDetails from
// DataAnnotations, binding-source inference and ProblemDetails for error status codes.
// Versioning with attributes: the controller supports 1.0 and 2.0; a specific action is
// mapped to 2.0 only with [MapToApiVersion].
//
//   v1  GET /api/v1/orders/{id}  -> basic order DTO
//   v2  GET /api/v2/orders/{id}  -> adds hypermedia links and status history-friendly fields
//       POST /api/v{n}/orders    -> requires a Customer JWT, tenant taken from the token
// Errors (unknown order, other tenant's order) are thrown as NotFoundException and turned into
// ProblemDetails by the global IExceptionHandler - no try/catch in the controller.
// =====================================================================================

using System.ComponentModel.DataAnnotations;
using System.Security.Claims;
using Asp.Versioning;
using CSharpConcepts.WebApi.Authentication;
using CSharpConcepts.WebApi.CustomMiddleware;
using CSharpConcepts.WebApi.SharedDomain;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace CSharpConcepts.WebApi.ApiStylesAndVersioning.Controllers;

public sealed record OrderLineRequest([Required] string Sku, [Range(1, 100)] int Quantity);

public sealed record PlaceOrderRequest([Required, MinLength(1)] IReadOnlyList<OrderLineRequest> Lines);

public sealed record OrderDtoV1(Guid Id, string Status, decimal Total);

public sealed record OrderDtoV2(Guid Id, string Status, decimal Total, string Currency, int ItemCount, DateTimeOffset CreatedAtUtc, IReadOnlyDictionary<string, string> Links);

[ApiController]
[ApiVersion(1.0, Deprecated = true)]
[ApiVersion(2.0)]
[Route("api/v{version:apiVersion}/orders")]
[Tags("Controllers - orders")]
public sealed class OrdersController(OrderRepository orders, ProductCatalog catalog, TenantContext tenant) : ControllerBase
{
    [HttpGet("{id:guid}")]
    [MapToApiVersion(1.0)]
    [ProducesResponseType<OrderDtoV1>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    public ActionResult<OrderDtoV1> GetV1(Guid id)
    {
        var order = orders.GetRequired(id, tenant.TenantId);
        return new OrderDtoV1(order.Id, order.Status.ToString(), order.Total);
    }

    [HttpGet("{id:guid}")]
    [MapToApiVersion(2.0)]
    [ProducesResponseType<OrderDtoV2>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    public ActionResult<OrderDtoV2> GetV2(Guid id, ApiVersion version)
    {
        var order = orders.GetRequired(id, tenant.TenantId);
        return ToV2(order, version);
    }

    [HttpPost]
    [Authorize(Policy = AuthPolicies.Customer)]
    [ProducesResponseType<OrderDtoV2>(StatusCodes.Status201Created)]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest)]
    public async Task<ActionResult<OrderDtoV2>> Place(PlaceOrderRequest request, ApiVersion version, CancellationToken cancellationToken)
    {
        // [ApiController] already returned 400 if DataAnnotations failed.
        var lines = new List<OrderLine>();
        foreach (var line in request.Lines)
        {
            var product = await catalog.GetRequiredAsync(line.Sku, cancellationToken); // 404 via exception handler
            lines.Add(new OrderLine(product.Sku, line.Quantity, product.Price));
        }

        var customerId = User.FindFirstValue(AppClaimTypes.Subject)!;
        var order = orders.Place(tenant.TenantId, customerId, lines);
        return CreatedAtAction(version.MajorVersion == 1 ? nameof(GetV1) : nameof(GetV2), new { id = order.Id, version = version.ToString() }, ToV2(order, version));
    }

    private OrderDtoV2 ToV2(Order order, ApiVersion version)
    {
        var self = $"/api/v{version.MajorVersion}/orders/{order.Id}";
        return new OrderDtoV2(order.Id, order.Status.ToString(), order.Total, "INR", order.Lines.Sum(l => l.Quantity), order.CreatedAtUtc,
            new Dictionary<string, string> { ["self"] = self, ["cancel"] = $"{self}/cancel" });
    }
}
