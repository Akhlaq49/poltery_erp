using System.Collections;
using Poultry.Domain;
using Poultry.Infrastructure.Database;

namespace Poultry.Infrastructure.Erp;

/// <summary>ExpenseValidationError from lib/accounting/expense-service.ts</summary>
public sealed class ExpenseValidationError(string message) : Exception(message);

/// <summary>lib/accounting/expense-service.ts</summary>
public static class ExpenseService
{
    private static readonly Dictionary<string, string> AccountCodes = new()
    {
        ["FUEL"] = "6200", ["LOADER"] = "6400", ["FOOD"] = "6500", ["MAINTENANCE"] = "6300", ["SALARY"] = "6100", ["OTHER"] = "6900"
    };

    public sealed class Input
    {
        public DateTime ExpenseDate { get; set; }
        public string Type { get; set; } = "";
        public double Amount { get; set; }
        public List<string> VehicleIds { get; set; } = [];
        public string? EmployeeId { get; set; }
        public string PaymentMethod { get; set; } = "";
        public string? AccountId { get; set; }
        public string? ChequeNumber { get; set; }
        public string? ChequeBank { get; set; }
        public DateTime? ChequeClearDate { get; set; }
        public string? OnlineRef { get; set; }
        public string? Notes { get; set; }
        public string Mode { get; set; } = "";
        public string? AllowInactiveAccountId { get; set; }
    }

    private static string? TrimOrNull(object? value) => value is string s && s.Trim() is { Length: > 0 } t ? t : null;

    private static DateTime ParseDate(object? value, string label) =>
        Dates.ParseRequiredDate(value, label, m => new ExpenseValidationError(m), allowFreeForm: true);

    /// <summary>normalizeExpenseInput(body, { defaultExpenseDate, fallbackMode, allowZeroAmount })</summary>
    public static Input Normalize(IDictionary<string, object?> body, DateTime? defaultExpenseDate = null, string? fallbackMode = null, bool allowZeroAmount = false)
    {
        object? Get(string key) => body.TryGetValue(key, out var v) ? v : null;
        var amount = body.ContainsKey("amount") ? Js.Number(Get("amount")) : double.NaN; // Number(undefined) is NaN, Number(null) is 0
        if (!Js.IsFinite(amount))
            throw new ExpenseValidationError("Amount must be a valid number");
        if (amount < 0)
            throw new ExpenseValidationError("Amount cannot be negative");
        if (!allowZeroAmount && amount == 0)
            throw new ExpenseValidationError("Amount must be greater than zero");
        var type = Get("type") is string t ? Text.ToUpperSnake(t) : "";
        if (type.Length == 0)
            throw new ExpenseValidationError("Expense type is required");
        var expenseDate = !body.ContainsKey("expenseDate") ? defaultExpenseDate : ParseDate(Get("expenseDate"), "Expense date");
        if (expenseDate is null)
            throw new ExpenseValidationError("Expense date is required");

        var rawVehicles = Get("vehicleIds") is IList list ? list.Cast<object?>().ToList()
            : Get("vehicleId") is { } single && Truthy(single) ? new List<object?> { single } : [];
        var vehicleIds = rawVehicles.OfType<string>().Select(v => v.Trim()).Where(v => v.Length > 0).Distinct().ToList();

        if (Get("paymentMethod") is not string methodText)
            throw new ExpenseValidationError("Payment method is required");
        var method = PaymentMethods.Normalize(methodText);
        var clear = Get("chequeClearDate");
        return new Input
        {
            ExpenseDate = expenseDate.Value,
            Type = type,
            Amount = amount,
            VehicleIds = vehicleIds,
            EmployeeId = TrimOrNull(Get("employeeId")),
            PaymentMethod = method,
            AccountId = TrimOrNull(Get("accountId")),
            ChequeNumber = TrimOrNull(Get("chequeNumber")),
            ChequeBank = TrimOrNull(Get("chequeBank")),
            ChequeClearDate = clear is null or "" ? null : ParseDate(clear, "Cheque clearing date"),
            OnlineRef = TrimOrNull(Get("onlineRef")),
            Notes = TrimOrNull(Get("notes")),
            Mode = BusinessModes.Resolve(Get("mode") as string, fallbackMode ?? BusinessModes.DefaultMode)
        };
    }

