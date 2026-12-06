using CSharpConcepts.LanguageAndRuntime.Infrastructure;

namespace CSharpConcepts.LanguageAndRuntime.Fundamentals.AbstractClassVsInterface;

public sealed class AbstractClassVsInterfaceDemo : IConceptDemo
{
    public string Category => "C# Fundamentals";

    public string Title => "Abstract class vs interface (payment providers)";

    public Task RunAsync(CancellationToken cancellationToken = default)
    {
        PaymentProcessor[] processors =
        [
            new CardPaymentProcessor(),
            new UpiPaymentProcessor(),
            new GiftCardPaymentProcessor(giftCardBalance: 3_000m),
        ];

        DemoConsole.Section("Polymorphism through the abstract base (Template Method)");
        foreach (var processor in processors)
        {
            var token = processor is CardPaymentProcessor ? "tok_card_123" : "tok_generic";
            var result = processor.Process(new PaymentRequest("ORD-77", 2_499m, "INR", "IN", token));
            DemoConsole.Info($"{processor.ProviderName,-9} -> {result.Message}");

            // Capability check through an interface - not every provider can refund.
            if (result.Succeeded && processor is IRefundable refundable)
            {
                var refund = refundable.Refund(result.TransactionId!, 499m);
                DemoConsole.Info($"{"",-9}    partial refund {refund.Amount:N2} -> {refund.RefundId}");
            }
            else if (result.Succeeded)
            {
                DemoConsole.Info($"{"",-9}    refunds not supported (does not implement IRefundable)");
            }
        }

        DemoConsole.Section("Default interface method blocks a risky card payment");
        var card = new CardPaymentProcessor();
        var risky = card.Process(new PaymentRequest("ORD-99", 250_000m, "INR", "XX", "tok_card_999"));
        DemoConsole.Info($"Card (country XX, 2.5 lakh) -> {risky.Message}");

        DemoConsole.Section("Audit trail kept by the abstract base class");
        foreach (var entry in processors.SelectMany(p => p.AuditTrail).Concat(card.AuditTrail))
        {
            DemoConsole.Info(entry);
        }

        return Task.CompletedTask;
    }
}
