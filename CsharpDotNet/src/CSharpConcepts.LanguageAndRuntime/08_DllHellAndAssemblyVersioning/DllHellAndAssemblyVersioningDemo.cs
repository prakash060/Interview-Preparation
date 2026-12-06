using CSharpConcepts.LanguageAndRuntime.Infrastructure;

namespace CSharpConcepts.LanguageAndRuntime.DllHellAndAssemblyVersioning;

public sealed class DllHellAndAssemblyVersioningDemo : IConceptDemo
{
    public string Category => "Runtime";

    public string Title => "DLL Hell & assembly versioning (ERP tax plugins)";

    public Task RunAsync(CancellationToken cancellationToken = default)
    {
        DemoConsole.Section("Version numbers of this assembly and a framework assembly");
        foreach (var assembly in new[] { typeof(DllHellAndAssemblyVersioningDemo).Assembly, typeof(object).Assembly })
        {
            var report = AssemblyVersionInspector.Inspect(assembly);
            DemoConsole.Info($"{report.Name}");
            DemoConsole.Info($"   AssemblyVersion={report.AssemblyVersion}  FileVersion={report.FileVersion}");
            DemoConsole.Info($"   InformationalVersion={report.InformationalVersion}");
            DemoConsole.Info($"   PublicKeyToken={report.PublicKeyToken}");
        }

        DemoConsole.Info($"Runtime: {AssemblyVersionInspector.DescribeRuntime()}");

        DemoConsole.Section("Side-by-side isolation with a collectible AssemblyLoadContext");
        var (isolationReport, contextReference) = PluginIsolationDemo.LoadAndUnload();
        DemoConsole.Info(isolationReport);
        DemoConsole.Info($"Plugin context unloaded and collected: {PluginIsolationDemo.WaitForUnload(contextReference)}");
        DemoConsole.Note("Different types across ALCs is why plugin contracts must live in a SHARED assembly loaded by the host.");

        return Task.CompletedTask;
    }
}
