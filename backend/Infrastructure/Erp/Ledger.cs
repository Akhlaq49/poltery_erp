using Poultry.Domain;
using Poultry.Infrastructure.Database;

namespace Poultry.Infrastructure.Erp;

/// <summary>Validation errors that routes translate to HTTP 400 (InventoryValidationError in lib/inventory.ts).</summary>
public class InventoryValidationError(string message) : Exception(message);

/// <summary>lib/accounting/gl-balance.ts</summary>
public static class GlBalance
{
    public static bool IsDebitNormal(string accountType) => accountType is "ASSET" or "EXPENSE";

    /// <summary>getNormalBalance(accountType, debit, credit)</summary>
    public static double Normal(string accountType, double debit, double credit) =>
        IsDebitNormal(accountType) ? debit - credit : credit - debit;

    /// <summary>rebuildGLBalances(tx, accountIds, mode): running balance per account in date/createdAt order.</summary>
    public static async Task RebuildAsync(Db db, IEnumerable<string?> accountIds, string mode)
    {
        var ids = Db.Ids(accountIds);
        if (ids.Length == 0)
            return;
        await db.ExecAsync(
            """
            UPDATE g SET balance = r.running
            FROM "GeneralLedgerEntry" g
            JOIN (
                SELECT e.id,
                       SUM(CASE WHEN a."accountType" IN ('ASSET', 'EXPENSE') THEN e.debit - e.credit ELSE e.credit - e.debit END)
                           OVER (PARTITION BY e."accountId" ORDER BY e.date, e."createdAt", e.id
                                 ROWS BETWEEN UNBOUNDED PRECEDING AND CURRENT ROW) AS running
                FROM "GeneralLedgerEntry" e
                JOIN "ChartOfAccounts" a ON a.id = e."accountId"
                WHERE e."accountId" = ANY(@ids) AND e.mode = @mode AND e."isArchived" = FALSE
            ) r ON g.id = r.id
            WHERE g.balance <> r.running OR g.balance IS NULL
            """, new { ids, mode });
    }
}

/// <summary>JournalService.generateNumber / generateJournalNumber / getDefaultAccounts (lib/accounting/journal-service.ts)</summary>
public static class Numbers
{
    private static readonly Dictionary<string, (string Table, string Column)> Targets = new()
    {
        ["journalEntry"] = ("JournalEntry", "journalNumber"),
        ["payment"] = ("Payment", "paymentNumber"),
        ["b2CPurchase"] = ("B2CPurchase", "purchaseNumber"),
        ["b2CSale"] = ("B2CSale", "saleNumber"),
        ["expense"] = ("Expense", "expenseNumber"),
        ["modeTransfer"] = ("ModeTransfer", "transferNumber")
    };

    /// <summary>
    /// generateNumber(prefix, model, field, client = prisma): latest value starting with prefix (string order desc),
    /// last "-" segment + 1, padded to 5. Uses the global client unless a client is passed explicitly.
    /// </summary>
    public static Task<string> GenerateAsync(Db db, string prefix, string table, string column, bool useTransactionClient = false)
    {
        async Task<string> Run(Db d)
        {
            var last = await d.ScalarAsync<string>(
                $"""SELECT "{column}" FROM "{table}"{d.ReadPast} WHERE "{column}" LIKE @pattern ORDER BY "{column}" DESC LIMIT 1""",
                new { pattern = EscapeLike(prefix) + "%" });
            var next = 1d;
            if (last is not null)
            {
                var parts = last.Split('-');
                var parsed = Js.ParseInt(parts[^1] is { Length: > 0 } p ? p : "0");
                if (!double.IsNaN(parsed))
                    next = parsed + 1;
            }
            return prefix + "-" + Js.Str(next).PadLeft(5, '0');
        }
        return useTransactionClient ? Run(db) : db.GlobalAsync(Run);
    }

