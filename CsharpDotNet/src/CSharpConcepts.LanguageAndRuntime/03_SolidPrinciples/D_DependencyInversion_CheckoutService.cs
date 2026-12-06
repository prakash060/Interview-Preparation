// =====================================================================================
// D - DEPENDENCY INVERSION PRINCIPLE
// "High-level modules should not depend on low-level modules. Both should depend on
//  abstractions. Abstractions should not depend on details."
// -------------------------------------------------------------------------------------
// REAL-TIME SCENARIO: Checkout service that charges the customer and sends a confirmation.
//
// PROBLEM: CheckoutService_ViolatesDip does `new RazorpayGateway()` and `new SmtpMailer()`.
// The business policy (checkout) is now welded to vendor SDKs: switching to Stripe, running
// in a test without hitting a real payment gateway, or adding a retry decorator all require
// editing the checkout class.
//
// SOLUTION: the HIGH-level module (checkout) OWNS the abstractions it needs (IPaymentGateway,
// IOrderConfirmationSender). Low-level adapters implement them. Wiring happens in one place:
// the composition root (Program.cs / DI container). DIP is the principle; Dependency
// Injection is the technique; an IoC container is just a tool.
// =====================================================================================

namespace CSharpConcepts.LanguageAndRuntime.SolidPrinciples.DependencyInversion;

public sealed record CheckoutRequest(string OrderId, string CustomerEmail, decimal Amount);

public sealed record ChargeResult(bool Success, string Reference);

// ---------------------------- VIOLATION ----------------------------
public sealed class RazorpayGateway_Concrete
{
    public string Charge(decimal amount) => $"rzp_{amount}";
}

public sealed class CheckoutService_ViolatesDip
{
    private readonly RazorpayGateway_Concrete _gateway = new(); // hard-wired detail

    public string Checkout(CheckoutRequest request) => _gateway.Charge(request.Amount);
}

// ---------------------------- DIP-COMPLIANT ----------------------------
// Abstractions owned by the high-level policy:
public interface IPaymentGateway
{
    Task<ChargeResult> ChargeAsync(string orderId, decimal amount, CancellationToken cancellationToken);
}

public interface IOrderConfirmationSender
{
    Task SendAsync(string email, string orderId, string paymentReference, CancellationToken cancellationToken);
}

/// <summary>High-level policy: knows WHAT to do, not HOW vendors do it.</summary>
public sealed class CheckoutService(IPaymentGateway paymentGateway, IOrderConfirmationSender confirmationSender)
{
    public async Task<string> CheckoutAsync(CheckoutRequest request, CancellationToken cancellationToken)
    {
        var charge = await paymentGateway.ChargeAsync(request.OrderId, request.Amount, cancellationToken);
        if (!charge.Success)
        {
            return $"Checkout failed for {request.OrderId}";
        }

        await confirmationSender.SendAsync(request.CustomerEmail, request.OrderId, charge.Reference, cancellationToken);
        return $"Order {request.OrderId} paid ({charge.Reference})";
    }
}

// Low-level details (adapters) depend on the abstraction:
public sealed class RazorpayPaymentGateway : IPaymentGateway
{
    public Task<ChargeResult> ChargeAsync(string orderId, decimal amount, CancellationToken cancellationToken) =>
        Task.FromResult(new ChargeResult(true, $"rzp_{orderId}_{amount:0}"));
}

public sealed class StripePaymentGateway : IPaymentGateway
{
    public Task<ChargeResult> ChargeAsync(string orderId, decimal amount, CancellationToken cancellationToken) =>
        Task.FromResult(new ChargeResult(true, $"pi_{Guid.NewGuid():N}"[..14]));
}

/// <summary>Decorator: cross-cutting retry added WITHOUT touching CheckoutService.</summary>
public sealed class RetryingPaymentGateway(IPaymentGateway inner, int maxAttempts) : IPaymentGateway
{
    public async Task<ChargeResult> ChargeAsync(string orderId, decimal amount, CancellationToken cancellationToken)
    {
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                return await inner.ChargeAsync(orderId, amount, cancellationToken);
            }
            catch (HttpRequestException) when (attempt < maxAttempts)
            {
                await Task.Delay(TimeSpan.FromMilliseconds(100 * attempt), cancellationToken);
            }
        }
    }
}

public sealed class ConsoleConfirmationSender(List<string> outbox) : IOrderConfirmationSender
{
    public Task SendAsync(string email, string orderId, string paymentReference, CancellationToken cancellationToken)
    {
        outbox.Add($"Confirmation for {orderId} -> {email} (ref {paymentReference})");
        return Task.CompletedTask;
    }
}
