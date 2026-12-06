// =====================================================================================
// REAL-TIME SCENARIO: An ERP product that loads customer-specific "tax plugins"
// -------------------------------------------------------------------------------------
// Customer A ships a plugin built against Newtonsoft.Json 9, customer B against 13. In the
// classic Windows world this caused "DLL Hell": a shared DLL is overwritten by another
// installer and the first app breaks. We look at how .NET evolved and how we isolate
// plugins today with AssemblyLoadContext.
//
// Interview talking points:
//   DLL HELL (COM / Win32 era): one global copy of a DLL (System32 / registry); installing
//   app B replaced the DLL that app A depended on -> A breaks. No side-by-side versions.
//
//   .NET FRAMEWORK answers:
//     - Strong names (name + version + culture + public key token) = unique identity.
//     - GAC: side-by-side versions of shared assemblies.
//     - Binding redirects in app.config to unify versions (<bindingRedirect oldVersion=.../>).
//     - Publisher policy files.
//
//   .NET (Core / 5+) answers:
//     - App-local dependencies: every app carries its own copies; no GAC.
//     - *.deps.json lists exact dependency versions; *.runtimeconfig.json selects the runtime.
//     - Runtime roll-forward policy (patch by default; RollForward = Major/LatestMinor...).
//     - Strong-name VERSION is not enforced for binding; highest version wins in the app.
//     - AssemblyLoadContext (ALC): load different versions side by side, unload plugins.
//     - NuGet resolves the "diamond dependency" (A->C v1, B->C v2) to the lowest applicable
//       version satisfying all ranges; Central Package Management (Directory.Packages.props)
//       keeps versions consistent across a solution.
//
//   VERSION NUMBERS (see csproj of this project):
//     AssemblyVersion       -> binding identity; change on breaking API changes only.
//     FileVersion           -> unique per build, for support/diagnostics.
//     InformationalVersion  -> SemVer 2.0 product version (+commit SHA via SourceLink).
//     NuGet package version -> SemVer: MAJOR (breaking).MINOR (features).PATCH (fixes).
// =====================================================================================

using System.Diagnostics;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.Loader;

namespace CSharpConcepts.LanguageAndRuntime.DllHellAndAssemblyVersioning;

public sealed record AssemblyVersionReport(string Name, string? AssemblyVersion, string? FileVersion, string? InformationalVersion, string? PublicKeyToken);

public static class AssemblyVersionInspector
{
    public static AssemblyVersionReport Inspect(Assembly assembly)
    {
        var name = assembly.GetName();
        var token = name.GetPublicKeyToken();
        return new AssemblyVersionReport(
            name.Name ?? "?",
            name.Version?.ToString(),
            assembly.GetCustomAttribute<AssemblyFileVersionAttribute>()?.Version,
            assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion,
            token is { Length: > 0 } ? Convert.ToHexString(token).ToLowerInvariant() : "(not strong-named)");
    }

    public static string DescribeRuntime() =>
        $"{System.Runtime.InteropServices.RuntimeInformation.FrameworkDescription} | deps.json: {AppContext.GetData("APP_CONTEXT_DEPS_FILES") ?? "n/a"}";
}

/// <summary>
/// Collectible, isolated load context: the "plugin host" pattern. A plugin's dependencies are
/// resolved from the plugin's folder first, so two plugins can use different versions of the
/// same library without conflicting with each other or with the host.
/// </summary>
public sealed class TaxPluginLoadContext(string pluginPath) : AssemblyLoadContext(name: $"TaxPlugin:{Path.GetFileNameWithoutExtension(pluginPath)}", isCollectible: true)
{
    private readonly AssemblyDependencyResolver _resolver = new(pluginPath);

    protected override Assembly? Load(AssemblyName assemblyName)
    {
        // Share the host's copy of framework/contract assemblies (return null -> default ALC);
        // load private dependencies from the plugin folder.
        var path = _resolver.ResolveAssemblyToPath(assemblyName);
        return path is not null && !assemblyName.Name!.StartsWith("System", StringComparison.Ordinal)
            ? LoadFromAssemblyPath(path)
            : null;
    }
}

public static class PluginIsolationDemo
{
    /// <summary>
    /// Loads a SECOND copy of this very assembly into an isolated context to prove that the
    /// "same" type from two contexts is a different runtime type, then unloads it.
    /// </summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static (string Report, WeakReference ContextReference) LoadAndUnload()
    {
        var assemblyPath = typeof(PluginIsolationDemo).Assembly.Location;
        var context = new TaxPluginLoadContext(assemblyPath);
        var pluginAssembly = context.LoadFromAssemblyPath(assemblyPath);

        var hostType = typeof(AssemblyVersionReport);
        var pluginType = pluginAssembly.GetType(hostType.FullName!)!;

        var report =
            $"Loaded into '{AssemblyLoadContext.GetLoadContext(pluginAssembly)?.Name}'. " +
            $"Same full name: {hostType.FullName == pluginType.FullName}, same runtime type: {hostType == pluginType}";

        context.Unload(); // collectible: freed once nothing references it
        return (report, new WeakReference(context));
    }

    public static bool WaitForUnload(WeakReference contextReference)
    {
        var stopwatch = Stopwatch.StartNew();
        while (contextReference.IsAlive && stopwatch.Elapsed < TimeSpan.FromSeconds(2))
        {
            GC.Collect();
            GC.WaitForPendingFinalizers();
        }

        return !contextReference.IsAlive;
    }
}