    public static Task<string> GenerateByModelAsync(Db db, string prefix, string model, bool useTransactionClient = false)
    {
        var (table, column) = Targets[model];
        return GenerateAsync(db, prefix, table, column, useTransactionClient);
    }

    /// <summary>generateJournalNumber(type): JV-{type}-{year}-NNNNN</summary>
    public static Task<string> JournalAsync(Db db, string type) =>
        GenerateAsync(db, $"JV-{type}-{Dates.CurrentYear}", "JournalEntry", "journalNumber");

    public static string EscapeLike(string value) => value.Replace("\\", "\\\\").Replace("%", "\\%").Replace("_", "\\_").Replace("[", "\\[");
}

/// <summary>lib/payment-method.ts</summary>
public static class PaymentMethods
{
    public static string Normalize(object? value)
    {
        var text = (JsTruthy(value) ? Convert.ToString(value, System.Globalization.CultureInfo.InvariantCulture) ?? "" : "CASH").Trim().ToUpperInvariant();
        if (text is not ("CASH" or "BANK" or "CHEQUE" or "ONLINE"))
            throw new Exception("Invalid payment method");
        return text;
    }

    /// <summary>getSettlementAccountSubType(method)</summary>
    public static string SettlementSubType(object? method) => Normalize(method) is "BANK" or "CHEQUE" or "ONLINE" ? "BANK" : "CASH";

    private static bool JsTruthy(object? value) => value switch
    {
        null => false,
        string s => s.Length > 0,
        double d => d != 0 && !double.IsNaN(d),
        bool b => b,
        _ => true
    };

    /// <summary>formatSettlementAccountLabel(account)</summary>
    public static string AccountLabel(Row a)
    {
        var label = a.Str("code") + " - " + a.Str("name");
        var extra = new[]
        {
            a.StrN("bankAccountTitle") is { Length: > 0 } t ? t : null,
            a.StrN("bankAccountNumber") is { Length: > 0 } n ? "A/C " + n : null,
            a.StrN("bankIban") is { Length: > 0 } i ? "IBAN " + i : null
        }.Where(x => x is not null).ToList();
        var result = extra.Count > 0 ? label + " • " + string.Join(" • ", extra) : label;
        return a.TryGetValue("isActive", out var active) && active is false ? result + " (Inactive)" : result;
    }
}

/// <summary>CashBankService (lib/accounting/cash-bank-service.ts)</summary>
public static class CashBankService
{
    public sealed class PaymentInput
    {
        public object? Date { get; set; }
        public string PartyId { get; set; } = "";
        public double Amount { get; set; }
        public object? PaymentMethod { get; set; }
        public string? AccountId { get; set; }
        public string? Reference { get; set; }
        public string? Notes { get; set; }
        public string? ChequeNumber { get; set; }
        public string? ChequeBank { get; set; }
        public object? ChequeClearDate { get; set; }
        public string? OnlineReference { get; set; }
        public string Mode { get; set; } = "";
        public string UserId { get; set; } = "";
        public string? B2CPurchaseId { get; set; }
        public string? B2CSaleId { get; set; }
        public string? ExpenseId { get; set; }
        public string? TransactionLinkMode { get; set; }
        public DateTime? CreatedAt { get; set; }
        public string? AllowInactiveAccountId { get; set; }
    }

