// =====================================================================================
// REAL-TIME SCENARIO: Hot paths of a product-catalog / order-export service
// -------------------------------------------------------------------------------------
// Profiling (dotnet-trace / dotnet-counters) showed three hot spots:
//   1. Building a CSV line per order with string concatenation in a loop.
//   2. "Is this SKU blocked?" lookups against a List<string> of 5,000 SKUs on every request.
//   3. Temporary byte[] buffers allocated for every export chunk -> gen0 GC pressure.
//   4. LINQ chains on the hot path allocating iterators/closures.
// Each benchmark compares the naive version with the tuned one.
//
// Run:  dotnet run -c Release -- bench
//
// Interview talking points - performance tuning workflow:
//   MEASURE first (BenchmarkDotNet for micro, dotnet-counters/trace, Application Insights,
//   load tests for macro) -> find the bottleneck -> fix -> measure again.
//   Typical wins: right data structure (O(1) HashSet/FrozenSet vs O(n) List), fewer
//   allocations (Span, ArrayPool, StringBuilder, struct enumerators), avoid sync-over-async,
//   caching, batching DB calls (N+1), AsNoTracking/compiled queries in EF Core, pooling
//   HttpClient via IHttpClientFactory, response compression, Native AOT / ReadyToRun for
//   startup, Server GC + DATAS for throughput.
// =====================================================================================

using System.Buffers;
using System.Collections.Frozen;
using System.Text;
using BenchmarkDotNet.Attributes;

namespace CSharpConcepts.LanguageAndRuntime.PerformanceTuning;

[MemoryDiagnoser]
public class CsvLineBuildingBenchmarks
{
    private readonly string[] _columns = [.. Enumerable.Range(0, 50).Select(i => $"value{i}")];

    [Benchmark(Baseline = true)]
    public string StringConcatenation()
    {
        var line = string.Empty;
        foreach (var column in _columns) line += column + ","; // new string every iteration
        return line;
    }

    [Benchmark]
    public string StringBuilderAppend()
    {
        var builder = new StringBuilder(capacity: 512);
        foreach (var column in _columns) builder.Append(column).Append(',');
        return builder.ToString();
    }

    [Benchmark]
    public string StringJoin() => string.Join(',', _columns);
}

[MemoryDiagnoser]
public class BlockedSkuLookupBenchmarks
{
    private List<string> _list = [];
    private HashSet<string> _hashSet = [];
    private FrozenSet<string> _frozenSet = FrozenSet<string>.Empty;
    private const string Probe = "SKU-04999";

    [GlobalSetup]
    public void Setup()
    {
        var skus = Enumerable.Range(0, 5_000).Select(i => $"SKU-{i:D5}").ToArray();
        _list = [.. skus];
        _hashSet = [.. skus];
        _frozenSet = skus.ToFrozenSet(); // read-optimised, built once at startup
    }

    [Benchmark(Baseline = true)]
    public bool ListContains() => _list.Contains(Probe);

    [Benchmark]
    public bool HashSetContains() => _hashSet.Contains(Probe);

    [Benchmark]
    public bool FrozenSetContains() => _frozenSet.Contains(Probe);
}

[MemoryDiagnoser]
public class ExportBufferBenchmarks
{
    private const int ChunkSize = 64 * 1024;

    [Benchmark(Baseline = true)]
    public int NewBufferPerChunk()
    {
        var buffer = new byte[ChunkSize]; // LOH-sized allocation each call
        buffer[0] = 1;
        return buffer.Length;
    }

    [Benchmark]
    public int ArrayPoolRentReturn()
    {
        var buffer = ArrayPool<byte>.Shared.Rent(ChunkSize);
        try
        {
            buffer[0] = 1;
            return buffer.Length;
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }
}

[MemoryDiagnoser]
public class OrderTotalBenchmarks
{
    private readonly decimal[] _lineTotals = [.. Enumerable.Range(1, 1_000).Select(i => i * 1.25m)];

    [Benchmark(Baseline = true)]
    public decimal LinqWhereSum() => _lineTotals.Where(t => t > 100m).Sum();

    [Benchmark]
    public decimal ForLoopOverSpan()
    {
        var total = 0m;
        foreach (var lineTotal in _lineTotals.AsSpan())
        {
            if (lineTotal > 100m) total += lineTotal;
        }

        return total;
    }
}
