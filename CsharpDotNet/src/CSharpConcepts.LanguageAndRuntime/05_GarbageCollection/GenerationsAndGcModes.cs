// =====================================================================================
// REAL-TIME SCENARIO: Product-catalog service memory behaviour
// -------------------------------------------------------------------------------------
// A catalog API allocates many short-lived objects per request (DTOs, strings) and keeps a
// few long-lived ones (the in-memory category tree). It also builds large image thumbnails
// (byte[] > 85 KB). Understanding generations explains why short-lived garbage is cheap and
// why large/long-lived allocations hurt.
//
// Interview talking points - GC end to end:
//   1. Allocation: bump-pointer in a gen0 allocation context per thread -> extremely fast.
//   2. Generations (generational hypothesis: most objects die young):
//        Gen0 - new objects; collected very often, cheap.
//        Gen1 - survived one GC; buffer between short and long lived.
//        Gen2 - long-lived (caches, singletons); full GCs are expensive.
//        LOH  - objects >= 85,000 bytes; logically gen2, NOT compacted by default.
//        POH  - pinned object heap (.NET 5+) for buffers that must not move.
//   3. Phases: mark (from roots: stack refs, statics, GC handles, finalization queue) ->
//      plan -> relocate/compact -> sweep. Survivors are promoted to the next generation.
//   4. Modes:
//        Workstation  - one heap; default for console/desktop apps.
//        Server       - a heap + dedicated GC thread per core; default for ASP.NET Core.
//                       .NET 8+ supports DATAS (dynamic adaptation) - default in .NET 9+.
//        Concurrent / Background - gen2 collected while app threads keep running.
//      Configure via csproj (<ServerGarbageCollection>), runtimeconfig.json or env vars
//      (DOTNET_gcServer=1).
//   5. Latency modes (GCSettings.LatencyMode): Batch, Interactive, LowLatency,
//      SustainedLowLatency; GC.TryStartNoGCRegion for ultra-critical sections.
//   6. Never call GC.Collect() in production code except in very specific scenarios
//      (it is used here ONLY to make the demo deterministic).
// =====================================================================================

using System.Runtime;

namespace CSharpConcepts.LanguageAndRuntime.GarbageCollection;

public sealed class CategoryNode(string name)
{
    public string Name { get; } = name;

    public List<CategoryNode> Children { get; } = [];
}

public static class GenerationsAndGcModes
{
    public static IEnumerable<string> DescribeGcConfiguration()
    {
        yield return $"Server GC: {GCSettings.IsServerGC}";
        yield return $"Latency mode: {GCSettings.LatencyMode}";
        yield return $"LOH compaction mode: {GCSettings.LargeObjectHeapCompactionMode}";
        yield return $"Max generation: {GC.MaxGeneration}";
        var info = GC.GetGCMemoryInfo();
        yield return $"Heap size: {info.HeapSizeBytes / 1024:N0} KB, committed: {info.TotalCommittedBytes / 1024:N0} KB, available memory: {info.TotalAvailableMemoryBytes / 1024 / 1024:N0} MB";
    }

    public static IEnumerable<string> DemonstratePromotion()
    {
        var categoryTree = new CategoryNode("Electronics"); // long-lived object
        categoryTree.Children.Add(new CategoryNode("Laptops"));
        yield return $"New category tree generation: {GC.GetGeneration(categoryTree)}";

        GC.Collect(0, GCCollectionMode.Forced, blocking: true);
        yield return $"After gen0 GC (still referenced -> promoted): {GC.GetGeneration(categoryTree)}";

        GC.Collect(2, GCCollectionMode.Forced, blocking: true);
        yield return $"After full (gen2) GC - long-lived objects end up in: {GC.GetGeneration(categoryTree)}";

        var thumbnail = new byte[120_000]; // >= 85,000 bytes -> Large Object Heap
        yield return $"120 KB thumbnail buffer starts in generation {GC.GetGeneration(thumbnail)} (LOH is collected with gen2)";

        var pinnedBuffer = GC.AllocateArray<byte>(4_096, pinned: true); // Pinned Object Heap
        yield return $"Pinned 4 KB socket buffer generation: {GC.GetGeneration(pinnedBuffer)}";

        var before = GC.CollectionCount(0);
        for (var i = 0; i < 200_000; i++)
        {
            _ = new { Sku = $"SKU-{i}", Price = i * 1.5m }; // short-lived request DTOs
        }

        yield return $"200k short-lived DTOs triggered {GC.CollectionCount(0) - before} gen0 collection(s) - cheap because they die young";
        GC.KeepAlive(categoryTree);
    }
}