    /// <summary>resolveSettlementAccount(tx, paymentMethod, accountId, { allowInactiveAccountId })</summary>
    public static async Task<Row> ResolveSettlementAccountAsync(Db db, string paymentMethod, string? accountId, string? allowInactiveAccountId = null)
    {
        var subType = PaymentMethods.SettlementSubType(paymentMethod);
        if (!string.IsNullOrEmpty(accountId))
        {
            var allowInactive = allowInactiveAccountId is { Length: > 0 } && accountId == allowInactiveAccountId;
            var account = await db.FirstAsync(
                $"""
                SELECT * FROM "ChartOfAccounts"
                WHERE id = @accountId AND "accountSubType" = @subType::"AccountSubType"
                  AND ("isActive" = TRUE {(allowInactive ? "OR id = @allowInactiveAccountId" : "")})
                LIMIT 1
                """, new { accountId, subType, allowInactiveAccountId = allowInactiveAccountId ?? "" });
            return account ?? throw new InventoryValidationError(subType == "CASH"
                ? "Selected cash account is invalid or inactive"
                : "Selected bank account is invalid or inactive");
        }
        var accounts = await db.QueryAsync(
            """SELECT * FROM "ChartOfAccounts" WHERE "accountSubType" = @subType::"AccountSubType" AND "isActive" = TRUE ORDER BY code ASC""",
            new { subType });
        if (accounts.Count == 0)
            throw new InventoryValidationError($"No active {(subType == "CASH" ? "cash" : "bank")} account is configured");
        if (accounts.Count > 1)
            throw new InventoryValidationError(subType == "CASH" ? "Please select a cash account" : "Please select a bank account");
        return accounts[0];
    }

    /// <summary>updateGLBalance: create one GL row then rebuild that account.</summary>
    public static async Task AddGlEntryAsync(Db db, string accountId, DateTime date, string journalId, string reference,
        string description, decimal debit, decimal credit, string mode, DateTime? createdAt = null,
        string? vendorId = null, string? customerId = null, string? employeeId = null)
    {
        var data = new Dictionary<string, object?>
        {
            ["accountId"] = accountId,
            ["date"] = date,
            ["journalId"] = journalId,
            ["reference"] = reference,
            ["description"] = description,
            ["debit"] = debit,
            ["credit"] = credit,
            ["balance"] = 0m,
            ["mode"] = mode,
            ["createdAt"] = createdAt
        };
        if (vendorId is not null) data["vendorId"] = vendorId;
        if (customerId is not null) data["customerId"] = customerId;
        if (employeeId is not null) data["employeeId"] = employeeId;
        await db.InsertAsync("GeneralLedgerEntry", data);
        await GlBalance.RebuildAsync(db, [accountId], mode);
    }

    public static async Task<Row> CreateJournalAsync(Db db, Dictionary<string, object?> journal, IEnumerable<Dictionary<string, object?>> lines)
    {
        var entry = await db.InsertAsync("JournalEntry", journal);
        foreach (var line in lines)
        {
            line["journalId"] = entry.Str("id");
            await db.InsertAsync("JournalLine", line);
        }
        return entry;
    }

