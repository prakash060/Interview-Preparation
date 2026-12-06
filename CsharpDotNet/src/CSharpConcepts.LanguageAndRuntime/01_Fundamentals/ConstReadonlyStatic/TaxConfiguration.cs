// =====================================================================================
// REAL-TIME SCENARIO: GST / tax configuration for an invoicing service
// -------------------------------------------------------------------------------------
// const          : values that are truly universal and will NEVER change
//                  (e.g. number of paise in a rupee, ISO country code of the legal entity).
// static readonly: values computed at runtime once per AppDomain (e.g. a rate table loaded at
//                  startup, a cache duration read from config, a Regex instance).
// readonly       : per-instance value fixed after construction (e.g. the state this tax
//                  calculator was created for).
// static         : shared state across all instances (e.g. instance counter) - must be
//                  thread-safe!
//
// Interview talking points:
//   1. const is a COMPILE-TIME constant: its value is copied ("baked") into every calling
//      assembly. If library v1 has const Rate = 0.18 and v2 changes it to 0.12, callers
//      compiled against v1 still use 0.18 until RECOMPILED. static readonly does not have
//      this versioning problem because callers read the field at runtime.
//   2. const is implicitly static; only primitives, string, enum or null are allowed.
//   3. readonly makes the REFERENCE immutable, not the object: a readonly List<T> can still
//      be Add()-ed to. Use IReadOnly*/Immutable*/Frozen* collections for real immutability.
//   4. A static constructor runs once, lazily, thread-safely, before first use of the type.
// =====================================================================================

using System.Collections.Frozen;
using System.Text.RegularExpressions;

namespace CSharpConcepts.LanguageAndRuntime.Fundamentals.ConstReadonlyStatic;

public static partial class TaxConstants
{
    // const: compile-time, baked into callers, implicitly static.
    public const int PaisePerRupee = 100;
    public const string LegalEntityCountryCode = "IN";
    public const decimal StandardGstRate = 0.18m; // risky as const if it may change -> see notes

    // static readonly: evaluated at runtime, safe to change between library versions.
    public static readonly DateOnly GstEffectiveFrom = new(2017, 7, 1);
    public static readonly Regex GstinFormat = GstinRegex();

    [GeneratedRegex("^[0-9]{2}[A-Z]{5}[0-9]{4}[A-Z][1-9A-Z]Z[0-9A-Z]$")]
    private static partial Regex GstinRegex();
}

public sealed class StateTaxCalculator
{
    // static readonly: loaded once, immutable for the life of the process.
    public static readonly FrozenDictionary<string, decimal> CategoryRates;

    // static mutable state: shared by all instances, needs Interlocked for thread safety.
    private static int s_instancesCreated;

    // instance readonly: fixed per instance, assigned in the constructor only.
    private readonly string _stateCode;
    private readonly decimal _stateCessRate;

    // readonly reference to a MUTABLE list - the reference can't change, the contents can.
    public readonly List<string> AuditNotes = [];

    static StateTaxCalculator()
    {
        // Imagine this is read from a database or configuration at startup.
        CategoryRates = new Dictionary<string, decimal>
        {
            ["essentials"] = 0.05m,
            ["electronics"] = 0.18m,
            ["luxury"] = 0.28m,
        }.ToFrozenDictionary();
    }

    public StateTaxCalculator(string stateCode, decimal stateCessRate)
    {
        _stateCode = stateCode;
        _stateCessRate = stateCessRate;
        Interlocked.Increment(ref s_instancesCreated);
    }

    public static int InstancesCreated => Volatile.Read(ref s_instancesCreated);

    public string StateCode => _stateCode;

    public decimal CalculateTax(decimal netAmount, string category)
    {
        var rate = CategoryRates.GetValueOrDefault(category, TaxConstants.StandardGstRate) + _stateCessRate;
        var tax = decimal.Round(netAmount * rate, 2);
        AuditNotes.Add($"{_stateCode}: {category} {netAmount:N2} @ {rate:P1} = {tax:N2}");
        return tax;
    }

    public static long ToPaise(decimal rupees) => (long)(rupees * TaxConstants.PaisePerRupee);
}
