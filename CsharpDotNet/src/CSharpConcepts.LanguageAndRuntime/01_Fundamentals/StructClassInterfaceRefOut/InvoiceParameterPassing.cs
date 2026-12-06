// =====================================================================================
// REAL-TIME SCENARIO: Invoice processing & flight seat inventory
// -------------------------------------------------------------------------------------
// - out : parsing invoice numbers coming from a partner CSV feed. Parsing may fail, so we
//         use the Try-pattern (bool return + out result) instead of throwing exceptions.
// - ref : applying a loyalty discount to a running cart total "in place".
// - in  : passing a large readonly TaxContext struct to a hot tax calculation without
//         copying it on every call.
// - ref return / ref local : returning a reference to a seat counter inside an array so the
//         caller can decrement it without a lookup + write-back.
//
// Interview talking points:
//   ref : must be initialised by the caller, callee may read and write.
//   out : callee MUST assign before returning, caller need not initialise.
//   in  : read-only reference; avoids copies of big structs (callee cannot modify).
//   Neither can be used in async methods or iterators (they can't hold refs across awaits).
// =====================================================================================

namespace CSharpConcepts.LanguageAndRuntime.Fundamentals.StructClassInterfaceRefOut;

/// <summary>Invoice number format: INV-{yyyy}-{REGION}-{sequence}, e.g. INV-2026-APAC-000123.</summary>
public readonly record struct InvoiceNumber(int Year, string Region, int Sequence)
{
    public override string ToString() => $"INV-{Year}-{Region}-{Sequence:D6}";
}

/// <summary>A deliberately "large" struct (6 fields) - pass it with <c>in</c>.</summary>
public readonly struct TaxContext(decimal baseRate, decimal stateSurcharge, decimal cess, bool isExportOrder, bool isTaxExemptCustomer, string jurisdiction)
{
    public decimal BaseRate { get; } = baseRate;
    public decimal StateSurcharge { get; } = stateSurcharge;
    public decimal Cess { get; } = cess;
    public bool IsExportOrder { get; } = isExportOrder;
    public bool IsTaxExemptCustomer { get; } = isTaxExemptCustomer;
    public string Jurisdiction { get; } = jurisdiction;
}

public static class InvoiceParameterPassing
{
    /// <summary><c>out</c>: classic Try-pattern, no exceptions for bad partner data.</summary>
    public static bool TryParseInvoiceNumber(string? input, out InvoiceNumber invoiceNumber)
    {
        invoiceNumber = default;
        if (string.IsNullOrWhiteSpace(input))
        {
            return false;
        }

        var parts = input.Split('-');
        if (parts is not ["INV", var yearText, var region, var sequenceText])
        {
            return false;
        }

        if (!int.TryParse(yearText, out var year) || !int.TryParse(sequenceText, out var sequence))
        {
            return false;
        }

        invoiceNumber = new InvoiceNumber(year, region, sequence);
        return true;
    }

    /// <summary><c>ref</c>: modifies the caller's variable directly.</summary>
    public static void ApplyLoyaltyDiscount(ref decimal runningTotal, decimal discountPercent)
    {
        runningTotal -= decimal.Round(runningTotal * discountPercent / 100m, 2);
    }

    /// <summary><c>in</c>: read-only reference, no defensive copy of the 6-field struct.</summary>
    public static decimal CalculateTax(decimal netAmount, in TaxContext context)
    {
        if (context.IsExportOrder || context.IsTaxExemptCustomer)
        {
            return 0m;
        }

        var effectiveRate = context.BaseRate + context.StateSurcharge + context.Cess;
        return decimal.Round(netAmount * effectiveRate, 2);
    }
}

/// <summary>Seat inventory for a flight, indexed by cabin class.</summary>
public sealed class FlightSeatInventory
{
    private readonly int[] _availableSeatsByCabin;

    public FlightSeatInventory(int economy, int premiumEconomy, int business)
    {
        _availableSeatsByCabin = [economy, premiumEconomy, business];
    }

    public enum Cabin
    {
        Economy = 0,
        PremiumEconomy = 1,
        Business = 2,
    }

    /// <summary><c>ref return</c>: caller gets a reference to the array slot itself.</summary>
    public ref int SeatsFor(Cabin cabin) => ref _availableSeatsByCabin[(int)cabin];

    public override string ToString() =>
        $"Economy={_availableSeatsByCabin[0]}, PremiumEconomy={_availableSeatsByCabin[1]}, Business={_availableSeatsByCabin[2]}";
}
