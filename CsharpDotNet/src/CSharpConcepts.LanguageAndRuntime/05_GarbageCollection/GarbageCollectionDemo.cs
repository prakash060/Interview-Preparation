using System.Runtime.CompilerServices;
using CSharpConcepts.LanguageAndRuntime.Infrastructure;

namespace CSharpConcepts.LanguageAndRuntime.GarbageCollection;

public sealed class GarbageCollectionDemo : IConceptDemo
{
    public string Category => "Memory";

    public string Title => "Garbage Collector end to end (generations, modes, disposal, leaks)";

    public async Task RunAsync(CancellationToken cancellationToken = default)
    {
        DemoConsole.Section("GC configuration of this process");
        foreach (var line in GenerationsAndGcModes.DescribeGcConfiguration()) DemoConsole.Info(line);
        DemoConsole.Note("Flip <ServerGarbageCollection> in the csproj and re-run to compare.");

        DemoConsole.Section("Generations, promotion, LOH and POH");
        foreach (var line in GenerationsAndGcModes.DemonstratePromotion()) DemoConsole.Info(line);

        DemoConsole.Section("Deterministic disposal: SafeHandle, Dispose pattern, IAsyncDisposable");
        using (var buffer = new NativePrintBufferHandle(8_192))
        using (var printer = new LegacyPrinterConnection("Finance-Floor-2"))
        {
            printer.Print("Quarterly P&L report");
            DemoConsole.Info($"Printing with native buffer of {buffer.Size} bytes...");
        }

        var csvPath = Path.Combine(Path.GetTempPath(), $"sales-report-{Guid.NewGuid():N}.csv");
        await using (var exporter = new CsvReportExporter(csvPath))
        {
            await exporter.WriteRowAsync("Region", "Revenue");
            await exporter.WriteRowAsync("South", "1250000");
        }

        File.Delete(csvPath);

        CreateAndForgetPrinter(); // never disposed -> finalizer is the safety net
        GC.Collect();
        GC.WaitForPendingFinalizers();
        foreach (var entry in DisposalLog.Drain()) DemoConsole.Info(entry);

        DemoConsole.Section("Leak #1: event handlers on a long-lived publisher");
        var ticker = new StockTicker();
        var leakyRef = CreateLeakyWidgets(ticker, count: 50);
        var fixedRef = CreateDisposedWidgets(ticker, count: 50);
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
        DemoConsole.Info($"Ticker subscribers after closing 100 widgets: {ticker.SubscriberCount} (50 leaky ones still rooted)");
        DemoConsole.Info($"Leaky widget alive: {leakyRef.IsAlive} | disposed widget alive: {fixedRef.IsAlive}");

        DemoConsole.Section("Leak #2: unbounded static cache vs bounded LRU vs ConditionalWeakTable");
        var lru = new BoundedLruQuoteCache(capacity: 1_000);
        for (var i = 0; i < 20_000; i++)
        {
            UnboundedQuoteCache.Add($"QUOTE-{i}");
            lru.Add($"QUOTE-{i}");
        }

        DemoConsole.Info($"Unbounded cache entries: {UnboundedQuoteCache.Count:N0} (~{UnboundedQuoteCache.Count / 1024:N0} MB) | LRU entries: {lru.Count:N0}");
        UnboundedQuoteCache.Clear();
        TagTemporaryWidgets(100);
        GC.Collect();
        DemoConsole.Info($"ConditionalWeakTable entries after widgets died: {WidgetMetadata.Count}");

        DemoConsole.Section("Leak #3: timers must be disposed by their owner");
        using (var refresher = new PortfolioRefresher())
        {
            await Task.Delay(60, cancellationToken);
            DemoConsole.Info($"Portfolio refreshed {refresher.Refreshes} times, timer disposed with its owner");
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void CreateAndForgetPrinter() => _ = new LegacyPrinterConnection("Forgotten-Printer");

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static WeakReference CreateLeakyWidgets(StockTicker ticker, int count)
    {
        LeakyPriceWidget? last = null;
        for (var i = 0; i < count; i++) last = new LeakyPriceWidget(ticker); // "closed" immediately, never unsubscribed
        return new WeakReference(last);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static WeakReference CreateDisposedWidgets(StockTicker ticker, int count)
    {
        DisposablePriceWidget? last = null;
        for (var i = 0; i < count; i++)
        {
            last = new DisposablePriceWidget(ticker);
            last.Dispose(); // unsubscribes
        }

        return new WeakReference(last);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void TagTemporaryWidgets(int count)
    {
        for (var i = 0; i < count; i++) WidgetMetadata.Tag(new object(), $"widget-{i}");
    }
}
