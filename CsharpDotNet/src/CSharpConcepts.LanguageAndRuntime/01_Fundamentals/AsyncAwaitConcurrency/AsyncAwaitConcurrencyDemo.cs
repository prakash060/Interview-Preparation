using System.Diagnostics;
using CSharpConcepts.LanguageAndRuntime.Infrastructure;

namespace CSharpConcepts.LanguageAndRuntime.Fundamentals.AsyncAwaitConcurrency;

public sealed class AsyncAwaitConcurrencyDemo : IConceptDemo
{
    public string Category => "C# Fundamentals";

    public string Title => "async/await & concurrency (flight meta-search, booking pipeline)";

    public async Task RunAsync(CancellationToken cancellationToken = default)
    {
        IFlightSupplier[] suppliers =
        [
            new SimulatedFlightSupplier("IndiGoApi", TimeSpan.FromMilliseconds(120), 4_500m),
            new SimulatedFlightSupplier("AirIndiaApi", TimeSpan.FromMilliseconds(250), 5_200m),
            new SimulatedFlightSupplier("SlowAggregator", TimeSpan.FromSeconds(3), 3_900m),
            new SimulatedFlightSupplier("BrokenPartner", TimeSpan.FromMilliseconds(50), 0m, fails: true),
        ];
        var aggregator = new FlightPriceAggregator(suppliers, perSupplierTimeout: TimeSpan.FromMilliseconds(500));

        DemoConsole.Section("Task.WhenAll fan-out with per-supplier timeout & failure isolation");
        var stopwatch = Stopwatch.StartNew();
        var outcomes = await aggregator.SearchAsync("BLR-DEL", cancellationToken);
        foreach (var outcome in outcomes)
        {
            DemoConsole.Info($"{outcome.Supplier,-15} {outcome.Status,-50} {outcome.Quote?.Fare,8:N0} ({outcome.Elapsed.TotalMilliseconds:N0} ms)");
        }

        DemoConsole.Info($"Total wall time ~{stopwatch.ElapsedMilliseconds} ms (not the sum of all latencies)");

        DemoConsole.Section("IAsyncEnumerable + Task.WhenEach: render results as they arrive");
        await foreach (var outcome in aggregator.StreamAsync("BOM-GOI", cancellationToken))
        {
            DemoConsole.Info($"arrived: {outcome.Supplier} -> {outcome.Status}");
        }

        DemoConsole.Section("SemaphoreSlim throttling a rate-limited partner (max 3 concurrent)");
        using var throttled = new ThrottledSupplierClient(suppliers[0], maxConcurrentCalls: 3);
        await Task.WhenAll(Enumerable.Range(1, 12).Select(i => throttled.GetQuoteAsync($"ROUTE-{i}", cancellationToken)));
        DemoConsole.Info($"Peak concurrency observed: {throttled.PeakConcurrency}");

        DemoConsole.Section("Parallel.ForEachAsync bounded refresh of 20 routes");
        var fastAggregator = new FlightPriceAggregator(suppliers[..2], TimeSpan.FromSeconds(1));
        var refreshed = await fastAggregator.RefreshRoutesAsync(Enumerable.Range(1, 20).Select(i => $"R{i}"), 5, cancellationToken);
        DemoConsole.Info($"Routes refreshed: {refreshed}");

        DemoConsole.Section("Channel<T> producer/consumer with back-pressure");
        var pipeline = new BookingEventPipeline(capacity: 5);
        var consumers = pipeline.StartConsumersAsync(consumerCount: 3, cancellationToken);
        for (var i = 1; i <= 15; i++)
        {
            await pipeline.PublishAsync(new BookingConfirmed($"PNR{i:D4}", $"user{i}@example.com", DateTime.UtcNow), cancellationToken);
        }

        pipeline.CompletePublishing();
        await consumers;
        DemoConsole.Info($"Confirmations sent: {pipeline.ProcessedLog.Count} (sample: {pipeline.ProcessedLog.First()})");

        DemoConsole.Section("Race condition vs Lock vs Interlocked (1,000 concurrent earn-points)");
        var wallet = new LoyaltyWallet();
        Parallel.For(0, 1_000, _ =>
        {
            wallet.EarnUnsafe(10);
            wallet.EarnWithLock(10);
            wallet.EarnWithInterlocked(10);
        });
        DemoConsole.Info($"Expected 10,000 | unsafe {wallet.UnsafeBalance:N0} | lock {wallet.LockedBalance:N0} | interlocked {wallet.InterlockedBalance:N0}");

        DemoConsole.Section("ValueTask: allocation-free cache hits");
        var rates = new ExchangeRateCache(async (_, token) =>
        {
            await Task.Delay(50, token);
            return 83.25m;
        });
        for (var i = 0; i < 5; i++)
        {
            await rates.GetRateAsync("USD-INR", cancellationToken);
        }

        DemoConsole.Info($"5 lookups, provider called {rates.ProviderCalls} time(s)");
        DemoConsole.Note("See AsyncPitfalls in ConcurrencyPrimitivesAndPitfalls.cs for .Result, async void, fire-and-forget fixes.");
    }
}