    private static bool Truthy(object? v) => v switch { null => false, string s => s.Length > 0, double d => d != 0 && !double.IsNaN(d), bool b => b, _ => true };

    /// <summary>resolveExpenseAccounts(tx, input): validates employee/vehicles, upserts the category, picks expense and payment accounts.</summary>
    public static async Task<(Row ExpenseAccount, Row PaymentAccount)> ResolveAccountsAsync(Db db, Input input)
    {
        if (input.EmployeeId is not null &&
            !await db.ScalarAsync<bool>("""SELECT EXISTS (SELECT 1 FROM "Employee" WHERE id = @id AND mode = @mode AND "isActive" AND NOT "isArchived")""",
                new { id = input.EmployeeId, mode = input.Mode }))
            throw new ExpenseValidationError("Selected employee is not available in the current mode");
        if (input.VehicleIds.Count > 0)
        {
            var found = await db.ScalarAsync<long>(
                """SELECT count(*) FROM "Vehicle" WHERE id = ANY(@ids) AND mode = @mode AND "isActive" AND NOT "isArchived" """,
                new { ids = input.VehicleIds.ToArray(), mode = input.Mode });
            if (found != input.VehicleIds.Count)
                throw new ExpenseValidationError("Selected vehicle is not available in the current mode");
        }
        if (await db.FirstAsync("""SELECT id FROM "ExpenseCategory" WHERE name = @name""", new { name = input.Type }) is null)
            await db.InsertAsync("ExpenseCategory", new Dictionary<string, object?> { ["name"] = input.Type });

        var code = AccountCodes.TryGetValue(input.Type, out var c) ? c : "6900";
        var expenseAccount = await db.FirstAsync(
            """SELECT * FROM "ChartOfAccounts" WHERE code = @code AND "accountType" = 'EXPENSE' AND "isActive" = TRUE LIMIT 1""", new { code })
            ?? throw new ExpenseValidationError("No active expense account is configured for " + Text.FromUpperSnake(input.Type));

        var subType = PaymentMethods.SettlementSubType(input.PaymentMethod);
        Row? paymentAccount = null;
        if (input.AccountId is not null)
        {
            var allowInactive = input.AllowInactiveAccountId is { Length: > 0 } && input.AccountId == input.AllowInactiveAccountId;
            paymentAccount = await db.FirstAsync(
                $"""
                SELECT * FROM "ChartOfAccounts" WHERE id = @id AND "accountSubType" = @subType::"AccountSubType"
                  AND ("isActive" = TRUE {(allowInactive ? "OR id = @allow" : "")}) LIMIT 1
                """, new { id = input.AccountId, subType, allow = input.AllowInactiveAccountId ?? "" })
                ?? throw new ExpenseValidationError(subType == "CASH" ? "Selected cash account is invalid or inactive" : "Selected bank account is invalid or inactive");
        }
        if (paymentAccount is null)
        {
            var accounts = await db.QueryAsync(
                """SELECT * FROM "ChartOfAccounts" WHERE "accountSubType" = @subType::"AccountSubType" AND "isActive" = TRUE ORDER BY code ASC""", new { subType });
            if (accounts.Count == 0)
                throw new ExpenseValidationError($"No active {(subType == "CASH" ? "cash" : "bank")} account is configured for this expense");
            if (accounts.Count > 1)
                throw new ExpenseValidationError(subType == "CASH" ? "Please select a cash account" : "Please select a bank account");
            paymentAccount = accounts[0];
        }
        return (expenseAccount, paymentAccount);
    }