    /// <summary>createVendorPayment(tx, input)</summary>
    public static async Task<Row> CreateVendorPaymentAsync(Db db, PaymentInput p)
    {
        var date = Dates.ParseLocalDate(p.Date);
        var createdAt = p.CreatedAt ?? Dates.UtcNow;
        var amount = Js.Dec(p.Amount);
        var method = PaymentMethods.Normalize(p.PaymentMethod);
        var account = await ResolveSettlementAccountAsync(db, method, p.AccountId, p.AllowInactiveAccountId);
        var linkedPurchaseId = p.TransactionLinkMode == "ledgerOnly" ? null : (p.B2CPurchaseId is { Length: > 0 } x ? x : null);
        var chequeClearDate = Dates.ParseLocalDateOrNull(p.ChequeClearDate);

        var ledger = await db.InsertAsync("LedgerEntry", new Dictionary<string, object?>
        {
            ["date"] = date, ["ledgerType"] = "B2C", ["transactionType"] = "PAYMENT", ["vendorId"] = p.PartyId,
            ["reference"] = p.Reference ?? "", ["debit"] = 0m, ["credit"] = amount, ["paymentMethod"] = method,
            ["chequeNumber"] = Nz(p.ChequeNumber), ["chequeBank"] = Nz(p.ChequeBank), ["chequeClearDate"] = chequeClearDate,
            ["onlineRef"] = Nz(p.OnlineReference), ["notes"] = p.Notes ?? "", ["accountId"] = account.Str("id"),
            ["createdById"] = p.UserId, ["b2cPurchaseId"] = Nz(p.B2CPurchaseId), ["expenseId"] = Nz(p.ExpenseId),
            ["mode"] = p.Mode, ["createdAt"] = createdAt
        });
        var ap = await db.FirstAsync("""SELECT * FROM "ChartOfAccounts" WHERE code = '2100' AND "isActive" = TRUE LIMIT 1""")
                 ?? throw new Exception("Required accounts (AP or Cash) not found for payment");
        var year = Dates.CurrentYear;
        var journalNumber = await Numbers.GenerateAsync(db, $"JV-PAY-{year}", "JournalEntry", "journalNumber");
        var notes = p.Notes is { Length: > 0 } n ? n : null;
        var journal = await CreateJournalAsync(db, new Dictionary<string, object?>
        {
            ["journalNumber"] = journalNumber, ["journalType"] = "CASH_DISBURSEMENT", ["status"] = "APPROVED", ["date"] = date,
            ["description"] = notes ?? "Payment to vendor", ["totalDebit"] = amount, ["totalCredit"] = amount,
            ["createdById"] = p.UserId, ["approvedById"] = p.UserId, ["approvedAt"] = Dates.UtcNow, ["mode"] = p.Mode,
            ["createdAt"] = createdAt
        },
        [
            new() { ["accountId"] = ap.Str("id"), ["lineNumber"] = 1, ["description"] = notes ?? "", ["debit"] = amount, ["credit"] = 0m, ["vendorId"] = p.PartyId },
            new() { ["accountId"] = account.Str("id"), ["lineNumber"] = 2, ["description"] = notes ?? "", ["debit"] = 0m, ["credit"] = amount, ["vendorId"] = p.PartyId }
        ]);
        await AddGlEntryAsync(db, ap.Str("id"), date, journal.Str("id"), journalNumber, notes ?? "", amount, 0m, p.Mode, createdAt, vendorId: p.PartyId);
        await AddGlEntryAsync(db, account.Str("id"), date, journal.Str("id"), journalNumber, notes ?? "", 0m, amount, p.Mode, createdAt, vendorId: p.PartyId);
        await db.UpdateByIdAsync("LedgerEntry", ledger.Str("id"), new Dictionary<string, object?> { ["reference"] = journalNumber });

        var paymentNumber = await Numbers.GenerateAsync(db, $"PAY-{year}", "Payment", "paymentNumber");
        var payment = await db.InsertAsync("Payment", new Dictionary<string, object?>
        {
            ["paymentNumber"] = paymentNumber, ["paymentDate"] = date,
            ["type"] = p.B2CPurchaseId is { Length: > 0 } ? "VENDOR_PAYMENT" : "STANDALONE_VENDOR_PAYMENT",
            ["amount"] = amount, ["paymentMethod"] = method, ["accountId"] = account.Str("id"),
            ["chequeNumber"] = Nz(p.ChequeNumber), ["chequeBank"] = Nz(p.ChequeBank), ["chequeClearDate"] = chequeClearDate,
            ["onlineReference"] = Nz(p.OnlineReference), ["reference"] = journalNumber, ["notes"] = p.Notes ?? "",
            ["vendorId"] = p.PartyId, ["b2cPurchaseId"] = linkedPurchaseId, ["expenseId"] = Nz(p.ExpenseId),
            ["journalEntryId"] = journal.Str("id"), ["createdById"] = p.UserId, ["mode"] = p.Mode, ["createdAt"] = createdAt
        });
        await db.UpdateByIdAsync("LedgerEntry", ledger.Str("id"), new Dictionary<string, object?> { ["paymentId"] = payment.Str("id") });
        await Audit.LogAsync(db, p.UserId, "CREATE", "VendorPayment", payment.Str("id"), null,
            new Dictionary<string, object?> { ["amount"] = amount, ["vendorId"] = p.PartyId, ["date"] = date, ["paymentNumber"] = paymentNumber }, p.Mode);
        return payment;
    }

