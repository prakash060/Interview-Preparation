// =====================================================================================
// Shared domain used by every concept in this Web API: a multi-tenant online store with a
// product catalog and orders. Storage is in-memory with simulated database latency so
// caching, resilience and performance effects are visible without external infrastructure.
// =====================================================================================

using System.Collections.Concurrent;
using CSharpConcepts.WebApi.ExceptionHandling;

namespace CSharpConcepts.WebApi.SharedDomain;

public sealed record Product(string Sku, string Name, string Category, decimal Price, int StockQuantity, DateTimeOffset LastModifiedUtc);

public enum OrderStatus
{
    Placed,
    Paid,
    Shipped,
    Cancelled,
}

public sealed record OrderLine(string Sku, int Quantity, decimal UnitPrice);

public sealed record Order(Guid Id, string TenantId, string CustomerId, IReadOnlyList<OrderLine> Lines, OrderStatus Status, DateTimeOffset CreatedAtUtc)
{
    public decimal Total => Lines.Sum(l => l.Quantity * l.UnitPrice);
}

/// <summary>Product catalog "database". Every read costs ~150 ms to make caching visible.</summary>
public sealed class ProductCatalog(TimeProvider timeProvider)
{
    public static readonly TimeSpan SimulatedDatabaseLatency = TimeSpan.FromMilliseconds(150);

    private readonly ConcurrentDictionary<string, Product> _products = new(
        new[]
        {
            new Product("LAP-1001", "UltraBook 14", "electronics", 89_999m, 25, DateTimeOffset.UtcNow),
            new Product("LAP-1002", "Gaming Laptop 16", "electronics", 1_49_999m, 8, DateTimeOffset.UtcNow),
            new Product("PHN-2001", "Smartphone X", "electronics", 54_999m, 120, DateTimeOffset.UtcNow),
            new Product("BOK-3001", "Clean Architecture", "books", 1_299m, 300, DateTimeOffset.UtcNow),
            new Product("BOK-3002", "Designing Data-Intensive Applications", "books", 2_499m, 150, DateTimeOffset.UtcNow),
            new Product("HOM-4001", "Air Purifier", "home", 12_999m, 40, DateTimeOffset.UtcNow),
        }.ToDictionary(p => p.Sku));

    public int DatabaseReads { get; private set; }

    public async Task<Product?> FindAsync(string sku, CancellationToken cancellationToken)
    {
        await SimulateDatabaseRoundTripAsync(cancellationToken);
        return _products.GetValueOrDefault(sku);
    }

    public async Task<Product> GetRequiredAsync(string sku, CancellationToken cancellationToken) =>
        await FindAsync(sku, cancellationToken) ?? throw new NotFoundException("Product", sku);

    public async Task<IReadOnlyList<Product>> ListAsync(string? category, CancellationToken cancellationToken)
    {
        await SimulateDatabaseRoundTripAsync(cancellationToken);
        return [.. _products.Values
            .Where(p => category is null || p.Category.Equals(category, StringComparison.OrdinalIgnoreCase))
            .OrderBy(p => p.Sku)];
    }

    public Product Add(string sku, string name, string category, decimal price, int stock)
    {
        var product = new Product(sku, name, category, price, stock, timeProvider.GetUtcNow());
        if (!_products.TryAdd(sku, product))
        {
            throw new BusinessRuleViolationException("DuplicateSku", $"A product with SKU '{sku}' already exists.");
        }

        return product;
    }

    public Product UpdatePrice(string sku, decimal newPrice)
    {
        var existing = _products.GetValueOrDefault(sku) ?? throw new NotFoundException("Product", sku);
        var updated = existing with { Price = newPrice, LastModifiedUtc = timeProvider.GetUtcNow() };
        _products[sku] = updated;
        return updated;
    }

    private async Task SimulateDatabaseRoundTripAsync(CancellationToken cancellationToken)
    {
        DatabaseReads++;
        await Task.Delay(SimulatedDatabaseLatency, timeProvider, cancellationToken);
    }
}

/// <summary>In-memory order store with tenant isolation.</summary>
public sealed class OrderRepository(TimeProvider timeProvider)
{
    private readonly ConcurrentDictionary<Guid, Order> _orders = new();

    public Order Place(string tenantId, string customerId, IReadOnlyList<OrderLine> lines)
    {
        var order = new Order(Guid.NewGuid(), tenantId, customerId, lines, OrderStatus.Placed, timeProvider.GetUtcNow());
        _orders[order.Id] = order;
        return order;
    }

    public Order GetRequired(Guid id, string tenantId) =>
        _orders.TryGetValue(id, out var order) && order.TenantId == tenantId
            ? order
            : throw new NotFoundException("Order", id.ToString()); // never reveal other tenants' orders

    public IEnumerable<Order> All() => _orders.Values.OrderBy(o => o.CreatedAtUtc).ThenBy(o => o.Id);

    public void SeedDemoOrders(int count)
    {
        for (var i = 0; i < count; i++)
        {
            Place(i % 2 == 0 ? "tenant-acme" : "tenant-globex", $"CUST-{i % 50:D3}", [new OrderLine("BOK-3001", 1 + i % 3, 1_299m)]);
        }
    }
}