    /// <summary>postExpenseAccounting(...): journal (Dr expense / Cr cash-bank), GL, payment, EXPENSE ledger entry.</summary>
    public static async Task<(Row Journal, Row Payment)> PostAsync(Db db, string expenseId, string expenseNumber, Input input,
        Row expenseAccount, Row paymentAccount, string userId, string mode)
    {
        var amount = Js.Dec(input.Amount);
        var description = input.Notes ?? expenseNumber;
        var journalNumber = await Numbers.GenerateAsync(db, $"JV-EXP-{Dates.CurrentYear}", "JournalEntry", "journalNumber");
        var journal = await CashBankService.CreateJournalAsync(db, new Dictionary<string, object?>
        {
            ["journalNumber"] = journalNumber, ["journalType"] = "CASH_DISBURSEMENT", ["status"] = "APPROVED", ["date"] = input.ExpenseDate,
            ["reference"] = expenseNumber, ["description"] = description, ["totalDebit"] = amount, ["totalCredit"] = amount,
            ["createdById"] = userId, ["approvedById"] = userId, ["approvedAt"] = Dates.UtcNow, ["mode"] = mode
        },
        [
            new() { ["accountId"] = expenseAccount.Str("id"), ["lineNumber"] = 1, ["description"] = description, ["debit"] = amount, ["credit"] = 0m, ["employeeId"] = input.EmployeeId },
            new() { ["accountId"] = paymentAccount.Str("id"), ["lineNumber"] = 2, ["description"] = description, ["debit"] = 0m, ["credit"] = amount, ["employeeId"] = input.EmployeeId }
        ]);
        foreach (var (account, debit, credit) in new[] { (expenseAccount.Str("id"), amount, 0m), (paymentAccount.Str("id"), 0m, amount) })
        {
            await db.InsertAsync("GeneralLedgerEntry", new Dictionary<string, object?>
            {
                ["accountId"] = account, ["date"] = input.ExpenseDate, ["journalId"] = journal.Str("id"), ["reference"] = journalNumber,
                ["description"] = description, ["debit"] = debit, ["credit"] = credit, ["balance"] = 0m, ["employeeId"] = input.EmployeeId, ["mode"] = mode
            });
        }
        var paymentNumber = await Numbers.GenerateAsync(db, $"PAY-{Dates.CurrentYear}", "Payment", "paymentNumber");
        var payment = await db.InsertAsync("Payment", new Dictionary<string, object?>
        {
            ["paymentDate"] = input.ExpenseDate, ["type"] = "EXPENSE_PAYMENT", ["amount"] = amount, ["paymentMethod"] = input.PaymentMethod,
            ["paymentNumber"] = paymentNumber, ["accountId"] = paymentAccount.Str("id"), ["chequeNumber"] = input.ChequeNumber,
            ["chequeBank"] = input.ChequeBank, ["chequeClearDate"] = input.ChequeClearDate, ["onlineReference"] = input.OnlineRef,
            ["reference"] = journalNumber, ["notes"] = input.Notes ?? "", ["expenseId"] = expenseId, ["journalEntryId"] = journal.Str("id"),
            ["createdById"] = userId, ["mode"] = mode
        });
        await db.InsertAsync("LedgerEntry", new Dictionary<string, object?>
        {
            ["date"] = input.ExpenseDate, ["ledgerType"] = "B2C", ["transactionType"] = "EXPENSE", ["reference"] = journalNumber,
            ["expenseId"] = expenseId, ["paymentId"] = payment.Str("id"), ["debit"] = amount, ["credit"] = 0m,
            ["paymentMethod"] = input.PaymentMethod, ["chequeNumber"] = input.ChequeNumber, ["chequeBank"] = input.ChequeBank,
            ["chequeClearDate"] = input.ChequeClearDate, ["onlineRef"] = input.OnlineRef, ["notes"] = input.Notes ?? "",
            ["accountId"] = paymentAccount.Str("id"), ["createdById"] = userId, ["mode"] = mode
        });
        await GlBalance.RebuildAsync(db, [expenseAccount.Str("id"), paymentAccount.Str("id")], mode);
        return (journal, payment);
    }
}