    /// <summary>createCustomerReceipt(tx, input)</summary>
    public static async Task<Row> CreateCustomerReceiptAsync(Db db, PaymentInput p)
    {
        var date = Dates.ParseLocalDate(p.Date);
        var createdAt = p.CreatedAt ?? Dates.UtcNow;
        var amount = Js.Dec(p.Amount);
        var method = PaymentMethods.Normalize(p.PaymentMethod);
        var account = await ResolveSettlementAccountAsync(db, method, p.AccountId, p.AllowInactiveAccountId);
        var linkedSaleId = p.TransactionLinkMode == "ledgerOnly" ? null : (p.B2CSaleId is { Length: > 0 } x ? x : null);
        var chequeClearDate = Dates.ParseLocalDateOrNull(p.ChequeClearDate);

        var ledger = await db.InsertAsync("LedgerEntry", new Dictionary<string, object?>
        {
            ["date"] = date, ["ledgerType"] = "B2C", ["transactionType"] = "RECEIPT", ["customerId"] = p.PartyId,
            ["reference"] = p.Reference ?? "", ["debit"] = amount, ["credit"] = 0m, ["paymentMethod"] = method,
            ["chequeNumber"] = Nz(p.ChequeNumber), ["chequeBank"] = Nz(p.ChequeBank), ["chequeClearDate"] = chequeClearDate,
            ["onlineRef"] = Nz(p.OnlineReference), ["notes"] = p.Notes ?? "", ["accountId"] = account.Str("id"),
            ["createdById"] = p.UserId, ["b2cSaleId"] = Nz(p.B2CSaleId), ["mode"] = p.Mode, ["createdAt"] = createdAt
        });
        var ar = await db.FirstAsync("""SELECT * FROM "ChartOfAccounts" WHERE code = '1100' AND "isActive" = TRUE LIMIT 1""")
                 ?? throw new Exception("Required accounts (AR or Cash) not found for receipt");
        var year = Dates.CurrentYear;
        var journalNumber = await Numbers.GenerateAsync(db, $"JV-RCPT-{year}", "JournalEntry", "journalNumber");
        var notes = p.Notes is { Length: > 0 } n ? n : null;
        var journal = await CreateJournalAsync(db, new Dictionary<string, object?>
        {
            ["journalNumber"] = journalNumber, ["journalType"] = "CASH_RECEIPT", ["status"] = "APPROVED", ["date"] = date,
            ["description"] = notes ?? "Receipt from customer", ["totalDebit"] = amount, ["totalCredit"] = amount,
            ["createdById"] = p.UserId, ["approvedById"] = p.UserId, ["approvedAt"] = Dates.UtcNow, ["mode"] = p.Mode,
            ["createdAt"] = createdAt
        },
        [
            new() { ["accountId"] = account.Str("id"), ["lineNumber"] = 1, ["description"] = notes ?? "", ["debit"] = amount, ["credit"] = 0m, ["customerId"] = p.PartyId },
            new() { ["accountId"] = ar.Str("id"), ["lineNumber"] = 2, ["description"] = notes ?? "", ["debit"] = 0m, ["credit"] = amount, ["customerId"] = p.PartyId }
        ]);
        await AddGlEntryAsync(db, account.Str("id"), date, journal.Str("id"), journalNumber, notes ?? "", amount, 0m, p.Mode, createdAt, customerId: p.PartyId);
        await AddGlEntryAsync(db, ar.Str("id"), date, journal.Str("id"), journalNumber, notes ?? "", 0m, amount, p.Mode, createdAt, customerId: p.PartyId);
        await db.UpdateByIdAsync("LedgerEntry", ledger.Str("id"), new Dictionary<string, object?> { ["reference"] = journalNumber });

        var paymentNumber = await Numbers.GenerateAsync(db, $"RCPT-{year}", "Payment", "paymentNumber");
        var payment = await db.InsertAsync("Payment", new Dictionary<string, object?>
        {
            ["paymentNumber"] = paymentNumber, ["paymentDate"] = date, ["type"] = "CUSTOMER_RECEIPT",
            ["amount"] = amount, ["paymentMethod"] = method, ["accountId"] = account.Str("id"),
            ["chequeNumber"] = Nz(p.ChequeNumber), ["chequeBank"] = Nz(p.ChequeBank), ["chequeClearDate"] = chequeClearDate,
            ["onlineReference"] = Nz(p.OnlineReference), ["reference"] = journalNumber, ["notes"] = p.Notes ?? "",
            ["customerId"] = p.PartyId, ["b2cSaleId"] = linkedSaleId, ["journalEntryId"] = journal.Str("id"),
            ["createdById"] = p.UserId, ["mode"] = p.Mode, ["createdAt"] = createdAt
        });
        await db.UpdateByIdAsync("LedgerEntry", ledger.Str("id"), new Dictionary<string, object?> { ["paymentId"] = payment.Str("id") });
        await Audit.LogAsync(db, p.UserId, "CREATE", "CustomerReceipt", payment.Str("id"), null,
            new Dictionary<string, object?> { ["amount"] = amount, ["customerId"] = p.PartyId, ["date"] = date, ["paymentNumber"] = paymentNumber }, p.Mode);
        return payment;
    }

