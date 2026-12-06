// =====================================================================================
// REAL-TIME SCENARIO: Billing engine of an e-commerce platform
// -------------------------------------------------------------------------------------
// - Money is a small, immutable value with no identity: two "INR 100.00" values are the
//   same thing. It is created millions of times per day -> STRUCT (readonly, no GC churn).
// - Order has identity (Id), a lifecycle and is shared/mutated by many services -> CLASS.
// - Anything that can be totalled (Order, Cart, Invoice) shares a contract -> INTERFACE.
//
// Interview talking points:
//   struct  : value type, copied on assignment, stored inline (stack / inside its owner),
//             no inheritance (only interfaces), keep it small (<= 16-24 bytes) & immutable.
//   class   : reference type, assignment copies the reference, lives on the managed heap,
//             supports inheritance & polymorphism, has identity.
//   interface: a contract; supports default implementations (C# 8) and static abstract
//             members (C# 11) - see IHasTotal below.
// =====================================================================================

namespace CSharpConcepts.LanguageAndRuntime.Fundamentals.StructClassInterfaceRefOut;

/// <summary>Immutable value type representing an amount in a currency.</summary>
public readonly struct Money : IEquatable<Money>, IComparable<Money>
{
    public Money(decimal amount, string currency)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(currency);
        if (currency.Length != 3)
        {
            throw new ArgumentException("Currency must be a 3-letter ISO code.", nameof(currency));
        }

        Amount = decimal.Round(amount, 2, MidpointRounding.ToEven);
        Currency = currency.ToUpperInvariant();
    }

    public decimal Amount { get; }

    public string Currency { get; }

    public static Money Zero(string currency) => new(0m, currency);

    public static Money operator +(Money left, Money right)
    {
        EnsureSameCurrency(left, right);
        return new Money(left.Amount + right.Amount, left.Currency);
    }

    public static Money operator *(Money money, int quantity) => new(money.Amount * quantity, money.Currency);

    public static bool operator ==(Money left, Money right) => left.Equals(right);

    public static bool operator !=(Money left, Money right) => !left.Equals(right);

    public bool Equals(Money other) => Amount == other.Amount && Currency == other.Currency;

    public override bool Equals(object? obj) => obj is Money other && Equals(other);

    public override int GetHashCode() => HashCode.Combine(Amount, Currency);

    public int CompareTo(Money other)
    {
        EnsureSameCurrency(this, other);
        return Amount.CompareTo(other.Amount);
    }

    public override string ToString() => $"{Currency} {Amount:N2}";

    private static void EnsureSameCurrency(Money left, Money right)
    {
        if (left.Currency != right.Currency)
        {
            throw new InvalidOperationException($"Cannot combine {left.Currency} with {right.Currency}.");
        }
    }
}

/// <summary>A line on an order: tiny and immutable, so a readonly record struct is ideal.</summary>
public readonly record struct OrderLine(string Sku, int Quantity, Money UnitPrice)
{
    public Money LineTotal => UnitPrice * Quantity;
}

/// <summary>
/// Contract for anything that can be totalled. Shows a default interface method
/// (C# 8) and a static abstract member (C# 11).
/// </summary>
public interface IHasTotal
{
    Money Total { get; }

    // Default implementation: every implementer gets it for free, but may override.
    bool QualifiesForFreeShipping(decimal threshold) => Total.Amount >= threshold;
}

/// <summary>Static abstract members let generic code call "static" factory methods.</summary>
public interface IDocumentNumberFormat
{
    static abstract string Prefix { get; }
}

/// <summary>Order is an entity with identity and lifecycle -> reference type.</summary>
public sealed class Order : IHasTotal, IDocumentNumberFormat
{
    private readonly List<OrderLine> _lines = [];

    public Order(string customerId, string currency)
    {
        CustomerId = customerId;
        Currency = currency;
    }

    public static string Prefix => "ORD";

    public Guid Id { get; } = Guid.NewGuid();

    public string CustomerId { get; }

    public string Currency { get; }

    public IReadOnlyList<OrderLine> Lines => _lines;

    public Money Total => _lines.Aggregate(Money.Zero(Currency), (sum, line) => sum + line.LineTotal);

    public void AddLine(string sku, int quantity, Money unitPrice)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(quantity);
        _lines.Add(new OrderLine(sku, quantity, unitPrice));
    }

    public static string FormatNumber<TDocument>(int sequence)
        where TDocument : IDocumentNumberFormat
        => $"{TDocument.Prefix}-{sequence:D6}";
}

/// <summary>
/// ANTI-PATTERN kept intentionally for the interview discussion: a mutable struct.
/// Mutating a copy silently does nothing to the original.
/// </summary>
public struct MutableStockCounter
{
    public int Available;

    public void Reserve(int quantity) => Available -= quantity;
}
