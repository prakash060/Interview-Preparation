// =====================================================================================
// REAL-TIME SCENARIO: Observability for the checkout flow (the "three pillars")
// -------------------------------------------------------------------------------------
// When checkout conversion drops at 9 PM, on-call needs to answer within minutes:
//   LOGS    - what happened? Structured logs with a correlation id (high-performance
//             source-generated LoggerMessage methods - no boxing, no string formatting when
//             the level is disabled).
//   METRICS - how much / how often? orders placed per tenant, order value histogram,
//             in-flight checkouts (System.Diagnostics.Metrics via IMeterFactory).
//   TRACES  - where did the time go? Activities spanning API -> DB -> payment provider,
//             exported via OpenTelemetry (OTLP to Jaeger/Tempo/Azure Monitor/App Insights).
//
// Interview talking points:
//   - Structured logging: message TEMPLATES with named placeholders, not interpolation.
//   - Log levels discipline; never log secrets/PII (mask card numbers, emails).
//   - High-cardinality tags (user id) in traces/logs, NOT in metric dimensions.
//   - OpenTelemetry = vendor-neutral standard; W3C traceparent propagates context.
// =====================================================================================

using System.Diagnostics;
using System.Diagnostics.Metrics;

namespace CSharpConcepts.WebApi.LoggingTelemetryHealthChecks;

public sealed class OrderTelemetry : IDisposable
{
    public const string SourceName = "CSharpConcepts.WebApi.Checkout";

    public static readonly ActivitySource ActivitySource = new(SourceName, "1.0.0");

    private readonly Meter _meter;
    private readonly Counter<long> _ordersPlaced;
    private readonly Histogram<double> _orderValue;
    private readonly UpDownCounter<int> _checkoutsInFlight;

    public OrderTelemetry(IMeterFactory meterFactory)
    {
        _meter = meterFactory.Create(SourceName, "1.0.0");
        _ordersPlaced = _meter.CreateCounter<long>("checkout.orders.placed", unit: "{order}", description: "Orders successfully placed");
        _orderValue = _meter.CreateHistogram<double>("checkout.order.value", unit: "INR", description: "Order value distribution");
        _checkoutsInFlight = _meter.CreateUpDownCounter<int>("checkout.in_flight", unit: "{checkout}", description: "Checkouts currently processing");
    }

    public IDisposable TrackInFlight()
    {
        _checkoutsInFlight.Add(1);
        return new InFlightScope(_checkoutsInFlight);
    }

    public void RecordOrderPlaced(string tenantId, string paymentMethod, decimal value)
    {
        // Low-cardinality dimensions only (tenant, payment method) - never order/user ids.
        var tags = new TagList { { "tenant", tenantId }, { "payment.method", paymentMethod } };
        _ordersPlaced.Add(1, tags);
        _orderValue.Record((double)value, tags);
    }

    public void Dispose() => _meter.Dispose();

    private sealed class InFlightScope(UpDownCounter<int> counter) : IDisposable
    {
        public void Dispose() => counter.Add(-1);
    }
}

/// <summary>Source-generated, allocation-free logging methods with stable event ids.</summary>
public static partial class CheckoutLog
{
    [LoggerMessage(EventId = 1000, Level = LogLevel.Information, Message = "Checkout started for tenant {TenantId} with {ItemCount} item(s)")]
    public static partial void CheckoutStarted(ILogger logger, string tenantId, int itemCount);

    [LoggerMessage(EventId = 1001, Level = LogLevel.Information, Message = "Order {OrderId} placed: {Amount} INR via {PaymentMethod} in {ElapsedMs} ms")]
    public static partial void OrderPlaced(ILogger logger, Guid orderId, decimal amount, string paymentMethod, double elapsedMs);

    [LoggerMessage(EventId = 1002, Level = LogLevel.Warning, Message = "Payment declined for tenant {TenantId}: {Reason}")]
    public static partial void PaymentDeclined(ILogger logger, string tenantId, string reason);
}
