// =====================================================================================
// REAL-TIME SCENARIO: Consistent error contract for web, mobile and partner clients
// -------------------------------------------------------------------------------------
// Instead of try/catch in every endpoint, ASP.NET Core 8+ offers IExceptionHandler: a chain
// of DI-registered handlers invoked by UseExceptionHandler(). The first handler returning
// true "handles" the exception.
//
//   1. DomainExceptionHandler    -> expected domain failures -> 404/409/422 ProblemDetails.
//   2. UnhandledExceptionHandler -> everything else -> logs with full detail, returns a
//      generic 500 (stack traces ONLY in Development).
//
// AddProblemDetails().CustomizeProblemDetails adds traceId / correlationId / instance to EVERY
// problem response (including 404s from routing and 401s from auth via UseStatusCodePages).
// =====================================================================================

using System.Diagnostics;
using CSharpConcepts.WebApi.CustomMiddleware;
using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.Mvc;

namespace CSharpConcepts.WebApi.ExceptionHandling;

public sealed class DomainExceptionHandler(IProblemDetailsService problemDetailsService, ILogger<DomainExceptionHandler> logger) : IExceptionHandler
{
    public async ValueTask<bool> TryHandleAsync(HttpContext httpContext, Exception exception, CancellationToken cancellationToken)
    {
        if (exception is not DomainException domainException)
        {
            return false; // let the next handler try
        }

        var (status, title) = domainException switch
        {
            NotFoundException => (StatusCodes.Status404NotFound, "Resource not found"),
            ConcurrencyConflictException => (StatusCodes.Status409Conflict, "Concurrency conflict"),
            BusinessRuleViolationException => (StatusCodes.Status422UnprocessableEntity, "Business rule violated"),
            _ => (StatusCodes.Status400BadRequest, "Domain error"),
        };

        // Expected failures are Information/Warning, not Error - avoid alert fatigue.
        logger.LogInformation("Domain exception {ErrorCode}: {Message}", domainException.ErrorCode, domainException.Message);

        httpContext.Response.StatusCode = status;
        return await problemDetailsService.TryWriteAsync(new ProblemDetailsContext
        {
            HttpContext = httpContext,
            Exception = exception,
            ProblemDetails = new ProblemDetails
            {
                Status = status,
                Title = title,
                Detail = domainException.Message,
                Type = $"https://docs.shop.example/errors/{domainException.ErrorCode}",
                Extensions = { ["errorCode"] = domainException.ErrorCode },
            },
        });
    }
}

public sealed class UnhandledExceptionHandler(IProblemDetailsService problemDetailsService, IHostEnvironment environment, ILogger<UnhandledExceptionHandler> logger) : IExceptionHandler
{
    public async ValueTask<bool> TryHandleAsync(HttpContext httpContext, Exception exception, CancellationToken cancellationToken)
    {
        if (exception is OperationCanceledException && httpContext.RequestAborted.IsCancellationRequested)
        {
            // Client disconnected: not a server error, nothing to write back.
            logger.LogDebug("Request aborted by client: {Path}", httpContext.Request.Path);
            httpContext.Response.StatusCode = 499;
            return true;
        }

        logger.LogError(exception, "Unhandled exception for {Method} {Path}", httpContext.Request.Method, httpContext.Request.Path);

        httpContext.Response.StatusCode = StatusCodes.Status500InternalServerError;
        var problem = new ProblemDetails
        {
            Status = StatusCodes.Status500InternalServerError,
            Title = "An unexpected error occurred",
            Detail = environment.IsDevelopment() ? exception.ToString() : "Please contact support with the traceId.",
        };

        return await problemDetailsService.TryWriteAsync(new ProblemDetailsContext { HttpContext = httpContext, Exception = exception, ProblemDetails = problem });
    }
}

public static class ExceptionHandlingExtensions
{
    public static IServiceCollection AddGlobalExceptionHandling(this IServiceCollection services)
    {
        services.AddProblemDetails(options => options.CustomizeProblemDetails = context =>
        {
            context.ProblemDetails.Instance = $"{context.HttpContext.Request.Method} {context.HttpContext.Request.Path}";
            context.ProblemDetails.Extensions["traceId"] = Activity.Current?.Id ?? context.HttpContext.TraceIdentifier;
            context.ProblemDetails.Extensions["correlationId"] = context.HttpContext.GetCorrelationId();
        });

        // Order matters: specific handlers first, catch-all last.
        services.AddExceptionHandler<DomainExceptionHandler>();
        services.AddExceptionHandler<UnhandledExceptionHandler>();
        return services;
    }

    public static IEndpointRouteBuilder MapExceptionDemoEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/errors").WithTags("Exception handling");
        group.MapGet("/not-found", () => { throw new NotFoundException("Order", "ORD-404"); });
        group.MapGet("/business-rule", () => { throw new BusinessRuleViolationException("OrderAlreadyShipped", "Order ORD-77 is already shipped and cannot be cancelled."); });
        group.MapGet("/conflict", () => { throw new ConcurrencyConflictException("Product", "LAP-1001"); });
        group.MapGet("/unhandled", () => ExceptionHandlingBestPractices.ParseLegacyPriceFeed("not-a-number"));
        return app;
    }
}