    private static string? Nz(string? value) => string.IsNullOrEmpty(value) ? null : value;
}

/// <summary>lib/inventory.ts</summary>
public static class InventoryService
{
    public const string ItemCode = "POULTRY-001";

    public static DateTime ParseRequiredDate(object? value, string label) =>
        Dates.ParseRequiredDate(value, label, m => new InventoryValidationError(m));

    public static async Task<Row> EnsureItemAsync(Db db)
    {
        var item = await db.FirstAsync("""SELECT * FROM "InventoryItem" WHERE code = @code LIMIT 1""", new { code = ItemCode });
        return item ?? await db.InsertAsync("InventoryItem", new Dictionary<string, object?>
        {
            ["code"] = ItemCode, ["name"] = "Live Poultry", ["unit"] = "KG", ["costingMethod"] = "WEIGHTED_AVERAGE"
        });
    }

    public static async Task EnsureVendorAsync(Db db, string vendorId, string mode)
    {
        if (!await db.ScalarAsync<bool>("""SELECT EXISTS (SELECT 1 FROM "Vendor" WHERE id = @vendorId AND mode = @mode AND "isActive" AND NOT "isArchived")""", new { vendorId, mode }))
            throw new InventoryValidationError("Selected vendor is not available in the current mode");
    }

    public static async Task EnsureCustomerAsync(Db db, string customerId, string mode)
    {
        if (!await db.ScalarAsync<bool>("""SELECT EXISTS (SELECT 1 FROM "Customer" WHERE id = @customerId AND mode = @mode AND "isActive" AND NOT "isArchived")""", new { customerId, mode }))
            throw new InventoryValidationError("Selected customer is not available in the current mode");
    }

    public static async Task EnsureVehicleAsync(Db db, string? vehicleId, string mode)
    {
        if (string.IsNullOrEmpty(vehicleId))
            return;
        if (!await db.ScalarAsync<bool>("""SELECT EXISTS (SELECT 1 FROM "Vehicle" WHERE id = @vehicleId AND mode = @mode AND "isActive" AND NOT "isArchived")""", new { vehicleId, mode }))
            throw new InventoryValidationError("Selected vehicle is not available in the current mode");
    }

