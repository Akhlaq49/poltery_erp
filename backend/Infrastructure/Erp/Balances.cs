using Poultry.Domain;
using Poultry.Infrastructure.Database;

namespace Poultry.Infrastructure.Erp;

/// <summary>lib/accounting/liquid-funds.ts</summary>
public static class LiquidFunds
{
    private const string AccountColumns =
        """id, code, name, "accountSubType", "isActive", description, "bankAccountTitle", "bankAccountNumber", "bankIban", "bankSwiftCode", "bankPhoneNumber", "bankBranchCode", "bankBranchAddress" """;

    /// <summary>getCashBankAccountBalances(tx, { mode, asOfDate, accountId, includeInactive })</summary>
    public static async Task<List<Row>> AccountsAsync(Db db, string mode, object? asOfDate = null, string? accountId = null, bool includeInactive = false)
    {
        DateTime? asOf = asOfDate switch
        {
            null => null,
            DateTime d => d,
            string s when s.Length == 0 => null,
            _ => Dates.ParseLocalDate(asOfDate)
        };
        var accounts = await db.QueryAsync(
            $"""
            SELECT {AccountColumns} FROM "ChartOfAccounts"
            WHERE "accountSubType" IN ('CASH', 'BANK') {(accountId is not null ? "AND id = @accountId" : "")} {(includeInactive ? "" : "AND \"isActive\" = TRUE")}
            ORDER BY code ASC, name ASC
            """, new { accountId = accountId ?? "" });
        if (accounts.Count == 0)
            return [];
        var ids = accounts.Select(a => a.Str("id")).ToArray();
        var sums = (await db.QueryAsync(
                $"""
                SELECT "accountId", SUM(debit) AS debit, SUM(credit) AS credit FROM "GeneralLedgerEntry"
                WHERE "accountId" = ANY(@ids) AND mode = @mode AND "isArchived" = FALSE {(asOf is not null ? "AND date <= @asOf" : "")}
                GROUP BY "accountId"
                """, new { ids, mode, asOf }))
            .ToDictionary(r => r.Str("accountId"), r => (Debit: r.Num("debit"), Credit: r.Num("credit")));
        return accounts.Select(a =>
        {
            var (debit, credit) = sums.TryGetValue(a.Str("id"), out var s) ? s : (0d, 0d);
            var row = a.Clone();
            row["totalDebit"] = debit;
            row["totalCredit"] = credit;
            row["balance"] = debit - credit;
            return row;
        }).ToList();
    }

    public sealed record Snapshot(List<Row> Accounts, double CashBalance, double BankBalance, double LiquidBalance);

    /// <summary>getLiquidFundsSnapshot(tx, options)</summary>
    public static async Task<Snapshot> SnapshotAsync(Db db, string mode, object? asOfDate = null, bool includeInactive = false)
    {
        var accounts = await AccountsAsync(db, mode, asOfDate, null, includeInactive);
        var cash = accounts.Where(a => a.Str("accountSubType") == "CASH").Aggregate(0d, (acc, a) => acc + (double)a["balance"]!);
        var bank = accounts.Where(a => a.Str("accountSubType") == "BANK").Aggregate(0d, (acc, a) => acc + (double)a["balance"]!);
        return new Snapshot(accounts, cash, bank, cash + bank);
    }
}

/// <summary>lib/accounting/party-balance.ts and lib/accounting/ledger-filters.ts</summary>
public static class PartyBalance
{
    /// <summary>Excludes legacy unlinked receipt/payment ledger rows (ledger-filters `U`).</summary>
    public const string LedgerFilter =
        """
        NOT (("transactionType" = 'RECEIPT' AND "paymentId" IS NULL AND "b2cSaleId" IS NOT NULL)
          OR ("transactionType" = 'PAYMENT' AND "paymentId" IS NULL AND "b2cPurchaseId" IS NOT NULL)
          OR ("transactionType" = 'PAYMENT' AND "paymentId" IS NULL AND "expenseId" IS NOT NULL))
        """;

    public static async Task<Dictionary<string, object?>> GetAsync(Db db, string partyId, string partyType, string mode, string? excludeReference)
    {
        var exclude = excludeReference?.Trim();
        var column = partyType == "VENDOR" ? "vendorId" : "customerId";
        var sums = await db.FirstAsync(
            $"""
            SELECT SUM(debit) AS debit, SUM(credit) AS credit FROM "LedgerEntry"
            WHERE mode = @mode AND "isArchived" = FALSE AND "ledgerType" = 'B2C' AND "{column}" = @partyId
              AND {LedgerFilter} {(string.IsNullOrEmpty(exclude) ? "" : "AND reference <> @exclude")}
            """, new { mode, partyId, exclude = exclude ?? "" });
        var debit = sums?.NumN("debit") is { } d && d != 0 ? d : 0;
        var credit = sums?.NumN("credit") is { } c && c != 0 ? c : 0;
        var raw = debit - credit;
        var balance = partyType == "CUSTOMER" ? credit - debit : raw;
        var status = Math.Abs(balance) < 0.005 ? "SETTLED"
            : partyType == "CUSTOMER" ? (balance >= 0 ? "RECEIVABLE" : "ADVANCE_FROM_CUSTOMER")
            : (balance >= 0 ? "PAYABLE" : "ADVANCE_TO_VENDOR");
        return new Dictionary<string, object?>
        {
            ["balance"] = balance, ["rawBalance"] = raw, ["totalDebit"] = debit, ["totalCredit"] = credit, ["status"] = status
        };
    }
}
