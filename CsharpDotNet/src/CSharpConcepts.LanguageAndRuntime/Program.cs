// =====================================================================================
// CSharpConcepts.LanguageAndRuntime - interactive runner
//
// Usage:
//   dotnet run                         -> interactive menu
//   dotnet run -- 3                    -> run demo #3
//   dotnet run -- all                  -> run every demo
//   dotnet run -c Release -- bench     -> BenchmarkDotNet suite (14_PerformanceTuning)
// =====================================================================================

using BenchmarkDotNet.Running;
using CSharpConcepts.LanguageAndRuntime.DllHellAndAssemblyVersioning;
using CSharpConcepts.LanguageAndRuntime.Fundamentals.AbstractClassVsInterface;
using CSharpConcepts.LanguageAndRuntime.Fundamentals.AccessModifiers;
using CSharpConcepts.LanguageAndRuntime.Fundamentals.AsyncAwaitConcurrency;
using CSharpConcepts.LanguageAndRuntime.Fundamentals.ConstReadonlyStatic;
using CSharpConcepts.LanguageAndRuntime.Fundamentals.ModernCSharpFeatures;
using CSharpConcepts.LanguageAndRuntime.Fundamentals.StructClassInterfaceRefOut;
using CSharpConcepts.LanguageAndRuntime.GarbageCollection;
using CSharpConcepts.LanguageAndRuntime.Infrastructure;
using CSharpConcepts.LanguageAndRuntime.PerformanceTuning;
using CSharpConcepts.LanguageAndRuntime.SolidPrinciples;
using CSharpConcepts.LanguageAndRuntime.StackAndHeap;

IConceptDemo[] demos =
[
    new StructClassInterfaceRefOutDemo(),
    new AbstractClassVsInterfaceDemo(),
    new ConstReadonlyStaticDemo(),
    new AccessModifiersDemo(),
    new AsyncAwaitConcurrencyDemo(),
    new ModernCSharpFeaturesDemo(),
    new SolidPrinciplesDemo(),
    new StackAndHeapDemo(),
    new GarbageCollectionDemo(),
    new DllHellAndAssemblyVersioningDemo(),
    new PerformanceTuningDemo(),
];

using var cts = new CancellationTokenSource();
Console.CancelKeyPress += (_, e) => { e.Cancel = true; cts.Cancel(); };

if (args.Length > 0)
{
    await RunFromArgumentAsync(args[0]);
    return;
}

while (!cts.IsCancellationRequested)
{
    PrintMenu();
    Console.Write("Select a demo (number / a = all / b = benchmarks / q = quit): ");
    var input = Console.ReadLine()?.Trim();
    if (input is null or "q" or "Q")
    {
        break;
    }

    await RunFromArgumentAsync(input);
}

async Task RunFromArgumentAsync(string choice)
{
    switch (choice.ToLowerInvariant())
    {
        case "a" or "all":
            foreach (var demo in demos)
            {
                await RunSafelyAsync(demo);
            }
            break;

        case "b" or "bench" or "benchmarks":
            // BenchmarkDotNet must run in Release, without a debugger attached.
            BenchmarkSwitcher.FromAssembly(typeof(PerformanceTuningDemo).Assembly).RunAll();
            break;

        default:
            if (int.TryParse(choice, out var index) && index >= 1 && index <= demos.Length)
            {
                await RunSafelyAsync(demos[index - 1]);
            }
            else
            {
                Console.WriteLine($"Unknown option '{choice}'.");
            }
            break;
    }
}

async Task RunSafelyAsync(IConceptDemo demo)
{
    DemoConsole.Header($"[{demo.Category}] {demo.Title}");
    try
    {
        await demo.RunAsync(cts.Token);
    }
    catch (OperationCanceledException) when (cts.IsCancellationRequested)
    {
        DemoConsole.Warn("Demo cancelled by user.");
    }
}

void PrintMenu()
{
    Console.WriteLine();
    Console.WriteLine("C# / .NET Concepts - Language & Runtime");
    for (var i = 0; i < demos.Length; i++)
    {
        Console.WriteLine($"  {i + 1,2}. [{demos[i].Category}] {demos[i].Title}");
    }
}
