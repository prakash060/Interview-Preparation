using System.Diagnostics;
using CSharpConcepts.LanguageAndRuntime.Infrastructure;

namespace CSharpConcepts.LanguageAndRuntime.PerformanceTuning;

/// <summary>
/// Quick, indicative comparison using Stopwatch + allocation counters. For trustworthy numbers
/// use the BenchmarkDotNet suite: <c>dotnet run -c Release -- bench</c>.
/// </summary>
public sealed class PerformanceTuningDemo : IConceptDemo
{
    public string Category => "Performance";

    public string Title => "Performance tuning (catalog hot paths, quick view)";

    public Task RunAsync(CancellationToken cancellationToken = default)
    {
        DemoConsole.Note("Indicative only (Debug build, no warm-up isolation). Use 'bench' in Release for real numbers.");

        var csv = new CsvLineBuildingBenchmarks();
        Measure("CSV line: string +=", 2_000, () => csv.StringConcatenation());
        Measure("CSV line: StringBuilder", 2_000, () => csv.StringBuilderAppend());

        var lookup = new BlockedSkuLookupBenchmarks();
        lookup.Setup();
        Measure("Blocked SKU: List.Contains", 20_000, () => lookup.ListContains());
        Measure("Blocked SKU: FrozenSet.Contains", 20_000, () => lookup.FrozenSetContains());

        var buffers = new ExportBufferBenchmarks();
        Measure("Export chunk: new byte[64K]", 2_000, () => buffers.NewBufferPerChunk());
        Measure("Export chunk: ArrayPool", 2_000, () => buffers.ArrayPoolRentReturn());

        var totals = new OrderTotalBenchmarks();
        Measure("Order total: LINQ Where/Sum", 5_000, () => totals.LinqWhereSum());
        Measure("Order total: span loop", 5_000, () => totals.ForLoopOverSpan());

        return Task.CompletedTask;
    }

    private static void Measure(string name, int iterations, Func<object> action)
    {
        action(); // warm-up / JIT
        var allocatedBefore = GC.GetAllocatedBytesForCurrentThread();
        var stopwatch = Stopwatch.StartNew();
        for (var i = 0; i < iterations; i++) action();
        stopwatch.Stop();
        var allocated = GC.GetAllocatedBytesForCurrentThread() - allocatedBefore;
        DemoConsole.Info($"{name,-34} {stopwatch.Elapsed.TotalMilliseconds,9:N2} ms   {allocated / 1024,10:N0} KB allocated");
    }
}
