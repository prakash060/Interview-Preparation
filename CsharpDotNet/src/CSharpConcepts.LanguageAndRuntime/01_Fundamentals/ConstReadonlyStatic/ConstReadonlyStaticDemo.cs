using CSharpConcepts.LanguageAndRuntime.Infrastructure;

namespace CSharpConcepts.LanguageAndRuntime.Fundamentals.ConstReadonlyStatic;

public sealed class ConstReadonlyStaticDemo : IConceptDemo
{
    public string Category => "C# Fundamentals";

    public string Title => "const vs readonly vs static (tax configuration)";

    public Task RunAsync(CancellationToken cancellationToken = default)
    {
        DemoConsole.Section("const (compile-time) and static readonly (runtime)");
        DemoConsole.Info($"Paise per rupee (const): {TaxConstants.PaisePerRupee}");
        DemoConsole.Info($"GST effective from (static readonly DateOnly): {TaxConstants.GstEffectiveFrom}");
        DemoConsole.Info($"GSTIN 29ABCDE1234F1Z5 valid? {TaxConstants.GstinFormat.IsMatch("29ABCDE1234F1Z5")}");
        DemoConsole.Note("Changing a public const in a library requires recompiling every consumer.");

        DemoConsole.Section("readonly instance fields + static shared counter");
        var karnataka = new StateTaxCalculator("KA", 0.01m);
        var maharashtra = new StateTaxCalculator("MH", 0.015m);
        DemoConsole.Info($"KA electronics tax on 10,000: {karnataka.CalculateTax(10_000m, "electronics"):N2}");
        DemoConsole.Info($"MH luxury tax on 10,000: {maharashtra.CalculateTax(10_000m, "luxury"):N2}");
        DemoConsole.Info($"Calculators created (static, Interlocked): {StateTaxCalculator.InstancesCreated}");

        DemoConsole.Section("readonly does NOT mean immutable");
        karnataka.AuditNotes.Add("Manually appended note - allowed, only the reference is readonly");
        DemoConsole.Info($"KA audit notes count: {karnataka.AuditNotes.Count}");
        DemoConsole.Info($"Frozen rate table is truly immutable: {StateTaxCalculator.CategoryRates.GetType().Name}");

        return Task.CompletedTask;
    }
}
