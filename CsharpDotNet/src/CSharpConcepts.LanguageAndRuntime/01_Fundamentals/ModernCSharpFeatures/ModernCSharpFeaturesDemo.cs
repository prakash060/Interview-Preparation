using CSharpConcepts.LanguageAndRuntime.Infrastructure;

namespace CSharpConcepts.LanguageAndRuntime.Fundamentals.ModernCSharpFeatures;

public sealed class ModernCSharpFeaturesDemo : IConceptDemo
{
    public string Category => "C# Fundamentals";

    public string Title => "Modern C# features C# 9 -> 14 (shipment booking)";

    public Task RunAsync(CancellationToken cancellationToken = default)
    {
        DemoConsole.Section("Records: value equality and non-destructive mutation");
        var home = new ShipmentAddress("12 MG Road", "Bengaluru", "560001", "IN");
        var office = home with { Line1 = "Tech Park, Tower B" };
        DemoConsole.Info($"{office}");
        DemoConsole.Info($"Same values are equal: {home == new ShipmentAddress("12 MG Road", "Bengaluru", "560001", "IN")}");
        var (_, city, postalCode, _) = office; // deconstruction
        DemoConsole.Info($"Deconstructed city/postal: {city} {postalCode}");

        DemoConsole.Section("required members + `field` keyword (C# 14)");
        var express = new ShipmentRequest
        {
            ShipmentId = "SHP-1001",
            Destination = home,
            WeightKg = 3.5,
            ServiceLevel = ServiceLevel.Express,
            IsFragile = true,
            Label = "  handle with care ",
        };
        DemoConsole.Info($"Label normalised by setter: '{express.Label}'");

        DemoConsole.Section("Primary constructor + switch-expression pattern matching");
        var calculator = new ShippingCostCalculator(TimeProvider.System, fuelSurchargePercent: 12);
        ShipmentRequest[] shipments =
        [
            express,
            new() { ShipmentId = "SHP-1002", Destination = home, WeightKg = 0.3 },
            new() { ShipmentId = "SHP-1003", Destination = home with { CountryCode = "SG", City = "Singapore" }, WeightKg = 1.2 },
        ];
        foreach (var shipment in shipments)
        {
            DemoConsole.Info($"{shipment.ShipmentId} ({shipment.ServiceLevel}, {shipment.WeightKg} kg, intl={shipment.IsInternational}) -> INR {calculator.Calculate(shipment):N2}");
        }

        DemoConsole.Section("List patterns on tracking events");
        string[][] timelines =
        [
            [],
            ["Booked"],
            ["Booked", "PickedUp", "HubBLR", "HubDEL"],
            ["Booked", "PickedUp", "HubBLR", "Exception"],
            ["Booked", "PickedUp", "OutForDelivery", "Delivered"],
        ];
        foreach (var timeline in timelines)
        {
            DemoConsole.Info($"[{string.Join(", ", timeline)}] -> {TrackingEventInterpreter.Describe(timeline)}");
        }

        DemoConsole.Section("Collection expressions, spread, generic math, params span");
        int[] morningPickups = [12, 8, 15];
        int[] eveningPickups = [7, 9];
        int[] allPickups = [.. morningPickups, .. eveningPickups, 4];
        DemoConsole.Info($"Total parcels (int via INumber<T>): {ShipmentMath.Total(allPickups)}");
        DemoConsole.Info($"Total weight (double via extension property): {shipments.TotalWeightKg} kg");
        DemoConsole.Info($"Heaviest (params ReadOnlySpan): {ShipmentMath.HeaviestKg(3.5, 0.3, 1.2)} kg");

        DemoConsole.Section("Null-conditional assignment (C# 14) and raw string literal JSON");
        ShipmentRequest? maybeShipment = shipments.FirstOrDefault(s => s.ShipmentId == "SHP-1002");
        maybeShipment?.Label = "priority"; // assigns only if not null
        ShipmentRequest? missing = null;
        missing?.Label = "never assigned";  // no NullReferenceException
        DemoConsole.Info($"SHP-1002 label: {maybeShipment?.Label}");
        Console.WriteLine(express.ToLabelJson());

        return Task.CompletedTask;
    }
}
