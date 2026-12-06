using CSharpConcepts.LanguageAndRuntime.Infrastructure;

namespace CSharpConcepts.LanguageAndRuntime.Fundamentals.AccessModifiers;

public sealed class AccessModifiersDemo : IConceptDemo
{
    public string Category => "C# Fundamentals";

    public string Title => "Access modifiers (core banking ledger)";

    public Task RunAsync(CancellationToken cancellationToken = default)
    {
        var account = new CurrentAccount("ACC-000123", branchCode: "BLR-01", overdraftLimit: 5_000m);
        account.Deposit(10_000m);
        account.Withdraw(12_000m); // allowed thanks to the protected overdraft limit
        account.ChargeMonthlyFee(); // uses the private protected PostLedgerEntry

        DemoConsole.Section("Public surface");
        DemoConsole.Info($"Account {account.AccountNumber}, balance {account.Balance:N2}, can still withdraw {account.AvailableToWithdraw:N2}");
        // account._balance = 1_000_000;      // does not compile: private
        // account.OverdraftLimit = 1;        // does not compile: protected
        // account.PostLedgerEntry(1, "x");   // does not compile: private protected

        DemoConsole.Section("Ledger entries (checksum computed by a file-scoped type)");
        foreach (var entry in account.Ledger)
        {
            DemoConsole.Info($"{entry.Description,-25} {entry.Amount,12:N2}  balance {entry.RunningBalance,12:N2}  #{entry.Checksum}");
        }

        DemoConsole.Section("Internal back-office service (same assembly)");
        DemoConsole.Info(new LedgerAuditService().Audit(account));
        DemoConsole.Info($"LastAuditedUtc (protected internal) = {account.LastAuditedUtc:O}");

        DemoConsole.Section("Withdrawal beyond overdraft is rejected");
        try
        {
            account.Withdraw(50_000m);
        }
        catch (InvalidOperationException ex)
        {
            DemoConsole.Info(ex.Message);
        }

        return Task.CompletedTask;
    }
}