    /// <summary>getAvailableStock(tx, { mode, date, excludeSaleId })</summary>
    public static async Task<double> AvailableStockAsync(Db db, string mode, object? date, string? excludeSaleId = null)
    {
        var day = Dates.ParseLocalDate(date);
        var endOfDay = Dates.Utc(day.Year, day.Month, day.Day, 23, 59, 59, 999);
        var itemId = await db.ScalarAsync<string>("""SELECT id FROM "InventoryItem" WHERE code = @code LIMIT 1""", new { code = ItemCode });
        if (itemId is null)
            return 0;
        var sum = await db.ScalarAsync<decimal?>(
            $"""
            SELECT SUM(quantity) FROM "InventoryTransaction"
            WHERE "itemId" = @itemId AND mode = @mode AND "isArchived" = FALSE AND date <= @endOfDay
              AND type IN ('PURCHASE', 'SALE')
              {(string.IsNullOrEmpty(excludeSaleId) ? "" : "AND (\"b2cSaleId\" IS NULL OR \"b2cSaleId\" <> @excludeSaleId)")}
            """, new { itemId, mode, endOfDay, excludeSaleId = excludeSaleId ?? "" });
        return Js.Round3(sum is { } s ? (double)s : 0);
    }

    /// <summary>
    /// recalculateSaleCostsFrom(tx, { mode, fromDate }): replays weighted-average cost over PURCHASE/SALE movements,
    /// fixes sale COGS and rebuilds the affected sale journals.
    /// </summary>
    public static async Task RecalculateFromAsync(Db db, string mode, DateTime fromDate)
    {
        var item = await db.FirstAsync("""SELECT * FROM "InventoryItem" WHERE code = @code LIMIT 1""", new { code = ItemCode });
        if (item is null)
            return;
        var ar = await AccountByCodeAsync(db, "1100");
        var revenue = await AccountByCodeAsync(db, "4000");
        var cogs = await AccountByCodeAsync(db, "5000");
        var stock = await InventoryAccountAsync(db);
        if (ar is null || revenue is null || cogs is null || stock is null)
            throw new InventoryValidationError("Required sales accounts (AR, Revenue, COGS, Poultry Stock) are not configured");

        var movements = await db.QueryAsync(
            """
            SELECT id, date, type::text AS type, quantity, "unitCost", "totalCost", "createdAt", "b2cSaleId"
            FROM "InventoryTransaction"
            WHERE "itemId" = @itemId AND mode = @mode AND "isArchived" = FALSE AND type IN ('PURCHASE', 'SALE')
            ORDER BY date ASC, "createdAt" ASC
            """, new { itemId = item.Str("id"), mode });
        double qty = 0, value = 0;
        var affectedSales = new List<string>();
        foreach (var m in movements)
        {
            var quantity = m.Num("quantity");
            if (m.Str("type") == "PURCHASE")
            {
                qty = Js.Round3(qty + quantity);
                value = Js.Round2(value + m.Num("totalCost"));
                continue;
            }
            var sold = Math.Abs(quantity);
            var unitCost = qty > 0 ? Js.Round2(value / qty) : 0;
            var totalCost = Js.Round2(sold * unitCost);
            if (Js.Round2(m.Num("unitCost")) != unitCost || Js.Round2(m.Num("totalCost")) != totalCost)
            {
                await db.ExecAsync("""UPDATE "InventoryTransaction" SET "unitCost" = @unitCost, "totalCost" = @totalCost WHERE id = @id""",
                    new { unitCost = Js.Dec(unitCost), totalCost = Js.Dec(totalCost), id = m.Str("id") });
            }
            if (m.StrN("b2cSaleId") is { } saleId && m.Date("date") >= fromDate && !affectedSales.Contains(saleId))
                affectedSales.Add(saleId);
            qty = Js.Round3(qty - sold);
            value = Js.Round2(value - totalCost);
            if (Math.Abs(qty) < 0.0005) qty = 0;
            if (Math.Abs(value) < 0.005) value = 0;
        }

        foreach (var saleId in affectedSales)
        {
            var sale = await db.FirstAsync("""SELECT id, "saleDate", "saleNumber", "totalAmount", notes, "customerId" FROM "B2CSale" WHERE id = @saleId""", new { saleId });
            var movement = await db.FirstAsync("""SELECT "totalCost" FROM "InventoryTransaction" WHERE "b2cSaleId" = @saleId AND "isArchived" = FALSE LIMIT 1""", new { saleId });
            var ledger = await db.FirstAsync("""SELECT reference FROM "LedgerEntry" WHERE "b2cSaleId" = @saleId AND "transactionType" = 'SALE' AND "isArchived" = FALSE LIMIT 1""", new { saleId });
            if (sale is null || movement is null || string.IsNullOrEmpty(ledger?.StrN("reference")))
                continue;
            var journal = await db.FirstAsync("""SELECT id, "journalNumber", "createdAt" FROM "JournalEntry" WHERE "journalNumber" = @n""", new { n = ledger!.Str("reference") });
            if (journal is null)
                continue;
            var cost = Js.Round2(movement.Num("totalCost"));
            var amount = Js.Round2(sale.Num("totalAmount"));
            var description = sale.StrN("notes") is { Length: > 0 } notes ? notes : sale.Str("saleNumber");
            await db.ExecAsync("""DELETE FROM "JournalLine" WHERE "journalId" = @id""", new { id = journal.Str("id") });
            var lines = new List<(string Account, int Line, double Debit, double Credit)>
            {
                (ar.Str("id"), 1, amount, 0), (revenue.Str("id"), 2, 0, amount)
            };
            if (cost > 0)
            {
                lines.Add((cogs.Str("id"), 3, cost, 0));
                lines.Add((stock.Str("id"), 4, 0, cost));
            }
            foreach (var l in lines)
            {
                await db.InsertAsync("JournalLine", new Dictionary<string, object?>
                {
                    ["journalId"] = journal.Str("id"), ["accountId"] = l.Account, ["lineNumber"] = l.Line, ["description"] = description,
                    ["debit"] = Js.Dec(l.Debit), ["credit"] = Js.Dec(l.Credit), ["customerId"] = sale.Str("customerId")
                });
            }
            await db.UpdateByIdAsync("JournalEntry", journal.Str("id"), new Dictionary<string, object?>
            {
                ["date"] = sale.Date("saleDate"), ["journalType"] = "SALES", ["description"] = description,
                ["totalDebit"] = Js.Dec(amount + cost), ["totalCredit"] = Js.Dec(amount + cost), ["mode"] = mode
            });
            await db.ExecAsync("""DELETE FROM "GeneralLedgerEntry" WHERE "journalId" = @id""", new { id = journal.Str("id") });
            foreach (var l in lines)
            {
                await db.InsertAsync("GeneralLedgerEntry", new Dictionary<string, object?>
                {
                    ["accountId"] = l.Account, ["date"] = sale.Date("saleDate"), ["journalId"] = journal.Str("id"),
                    ["reference"] = journal.Str("journalNumber"), ["description"] = description,
                    ["debit"] = Js.Dec(l.Debit), ["credit"] = Js.Dec(l.Credit), ["balance"] = 0m,
                    ["customerId"] = sale.Str("customerId"), ["mode"] = mode, ["createdAt"] = journal.Date("createdAt")
                });
            }
        }
        await GlBalance.RebuildAsync(db, [ar.Str("id"), revenue.Str("id"), cogs.Str("id"), stock.Str("id")], mode);
    }

    public static Task<Row?> AccountByCodeAsync(Db db, string code) =>
        db.FirstAsync("""SELECT * FROM "ChartOfAccounts" WHERE code = @code AND "isActive" = TRUE LIMIT 1""", new { code });

    /// <summary>getInventoryAccount (code 1210 "Poultry Stock").</summary>
    public static Task<Row?> InventoryAccountAsync(Db db) => AccountByCodeAsync(db, "1210");
}
