// =====================================================================================
// REAL-TIME SCENARIO: Logistics / shipment booking service
// -------------------------------------------------------------------------------------
// Each modern C# feature below is applied to a realistic shipping use case:
//
//  C# 9   records + with-expressions      -> immutable ShipmentAddress, non-destructive update
//  C# 9+  pattern matching (relational,   -> shipping cost rules, list patterns on tracking
//         property, list patterns C# 11)     events
//  C# 11  required members, raw strings   -> ShipmentRequest must have mandatory fields,
//                                            JSON label template without escaping
//  C# 11  generic math (INumber<T>)       -> one Sum() for kg (double) and parcels (int)
//  C# 12  primary constructors,           -> services with injected dependencies,
//         collection expressions             [..spread] syntax
//  C# 13  params collections              -> params ReadOnlySpan<T> without array allocation
//  C# 14  `field` keyword, extension       -> validated auto-properties, extension
//         members, null-conditional          properties on a type you don't own,
//         assignment                          `order?.Label = ...`
// =====================================================================================

using System.Numerics;

namespace CSharpConcepts.LanguageAndRuntime.Fundamentals.ModernCSharpFeatures;

// ---- Records: value equality, ToString, deconstruction, with-expression -----------------
public sealed record ShipmentAddress(string Line1, string City, string PostalCode, string CountryCode);

public enum ServiceLevel
{
    Economy,
    Express,
    SameDay,
}

// ---- required members + init: compiler forces callers to set mandatory data ------------
public sealed class ShipmentRequest
{
    public required string ShipmentId { get; init; }

    public required ShipmentAddress Destination { get; init; }

    public required double WeightKg { get; init; }

    public ServiceLevel ServiceLevel { get; init; } = ServiceLevel.Economy;

    public bool IsFragile { get; init; }

    // C# 14 `field` keyword: custom setter logic without declaring a backing field.
    public string? Label
    {
        get;
        set => field = value?.Trim().ToUpperInvariant();
    }
}

// ---- Primary constructor (C# 12): parameters are in scope for the whole class ------------
public sealed class ShippingCostCalculator(TimeProvider timeProvider, decimal fuelSurchargePercent)
{
    // Pattern matching: switch expression with property, relational and logical patterns.
    public decimal Calculate(ShipmentRequest request)
    {
        var baseCost = request switch
        {
            { WeightKg: <= 0 } => throw new ArgumentException("Weight must be positive."),
            { Destination.CountryCode: not "IN" } => 2_500m + (decimal)request.WeightKg * 400m,
            { ServiceLevel: ServiceLevel.SameDay, WeightKg: > 10 } => throw new InvalidOperationException("Same-day limited to 10 kg."),
            { ServiceLevel: ServiceLevel.SameDay } => 600m,
            { ServiceLevel: ServiceLevel.Express, WeightKg: < 2 } => 250m,
            { ServiceLevel: ServiceLevel.Express } => 250m + (decimal)(request.WeightKg - 2) * 60m,
            { WeightKg: < 0.5 } => 60m,
            _ => 60m + (decimal)request.WeightKg * 30m,
        };

        var fragileCharge = request.IsFragile ? 100m : 0m;
        var weekendCharge = timeProvider.GetLocalNow().DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday ? 50m : 0m;
        return decimal.Round((baseCost + fragileCharge + weekendCharge) * (1 + fuelSurchargePercent / 100m), 2);
    }
}

public static class TrackingEventInterpreter
{
    // List patterns (C# 11): match on the shape of a sequence of tracking events.
    public static string Describe(string[] events) => events switch
    {
        [] => "No tracking information yet",
        ["Booked"] => "Booked, awaiting pickup",
        ["Booked", .., "Delivered"] => "Delivered",
        [.., "Exception", _] or [.., "Exception"] => "Delivery exception - customer support notified",
        ["Booked", "PickedUp", .. var transit] => $"In transit ({transit.Length} scan(s) since pickup)",
        _ => "Unknown state",
    };
}

// ---- Generic math (C# 11): one algorithm for any numeric type --------------------------
public static class ShipmentMath
{
    public static T Total<T>(IEnumerable<T> values)
        where T : INumber<T>
    {
        var total = T.Zero;
        foreach (var value in values)
        {
            total += value;
        }

        return total;
    }

    // params collections (C# 13): no hidden array allocation for the caller.
    public static double HeaviestKg(params ReadOnlySpan<double> weights)
    {
        var max = 0d;
        foreach (var weight in weights)
        {
            max = Math.Max(max, weight);
        }

        return max;
    }
}

// ---- C# 14 extension members: extension PROPERTIES and methods in an `extension` block --
public static class ShipmentRequestExtensions
{
    extension(ShipmentRequest request)
    {
        public bool IsInternational => request.Destination.CountryCode != "IN";

        public string ToLabelJson() =>
            // Raw string literal with interpolation ($$ = braces need {{ }} to interpolate).
            $$"""
            {
              "shipmentId": "{{request.ShipmentId}}",
              "city": "{{request.Destination.City}}",
              "weightKg": {{request.WeightKg}},
              "service": "{{request.ServiceLevel}}"
            }
            """;
    }

    extension(IEnumerable<ShipmentRequest> shipments)
    {
        public double TotalWeightKg => ShipmentMath.Total(shipments.Select(s => s.WeightKg));
    }
}
