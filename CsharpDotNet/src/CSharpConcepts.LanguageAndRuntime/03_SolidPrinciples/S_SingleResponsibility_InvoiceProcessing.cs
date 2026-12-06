// =====================================================================================
// S - SINGLE RESPONSIBILITY PRINCIPLE
// "A class should have one, and only one, reason to change." (one actor it serves)
// -------------------------------------------------------------------------------------
// REAL-TIME SCENARIO: Generating invoices after an order is delivered.
//
// PROBLEM: InvoiceManager_ViolatesSrp calculates tax, formats the PDF text, saves to the DB
// and e-mails the customer. The finance team (tax rules), the design team (layout), the DBA
// (storage) and the CRM team (e-mail provider) all force changes to the SAME class -> merge
// conflicts, risky deployments, impossible unit testing.
//
// SOLUTION: one class per responsibility, composed by a thin orchestrator (InvoiceService).
// =====================================================================================

namespace CSharpConcepts.LanguageAndRuntime.SolidPrinciples.SingleResponsibility;

public sealed record InvoiceLine(string Description, int Quantity, decimal UnitPrice);

public sealed record Invoice(string InvoiceNumber, string CustomerEmail, IReadOnlyList<InvoiceLine> Lines, decimal Subtotal, decimal Tax)
{
    public decimal Total => Subtotal + Tax;
}

// ---------------------------- VIOLATION ----------------------------
public sealed class InvoiceManager_ViolatesSrp
{
    public string GenerateAndSend(string customerEmail, IReadOnlyList<InvoiceLine> lines)
    {
        var subtotal = lines.Sum(l => l.Quantity * l.UnitPrice);          // reason to change #1: tax rules
        var tax = subtotal * 0.18m;
        var document = $"INVOICE\nTotal: {subtotal + tax:N2}";              // reason #2: layout
        File.AppendAllText(Path.GetTempFileName(), document);               // reason #3: storage
        Console.WriteLine($"SMTP -> {customerEmail}");                      // reason #4: e-mail provider
        return document;
    }
}

// ---------------------------- SRP-COMPLIANT ----------------------------
public sealed class InvoiceCalculator(decimal taxRate)
{
    public Invoice Calculate(string invoiceNumber, string customerEmail, IReadOnlyList<InvoiceLine> lines)
    {
        var subtotal = lines.Sum(l => l.Quantity * l.UnitPrice);
        return new Invoice(invoiceNumber, customerEmail, lines, subtotal, decimal.Round(subtotal * taxRate, 2));
    }
}

public sealed class InvoiceDocumentRenderer
{
    public string Render(Invoice invoice)
    {
        var lines = string.Join(Environment.NewLine, invoice.Lines.Select(l => $"    {l.Description,-20} {l.Quantity,3} x {l.UnitPrice,10:N2}"));
        return $"""
            INVOICE {invoice.InvoiceNumber}
            {lines}
                Subtotal {invoice.Subtotal,28:N2}
                Tax      {invoice.Tax,28:N2}
                TOTAL    {invoice.Total,28:N2}
            """;
    }
}

public interface IInvoiceRepository
{
    void Save(Invoice invoice);
}

public sealed class InMemoryInvoiceRepository : IInvoiceRepository
{
    private readonly Dictionary<string, Invoice> _store = [];

    public int Count => _store.Count;

    public void Save(Invoice invoice) => _store[invoice.InvoiceNumber] = invoice;
}

public interface IInvoiceSender
{
    string Send(Invoice invoice, string document);
}

public sealed class EmailInvoiceSender : IInvoiceSender
{
    public string Send(Invoice invoice, string document) => $"E-mailed {invoice.InvoiceNumber} ({document.Length} chars) to {invoice.CustomerEmail}";
}

/// <summary>Orchestrator: coordinates, but owns none of the business rules itself.</summary>
public sealed class InvoiceService(InvoiceCalculator calculator, InvoiceDocumentRenderer renderer, IInvoiceRepository repository, IInvoiceSender sender)
{
    public (string Document, string DeliveryStatus) Issue(string invoiceNumber, string customerEmail, IReadOnlyList<InvoiceLine> lines)
    {
        var invoice = calculator.Calculate(invoiceNumber, customerEmail, lines);
        var document = renderer.Render(invoice);
        repository.Save(invoice);
        return (document, sender.Send(invoice, document));
    }
}
