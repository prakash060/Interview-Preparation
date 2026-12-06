// =====================================================================================
// O - OPEN/CLOSED PRINCIPLE
// "Software entities should be open for extension, but closed for modification."
// -------------------------------------------------------------------------------------
// REAL-TIME SCENARIO: Promotions engine during a festive sale.
//
// PROBLEM: Marketing adds a new promotion every week (Diwali sale, first-order discount,
// bulk discount, credit-card cashback). With a growing if/else or switch on a "promo type"
// string, every new promotion means editing and re-testing the core pricing class.
//
// SOLUTION: the engine depends on an IDiscountRule abstraction. New promotions are NEW
// classes registered in the composition root; the engine itself never changes.
// =====================================================================================

namespace CSharpConcepts.LanguageAndRuntime.SolidPrinciples.OpenClosed;

public sealed record Cart(string CustomerId, bool IsFirstOrder, int ItemCount, decimal Subtotal, string? PaymentCardBank);

public sealed record AppliedDiscount(string RuleName, decimal Amount);

// ---------------------------- VIOLATION ----------------------------
public sealed class DiscountCalculator_ViolatesOcp
{
    public decimal Calculate(Cart cart, string promoType) => promoType switch
    {
        "FIRST_ORDER" => cart.Subtotal * 0.10m,
        "BULK" => cart.ItemCount >= 10 ? cart.Subtotal * 0.05m : 0,
        // every new promotion = modify this method + redeploy + regression test
        _ => 0,
    };
}

// ---------------------------- OCP-COMPLIANT ----------------------------
public interface IDiscountRule
{
    string Name { get; }

    bool IsApplicable(Cart cart);

    decimal Calculate(Cart cart);
}

public sealed class FirstOrderDiscountRule : IDiscountRule
{
    public string Name => "First order 10%";

    public bool IsApplicable(Cart cart) => cart.IsFirstOrder;

    public decimal Calculate(Cart cart) => Math.Min(cart.Subtotal * 0.10m, 500m);
}

public sealed class BulkPurchaseDiscountRule(int minimumItems, decimal percent) : IDiscountRule
{
    public string Name => $"Bulk {percent}% (>= {minimumItems} items)";

    public bool IsApplicable(Cart cart) => cart.ItemCount >= minimumItems;

    public decimal Calculate(Cart cart) => cart.Subtotal * percent / 100m;
}

/// <summary>Added later for the festive sale - zero changes to DiscountEngine.</summary>
public sealed class BankCashbackDiscountRule(string bank, decimal flatCashback, decimal minimumSpend) : IDiscountRule
{
    public string Name => $"{bank} card cashback";

    public bool IsApplicable(Cart cart) => cart.PaymentCardBank == bank && cart.Subtotal >= minimumSpend;

    public decimal Calculate(Cart cart) => flatCashback;
}

/// <summary>Closed for modification: applies whatever rules it is given.</summary>
public sealed class DiscountEngine(IEnumerable<IDiscountRule> rules, decimal maxDiscountPercent)
{
    public IReadOnlyList<AppliedDiscount> Apply(Cart cart)
    {
        var cap = cart.Subtotal * maxDiscountPercent / 100m;
        var applied = new List<AppliedDiscount>();
        var running = 0m;

        foreach (var rule in rules.Where(r => r.IsApplicable(cart)))
        {
            var amount = Math.Min(rule.Calculate(cart), cap - running);
            if (amount <= 0) break;
            applied.Add(new AppliedDiscount(rule.Name, decimal.Round(amount, 2)));
            running += amount;
        }

        return applied;
    }
}
