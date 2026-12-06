// =====================================================================================
// REAL-TIME SCENARIO: Payment gateway integration for a checkout service
// -------------------------------------------------------------------------------------
// Every payment provider (Card, UPI, Gift card) follows the SAME workflow:
//   validate -> fraud check -> authorize -> capture -> audit
// but each provider authorizes differently. That shared workflow + shared state (audit
// trail) is a perfect fit for an ABSTRACT CLASS using the Template Method pattern.
//
// Capabilities that only SOME providers have (refunds, fraud scoring) are modelled as
// INTERFACES, because a class can implement many interfaces but inherit only one class.
//
// Interview talking points (abstract class vs interface):
//   - Abstract class: "is-a" relationship, can hold state/fields, constructors, protected
//     members, non-public helpers. Single inheritance.
//   - Interface: "can-do" capability, no instance state, multiple implementation, supports
//     default methods (C# 8) & static abstract members (C# 11) - used for versioning APIs.
//   - Rule of thumb: share CODE with an abstract class, share a CONTRACT with an interface.
// =====================================================================================

namespace CSharpConcepts.LanguageAndRuntime.Fundamentals.AbstractClassVsInterface;

public sealed record PaymentRequest(string OrderId, decimal Amount, string Currency, string CustomerCountry, string PaymentToken);

public sealed record PaymentResult(bool Succeeded, string? TransactionId, string Message);

public sealed record RefundResult(bool Succeeded, string RefundId, decimal Amount);

/// <summary>Capability: only some providers can refund.</summary>
public interface IRefundable
{
    RefundResult Refund(string transactionId, decimal amount);
}

/// <summary>Capability with a default interface method.</summary>
public interface IFraudCheckable
{
    int CalculateRiskScore(PaymentRequest request);

    // Default implementation - implementers can override the threshold logic if needed.
    bool IsHighRisk(PaymentRequest request) => CalculateRiskScore(request) >= 70;
}

/// <summary>Template Method: the workflow is fixed, the provider-specific steps vary.</summary>
public abstract class PaymentProcessor
{
    private readonly List<string> _auditTrail = [];

    protected PaymentProcessor(string providerName)
    {
        ProviderName = providerName;
    }

    public string ProviderName { get; }

    public IReadOnlyList<string> AuditTrail => _auditTrail;

    /// <summary>Non-virtual on purpose: derived classes cannot break the workflow order.</summary>
    public PaymentResult Process(PaymentRequest request)
    {
        Validate(request);

        if (this is IFraudCheckable fraudCheck && fraudCheck.IsHighRisk(request))
        {
            Audit($"Blocked order {request.OrderId}: high fraud risk");
            return new PaymentResult(false, null, "Declined: high fraud risk");
        }

        var result = Authorize(request);
        if (result.Succeeded)
        {
            Capture(result.TransactionId!);
        }

        Audit($"{request.OrderId}: {result.Message}");
        return result;
    }

    /// <summary>Each provider MUST implement its own authorization.</summary>
    protected abstract PaymentResult Authorize(PaymentRequest request);

    /// <summary>Common validation; providers may extend it (call base first).</summary>
    protected virtual void Validate(PaymentRequest request)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(request.Amount);
        ArgumentException.ThrowIfNullOrWhiteSpace(request.PaymentToken);
    }

    /// <summary>Hook with a sensible default (immediate capture).</summary>
    protected virtual void Capture(string transactionId) => Audit($"Captured {transactionId}");

    protected void Audit(string message) => _auditTrail.Add($"[{ProviderName}] {DateTime.UtcNow:HH:mm:ss} {message}");

    protected static string NewTransactionId(string prefix) => $"{prefix}-{Guid.NewGuid():N}"[..16];
}

public sealed class CardPaymentProcessor() : PaymentProcessor("Card"), IRefundable, IFraudCheckable
{
    private static readonly HashSet<string> HighRiskCountries = ["XX", "YY"];

    public int CalculateRiskScore(PaymentRequest request)
    {
        var score = 0;
        if (HighRiskCountries.Contains(request.CustomerCountry)) score += 50;
        if (request.Amount > 100_000m) score += 30;
        return score;
    }

    public RefundResult Refund(string transactionId, decimal amount)
    {
        Audit($"Refunded {amount:N2} for {transactionId}");
        return new RefundResult(true, NewTransactionId("RFD"), amount);
    }

    protected override void Validate(PaymentRequest request)
    {
        base.Validate(request);
        if (!request.PaymentToken.StartsWith("tok_card_", StringComparison.Ordinal))
        {
            throw new ArgumentException("Card token expected.", nameof(request));
        }
    }

    protected override PaymentResult Authorize(PaymentRequest request) =>
        new(true, NewTransactionId("CARD"), $"Card authorized for {request.Currency} {request.Amount:N2}");

    // Cards use auth-then-capture; a real implementation would capture on shipment.
    protected override void Capture(string transactionId) => Audit($"Card capture scheduled for {transactionId} on shipment");
}

public sealed class UpiPaymentProcessor() : PaymentProcessor("UPI"), IRefundable
{
    public RefundResult Refund(string transactionId, decimal amount)
    {
        Audit($"UPI refund {amount:N2} for {transactionId}");
        return new RefundResult(true, NewTransactionId("UPIR"), amount);
    }

    protected override PaymentResult Authorize(PaymentRequest request) =>
        request.Amount <= 100_000m
            ? new(true, NewTransactionId("UPI"), "UPI collect request approved")
            : new(false, null, "UPI per-transaction limit exceeded");
}

/// <summary>Gift cards cannot be refunded to source - it simply does not implement IRefundable.</summary>
public sealed class GiftCardPaymentProcessor(decimal giftCardBalance) : PaymentProcessor("GiftCard")
{
    private decimal _balance = giftCardBalance;

    protected override PaymentResult Authorize(PaymentRequest request)
    {
        if (request.Amount > _balance)
        {
            return new(false, null, $"Insufficient gift card balance ({_balance:N2})");
        }

        _balance -= request.Amount;
        return new(true, NewTransactionId("GIFT"), $"Gift card redeemed, remaining {_balance:N2}");
    }
}
