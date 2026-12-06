// =====================================================================================
// I - INTERFACE SEGREGATION PRINCIPLE
// "Clients should not be forced to depend on methods they do not use."
// -------------------------------------------------------------------------------------
// REAL-TIME SCENARIO: Order management module used by three different clients:
//   - Customer-facing order history page   -> only READS orders
//   - Checkout service                     -> CREATES and CANCELS orders
//   - Finance month-end job                -> EXPORTS orders to CSV
//
// PROBLEM: a single fat IOrderManagement interface forces the read-only reporting adapter
// to implement Create/Cancel by throwing NotImplementedException (also an LSP violation),
// and every change to export signatures recompiles/redeploys the history page.
//
// SOLUTION: small, role-based interfaces. One class may implement several of them; each
// client depends only on the role it needs.
// =====================================================================================

namespace CSharpConcepts.LanguageAndRuntime.SolidPrinciples.InterfaceSegregation;

public sealed record OrderSummary(string OrderId, string CustomerId, decimal Total, string Status);

// ---------------------------- VIOLATION ----------------------------
public interface IOrderManagement_Fat
{
    OrderSummary? GetById(string orderId);

    IReadOnlyList<OrderSummary> GetByCustomer(string customerId);

    string Create(string customerId, decimal total);

    void Cancel(string orderId);

    string ExportCsv(DateOnly from, DateOnly to);
}

public sealed class ReadReplicaOrderReader_ViolatesIsp : IOrderManagement_Fat
{
    public OrderSummary? GetById(string orderId) => null;

    public IReadOnlyList<OrderSummary> GetByCustomer(string customerId) => [];

    public string Create(string customerId, decimal total) => throw new NotImplementedException("Read replica!");

    public void Cancel(string orderId) => throw new NotImplementedException("Read replica!");

    public string ExportCsv(DateOnly from, DateOnly to) => throw new NotImplementedException();
}

// ---------------------------- ISP-COMPLIANT ----------------------------
public interface IOrderReader
{
    OrderSummary? GetById(string orderId);

    IReadOnlyList<OrderSummary> GetByCustomer(string customerId);
}

public interface IOrderWriter
{
    string Create(string customerId, decimal total);

    void Cancel(string orderId);
}

public interface IOrderExporter
{
    string ExportCsv();
}

/// <summary>Primary store implements all roles; clients still see only what they need.</summary>
public sealed class InMemoryOrderStore : IOrderReader, IOrderWriter, IOrderExporter
{
    private readonly Dictionary<string, OrderSummary> _orders = [];
    private int _sequence;

    public OrderSummary? GetById(string orderId) => _orders.GetValueOrDefault(orderId);

    public IReadOnlyList<OrderSummary> GetByCustomer(string customerId) => [.. _orders.Values.Where(o => o.CustomerId == customerId)];

    public string Create(string customerId, decimal total)
    {
        var id = $"ORD-{++_sequence:D5}";
        _orders[id] = new OrderSummary(id, customerId, total, "Placed");
        return id;
    }

    public void Cancel(string orderId)
    {
        if (_orders.TryGetValue(orderId, out var order))
        {
            _orders[orderId] = order with { Status = "Cancelled" };
        }
    }

    public string ExportCsv() =>
        "OrderId,CustomerId,Total,Status" + Environment.NewLine +
        string.Join(Environment.NewLine, _orders.Values.Select(o => $"{o.OrderId},{o.CustomerId},{o.Total},{o.Status}"));
}

/// <summary>Customer UI: depends only on IOrderReader.</summary>
public sealed class OrderHistoryPage(IOrderReader reader)
{
    public string Render(string customerId) =>
        string.Join(" | ", reader.GetByCustomer(customerId).Select(o => $"{o.OrderId} {o.Status} {o.Total:N2}"));
}

/// <summary>Finance job: depends only on IOrderExporter.</summary>
public sealed class MonthEndFinanceExportJob(IOrderExporter exporter)
{
    public string Run() => exporter.ExportCsv();
}
