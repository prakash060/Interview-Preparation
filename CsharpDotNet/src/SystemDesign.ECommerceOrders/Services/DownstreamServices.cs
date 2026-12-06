// =====================================================================================
// Simplified Inventory, Payment and Shipping "services". In a real deployment each is its own
// deployable with its own database; here they are classes so the saga can be run locally.
// =====================================================================================

using System.Collections.Concurrent;
using SystemDesign.ECommerceOrders.Domain;

namespace SystemDesign.ECommerceOrders.Services;

/// <summary>
/// Inventory: never oversell. Reservation is an atomic check-and-decrement across ALL lines
/// (all-or-nothing). SQL equivalent per line: UPDATE Stock SET Available = Available - @qty,
/// Reserved = Reserved + @qty WHERE Sku = @sku AND Available >= @qty (inside one transaction).
/// Production adds reservation TTLs so abandoned checkouts return stock automatically.
/// </summary>
public sealed class InventoryService
{
    private readonly Lock _sync = new();
    private readonly Dictionary<string, (int Available, int Reserved)> _stock = new(StringComparer.OrdinalIgnoreCase)
    {
        ["LAP-1001"] = (5, 0),
        ["PHN-2001"] = (50, 0),
        ["BOK-3001"] = (200, 0),
    };

    private readonly ConcurrentDictionary<Guid, OrderLine[]> _reservations = new();

    public bool TryReserve(Guid orderId, IReadOnlyList<OrderLine> lines, out string reason)
    {
        lock (_sync)
        {
            if (_reservations.ContainsKey(orderId))
            {
                reason = string.Empty;
                return true; // idempotent: already reserved for this order
            }

            foreach (var line in lines)
            {
                if (!_stock.TryGetValue(line.Sku, out var level) || level.Available < line.Quantity)
                {
                    reason = $"Insufficient stock for {line.Sku} (requested {line.Quantity}, available {(_stock.TryGetValue(line.Sku, out var l) ? l.Available : 0)})";
                    return false; // nothing was changed: all-or-nothing
                }
            }

            foreach (var line in lines)
            {
                var level = _stock[line.Sku];
                _stock[line.Sku] = (level.Available - line.Quantity, level.Reserved + line.Quantity);
            }

            _reservations[orderId] = [.. lines];
            reason = string.Empty;
            return true;
        }
    }

    /// <summary>Compensation: return reserved stock (idempotent).</summary>
    public void Release(Guid orderId)
    {
        lock (_sync)
        {
            if (!_reservations.TryRemove(orderId, out var lines)) return;
            foreach (var line in lines)
            {
                var level = _stock[line.Sku];
                _stock[line.Sku] = (level.Available + line.Quantity, level.Reserved - line.Quantity);
            }
        }
    }

    /// <summary>Reserved stock becomes "sold" once the order ships.</summary>
    public void Commit(Guid orderId)
    {
        lock (_sync)
        {
            if (!_reservations.TryRemove(orderId, out var lines)) return;
            foreach (var line in lines)
            {
                var level = _stock[line.Sku];
                _stock[line.Sku] = (level.Available, level.Reserved - line.Quantity);
            }
        }
    }

    public IReadOnlyDictionary<string, object> Snapshot()
    {
        lock (_sync)
        {
            return _stock.ToDictionary(kv => kv.Key, kv => (object)new { kv.Value.Available, kv.Value.Reserved });
        }
    }
}

/// <summary>
/// Payment: charges are idempotent per order (the order id is the PSP idempotency key), so a
/// redelivered "charge" command never charges twice.
/// </summary>
public sealed class PaymentService
{
    private readonly ConcurrentDictionary<Guid, string> _chargesByOrder = new();
    private readonly ConcurrentDictionary<string, decimal> _refunds = new();

    public async Task<(bool Success, string ReferenceOrReason)> ChargeAsync(Guid orderId, decimal amount, string paymentMethod, CancellationToken cancellationToken)
    {
        if (_chargesByOrder.TryGetValue(orderId, out var existing))
        {
            return (true, existing); // idempotency key hit - return the original result
        }

        await Task.Delay(100, cancellationToken); // PSP round trip
        if (paymentMethod == "card-declined" || amount > 5_00_000m)
        {
            return (false, paymentMethod == "card-declined" ? "Card declined by issuer" : "Amount exceeds risk limit");
        }

        var reference = $"pay_{orderId:N}"[..20];
        return (true, _chargesByOrder.GetOrAdd(orderId, reference));
    }

    public void Refund(string paymentReference, decimal amount) => _refunds.TryAdd(paymentReference, amount);

    public int RefundCount => _refunds.Count;
}

public sealed class ShippingService
{
    private readonly ConcurrentDictionary<Guid, string> _shipments = new();

    public async Task<string> CreateShipmentAsync(Guid orderId, CancellationToken cancellationToken)
    {
        await Task.Delay(50, cancellationToken);
        return _shipments.GetOrAdd(orderId, id => $"TRK{Math.Abs(id.GetHashCode()) % 1_000_000_000:D9}"); // idempotent
    }
}
