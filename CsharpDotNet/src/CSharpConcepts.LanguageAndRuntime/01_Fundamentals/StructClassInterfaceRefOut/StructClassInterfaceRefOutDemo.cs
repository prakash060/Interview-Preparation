using CSharpConcepts.LanguageAndRuntime.Infrastructure;

namespace CSharpConcepts.LanguageAndRuntime.Fundamentals.StructClassInterfaceRefOut;

public sealed class StructClassInterfaceRefOutDemo : IConceptDemo
{
    public string Category => "C# Fundamentals";

    public string Title => "struct vs class vs interface, ref / out / in";

    public Task RunAsync(CancellationToken cancellationToken = default)
    {
        DemoConsole.Section("struct = value semantics, class = reference semantics");
        var price = new Money(499.99m, "INR");
        var copyOfPrice = price; // full copy of the value
        DemoConsole.Info($"Money copy is an independent value: {price} == {copyOfPrice} -> {price == copyOfPrice}");

        var order = new Order("CUST-1001", "INR");
        var sameOrder = order; // copies only the reference
        sameOrder.AddLine("SKU-HEADPHONES", 2, price);
        DemoConsole.Info($"Order mutated through 2nd reference, original sees {order.Lines.Count} line(s), total {order.Total}");

        DemoConsole.Section("Interface: default method + static abstract member");
        IHasTotal totalled = order;
        DemoConsole.Info($"Free shipping above INR 500? {totalled.QualifiesForFreeShipping(500m)}");
        DemoConsole.Info($"Document number via static abstract: {Order.FormatNumber<Order>(42)}");

        DemoConsole.Section("Pitfall: mutable struct inside a List");
        var counters = new List<MutableStockCounter> { new() { Available = 10 } };
        var counterCopy = counters[0]; // indexer returns a COPY
        counterCopy.Reserve(3);
        DemoConsole.Info($"After reserving on the copy, list still has {counters[0].Available} (copy has {counterCopy.Available})");
        DemoConsole.Note("Keep structs immutable (readonly struct) to make this bug impossible.");

        DemoConsole.Section("out: Try-pattern for partner invoice feed");
        foreach (var raw in new[] { "INV-2026-APAC-000123", "INV-20X6-EU-1", "garbage" })
        {
            var parsed = InvoiceParameterPassing.TryParseInvoiceNumber(raw, out var invoice);
            DemoConsole.Info($"{raw,-22} -> {(parsed ? invoice.ToString() : "rejected")}");
        }

        DemoConsole.Section("ref: discount applied to caller's variable");
        var cartTotal = 2_000m;
        InvoiceParameterPassing.ApplyLoyaltyDiscount(ref cartTotal, 10);
        DemoConsole.Info($"Cart total after 10% loyalty discount: {cartTotal:N2}");

        DemoConsole.Section("in: large readonly struct passed by reference");
        var tax = new TaxContext(0.18m, 0.01m, 0.005m, isExportOrder: false, isTaxExemptCustomer: false, "KA");
        DemoConsole.Info($"Tax on 1,800.00 = {InvoiceParameterPassing.CalculateTax(1_800m, in tax):N2}");

        DemoConsole.Section("ref return / ref local: decrement a seat counter in place");
        var inventory = new FlightSeatInventory(economy: 150, premiumEconomy: 24, business: 8);
        ref var businessSeats = ref inventory.SeatsFor(FlightSeatInventory.Cabin.Business);
        businessSeats -= 2;
        DemoConsole.Info($"After booking 2 business seats: {inventory}");

        return Task.CompletedTask;
    }
}
