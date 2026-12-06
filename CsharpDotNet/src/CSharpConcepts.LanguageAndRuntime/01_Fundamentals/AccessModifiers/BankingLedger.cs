// =====================================================================================
// REAL-TIME SCENARIO: Core banking ledger
// -------------------------------------------------------------------------------------
// A bank account must protect its balance: nobody outside the account can set it, derived
// account types (Savings/Current) need controlled access to posting rules, and internal
// back-office services (audit) need access that external API consumers must never get.
//
//   Modifier            | Same class | Derived (same asm) | Same assembly | Derived (other asm) | Anywhere
//   --------------------|------------|--------------------|---------------|---------------------|---------
//   public              |     Y      |         Y          |       Y       |          Y          |    Y
//   private             |     Y      |         -          |       -       |          -          |    -
//   protected           |     Y      |         Y          |       -       |          Y          |    -
//   internal            |     Y      |         Y          |       Y       |          -          |    -
//   protected internal  |     Y      |         Y          |       Y       |          Y          |    -   (OR)
//   private protected   |     Y      |         Y          |       -       |          -          |    -   (AND)
//   file  (C# 11, types)| only visible inside the source file that declares it
//
// Defaults: class members are private; top-level types are internal; interface members public.
// Tip: [assembly: InternalsVisibleTo("X.Tests")] exposes internals to a test project only.
// =====================================================================================

namespace CSharpConcepts.LanguageAndRuntime.Fundamentals.AccessModifiers;

public class BankAccount
{
    // private: only this class can change the balance.
    private decimal _balance;

    // private: implementation detail, never exposed.
    private readonly List<LedgerEntry> _ledger = [];

    public BankAccount(string accountNumber, string branchCode)
    {
        AccountNumber = accountNumber;
        BranchCode = branchCode;
    }

    // public: part of the account's public API.
    public string AccountNumber { get; }

    public decimal Balance => _balance;

    public IReadOnlyList<LedgerEntry> Ledger => _ledger;

    // internal: back-office code in this assembly may read it; external API consumers can't.
    internal string BranchCode { get; }

    // protected internal: derived types anywhere OR any code in this assembly (e.g. audit job).
    protected internal DateTime? LastAuditedUtc { get; set; }

    // protected: only derived account types decide their overdraft limit.
    protected decimal OverdraftLimit { get; init; }

    public void Deposit(decimal amount)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(amount);
        PostLedgerEntry(amount, "Deposit");
    }

    public virtual void Withdraw(decimal amount)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(amount);
        if (amount > _balance + OverdraftLimit)
        {
            throw new InvalidOperationException($"Insufficient funds in {AccountNumber}.");
        }

        PostLedgerEntry(-amount, "Withdrawal");
    }

    // private protected: ONLY derived classes in THIS assembly may post raw ledger entries.
    // A third-party assembly deriving from BankAccount can't bypass validation.
    private protected void PostLedgerEntry(decimal signedAmount, string description)
    {
        _balance += signedAmount;
        var entry = new LedgerEntry(DateTime.UtcNow, signedAmount, description, _balance);
        _ledger.Add(entry with { Checksum = LedgerChecksum.Compute(AccountNumber, entry) });
    }
}

public sealed class CurrentAccount : BankAccount
{
    private const decimal MonthlyFee = 250m;

    public CurrentAccount(string accountNumber, string branchCode, decimal overdraftLimit)
        : base(accountNumber, branchCode)
    {
        OverdraftLimit = overdraftLimit; // protected init accessible in derived ctor
    }

    public void ChargeMonthlyFee() => PostLedgerEntry(-MonthlyFee, "Monthly maintenance fee"); // private protected

    public decimal AvailableToWithdraw => Balance + OverdraftLimit; // protected
}

/// <summary>internal: an assembly-only back-office service.</summary>
internal sealed class LedgerAuditService
{
    public string Audit(BankAccount account)
    {
        account.LastAuditedUtc = DateTime.UtcNow;     // protected internal: OK in same assembly
        var isBalanced = account.Ledger.Sum(e => e.Amount) == account.Balance;
        return $"Branch {account.BranchCode} / {account.AccountNumber}: ledger balanced = {isBalanced}"; // internal: OK
    }
}

public sealed record LedgerEntry(DateTime TimestampUtc, decimal Amount, string Description, decimal RunningBalance)
{
    public string Checksum { get; init; } = string.Empty;
}

/// <summary>file: invisible outside this source file - no other file can depend on it.</summary>
file static class LedgerChecksum
{
    public static string Compute(string accountNumber, LedgerEntry entry) =>
        Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(
            System.Text.Encoding.UTF8.GetBytes($"{accountNumber}|{entry.TimestampUtc:O}|{entry.Amount}|{entry.RunningBalance}")))[..12];
}
