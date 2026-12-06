using CSharpConcepts.LanguageAndRuntime.Infrastructure;
using CSharpConcepts.LanguageAndRuntime.SolidPrinciples.DependencyInversion;
using CSharpConcepts.LanguageAndRuntime.SolidPrinciples.InterfaceSegregation;
using CSharpConcepts.LanguageAndRuntime.SolidPrinciples.LiskovSubstitution;
using CSharpConcepts.LanguageAndRuntime.SolidPrinciples.OpenClosed;
using CSharpConcepts.LanguageAndRuntime.SolidPrinciples.SingleResponsibility;

namespace CSharpConcepts.LanguageAndRuntime.SolidPrinciples;

public sealed class SolidPrinciplesDemo : IConceptDemo
{
    public string Category => "SOLID";

    public string Title => "SOLID principles (e-commerce invoicing, promotions, notifications)";

    public async Task RunAsync(CancellationToken cancellationToken = default)
    {
        DemoConsole.Section("S - Single Responsibility: invoice calculate / render / store / send");
        var repository = new InMemoryInvoiceRepository();
        var invoiceService = new InvoiceService(new InvoiceCalculator(0.18m), new InvoiceDocumentRenderer(), repository, new EmailInvoiceSender());
        var (document, status) = invoiceService.Issue("INV-2026-0001", "asha@example.com",
            [new("Wireless mouse", 2, 799m), new("Mechanical keyboard", 1, 4_499m)]);
        Console.WriteLine(document);
        DemoConsole.Info(status);

        DemoConsole.Section("O - Open/Closed: add promotions without editing the engine");
        var engine = new DiscountEngine(
            [
                new FirstOrderDiscountRule(),
                new BulkPurchaseDiscountRule(minimumItems: 10, percent: 5),
                new BankCashbackDiscountRule("HDFC", flatCashback: 750m, minimumSpend: 5_000m), // festive add-on
            ],
            maxDiscountPercent: 20);
        var cart = new Cart("CUST-9", IsFirstOrder: true, ItemCount: 12, Subtotal: 8_000m, PaymentCardBank: "HDFC");
        foreach (var discount in engine.Apply(cart))
        {
            DemoConsole.Info($"{discount.RuleName,-28} -{discount.Amount:N2}");
        }

        DemoConsole.Section("L - Liskov Substitution: every channel honours the same contract");
        var longBody = "Your order ORD-7781 containing 3 items (Wireless mouse, Mechanical keyboard, USB-C hub) has been shipped via BlueDart and will arrive by Friday 6 PM. Track it any time.";
        var notification = new OrderNotification("ORD-7781", "+91-98XXXXXX01", "Order shipped", longBody);
        foreach (var line in new OrderStatusNotifier([new EmailChannel(), new SmsChannel(), new PushChannel()]).NotifyAll(notification))
        {
            DemoConsole.Info(line);
        }

        try
        {
            NotificationChannel_Base violating = new SmsChannel_ViolatesLsp();
            violating.Send(longBody);
        }
        catch (ArgumentException ex)
        {
            DemoConsole.Warn($"Violating subtype broke the caller: {ex.Message}");
        }

        DemoConsole.Section("I - Interface Segregation: role interfaces per client");
        var store = new InMemoryOrderStore();
        IOrderWriter checkout = store;
        var orderId = checkout.Create("CUST-9", 6_097m);
        checkout.Create("CUST-9", 1_250m);
        checkout.Cancel(orderId);
        DemoConsole.Info($"History page (IOrderReader): {new OrderHistoryPage(store).Render("CUST-9")}");
        Console.WriteLine(new MonthEndFinanceExportJob(store).Run());

        DemoConsole.Section("D - Dependency Inversion: swap gateways in the composition root");
        var outbox = new List<string>();
        IPaymentGateway[] gateways = [new RazorpayPaymentGateway(), new RetryingPaymentGateway(new StripePaymentGateway(), maxAttempts: 3)];
        foreach (var gateway in gateways)
        {
            var checkoutService = new CheckoutService(gateway, new ConsoleConfirmationSender(outbox));
            DemoConsole.Info(await checkoutService.CheckoutAsync(new CheckoutRequest("ORD-5001", "ravi@example.com", 2_999m), cancellationToken));
        }

        outbox.ForEach(DemoConsole.Info);
    }
}
