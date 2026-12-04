using System.Text.RegularExpressions;
using Poultry.Domain;
using Poultry.Infrastructure.Database;

namespace Poultry.Infrastructure.Erp;

/// <summary>TransferValidationError from lib/accounting/transfer-service.ts</summary>
public sealed class TransferValidationError(string message) : Exception(message);

/// <summary>lib/accounting/transfer-service.ts</summary>
public static partial class TransferService
{
    public const string InterModeReceivableCode = "1110";
    public const string InterModePayableCode = "2200";

    public sealed record TargetPartyRef(string Type, string Id);

    public sealed record TargetParty(string Type, string Id, string Label, string? CustomerId, string? VendorId)
    {
        public Dictionary<string, object?> ToJson() => new()
        {
            ["type"] = Type, ["id"] = Id, ["label"] = Label, ["customerId"] = CustomerId, ["vendorId"] = VendorId
        };
    }

    public sealed record Line(string AccountId, double Debit, double Credit, string? CustomerId, string? VendorId);

    /// <summary>buildModeTransferDescriptions</summary>
    public static (string? Notes, string Outgoing, string Incoming) Descriptions(string fromMode, string toMode, string fromAccountName, string toAccountName, object? notes)
    {
        var from = BusinessModes.DisplayLabel(fromMode);
        var to = BusinessModes.DisplayLabel(toMode);
        var normalized = notes is string s && s.Trim().Length > 0 ? s.Trim() : null;
        return (normalized,
            normalized is not null ? $"Transferred to {to} ({toAccountName}) - {normalized}" : $"Transferred to {to} ({toAccountName})",
            normalized is not null ? $"Received from {from} ({fromAccountName}) - {normalized}" : $"Received from {from} ({fromAccountName})");
    }

    /// <summary>parseModeTransferTargetParty</summary>
    public static TargetPartyRef? ParseTargetParty(object? targetPartyType, object? targetPartyId)
    {
        var id = targetPartyId is string s ? s.Trim() : "";
        if (id.Length == 0)
            return null;
        var type = targetPartyType is string t ? t.Trim().ToUpperInvariant() : "";
        if (type is not ("CUSTOMER" or "VENDOR"))
            throw new TransferValidationError("Target party type is invalid");
        return new TargetPartyRef(type, id);
    }

    /// <summary>resolveModeTransferTargetParty(tx, ref, toMode)</summary>
    public static async Task<TargetParty?> ResolveTargetPartyAsync(Db db, TargetPartyRef? target, string mode)
    {
        if (target is null)
            return null;
        if (target.Type == "CUSTOMER")
        {
            var c = await db.FirstAsync("""SELECT id, name FROM "Customer" WHERE id = @id AND mode = @mode AND "isActive" AND NOT "isArchived" LIMIT 1""", new { id = target.Id, mode })
                    ?? throw new TransferValidationError("Selected customer is not available in the receiver mode");
            return new TargetParty("CUSTOMER", c.Str("id"), c.Str("name"), c.Str("id"), null);
        }
        var v = await db.FirstAsync("""SELECT id, "personName", "companyName" FROM "Vendor" WHERE id = @id AND mode = @mode AND "isActive" AND NOT "isArchived" LIMIT 1""", new { id = target.Id, mode })
                ?? throw new TransferValidationError("Selected vendor is not available in the receiver mode");
        var label = v.StrN("companyName") is { Length: > 0 } company ? $"{v.Str("personName")} ({company})" : v.Str("personName");
        return new TargetParty("VENDOR", v.Str("id"), label, null, v.Str("id"));
    }

    /// <summary>getModeTransferTargetPartyControlAccount</summary>
    public static async Task<Row?> ControlAccountAsync(Db db, TargetParty? party)
    {
        if (party is null)
            return null;
        var (code, subType, error) = party.Type == "CUSTOMER"
            ? ("1100", "ACCOUNTS_RECEIVABLE", "Accounts receivable account is not configured")
            : ("2100", "ACCOUNTS_PAYABLE", "Accounts payable account is not configured");
        return await db.FirstAsync(
                   """SELECT id FROM "ChartOfAccounts" WHERE code = @code AND "accountSubType" = @subType::"AccountSubType" AND "isActive" = TRUE LIMIT 1""",
                   new { code, subType })
               ?? throw new TransferValidationError(error);
    }

    /// <summary>buildModeTransferTargetLines</summary>
    public static List<Line> TargetLines(object? amountValue, string targetAccountId, string interModePayableId, TargetParty? party, string? controlAccountId)
    {
        var amount = amountValue is double d ? d : Js.Number(amountValue);
        if (!Js.IsFinite(amount) || amount <= 0)
            throw new TransferValidationError("Transfer amount must be greater than zero");
        var (customerId, vendorId) = (party?.CustomerId, party?.VendorId);
        var lines = new List<Line>
        {
            new(targetAccountId, amount, 0, customerId, vendorId),
            new(interModePayableId, 0, amount, customerId, vendorId)
        };
        if (party is null)
            return lines;
        if (controlAccountId is null)
            throw new TransferValidationError(party.Type == "CUSTOMER" ? "Accounts receivable account is not configured" : "Accounts payable account is not configured");
        if (party.Type == "CUSTOMER")
        {
            lines.Add(new(interModePayableId, amount, 0, customerId, vendorId));
            lines.Add(new(controlAccountId, 0, amount, customerId, vendorId));
        }
        else
        {
            lines.Add(new(controlAccountId, amount, 0, customerId, vendorId));
            lines.Add(new(targetAccountId, 0, amount, customerId, vendorId));
        }
        return lines;
    }

    public static (double Debit, double Credit) Totals(IEnumerable<Line> lines) =>
        lines.Aggregate((0d, 0d), (acc, l) => (acc.Item1 + l.Debit, acc.Item2 + l.Credit));

    private const string TargetLedgerWhere =
        """reference = @ref AND mode = ANY(@modes) AND "ledgerType" = 'B2C' AND "isArchived" = FALSE AND (("transactionType" = 'RECEIPT' AND "customerId" IS NOT NULL) OR ("transactionType" = 'PAYMENT' AND "vendorId" IS NOT NULL))""";

    /// <summary>findModeTransferTargetParty(tx, { targetJournalNumber, targetJournalId, targetMode })</summary>
    public static async Task<TargetPartyRef?> FindTargetPartyAsync(Db db, string journalNumber, string? journalId, string mode)
    {
        var entry = await db.FirstAsync($"""SELECT "customerId", "vendorId" FROM "LedgerEntry" WHERE {TargetLedgerWhere} ORDER BY "createdAt" ASC, id ASC LIMIT 1""",
            new { @ref = journalNumber, modes = new[] { mode } });
        if (entry?.StrN("customerId") is { Length: > 0 } c)
            return new TargetPartyRef("CUSTOMER", c);
        if (entry?.StrN("vendorId") is { Length: > 0 } v)
            return new TargetPartyRef("VENDOR", v);
        var payment = await db.FirstAsync(
            $"""SELECT "customerId", "vendorId" FROM "Payment" WHERE mode = @mode AND "isArchived" = FALSE AND (reference = @ref {(journalId is not null ? "OR \"journalEntryId\" = @jid" : "")}) ORDER BY "createdAt" ASC, id ASC LIMIT 1""",
            new { mode, @ref = journalNumber, jid = journalId ?? "" });
        if (payment?.StrN("customerId") is { Length: > 0 } pc)
            return new TargetPartyRef("CUSTOMER", pc);
        if (payment?.StrN("vendorId") is { Length: > 0 } pv)
            return new TargetPartyRef("VENDOR", pv);
        return null;
    }

    /// <summary>syncModeTransferTargetSettlement: party receipt/payment rows mirroring the receiver journal.</summary>
    public static async Task<Row?> SyncTargetSettlementAsync(Db db, string targetJournalId, string targetJournalNumber, string targetMode,
        IEnumerable<string>? clearModes, DateTime transferDate, double amount, Row targetAccount, TargetParty? party, string userId,
        string description, DateTime? createdAt)
    {
        var modes = new[] { targetMode }.Concat(clearModes ?? []).Distinct().ToArray();
        var paymentIds = (await db.QueryAsync($"""SELECT "paymentId" FROM "LedgerEntry" WHERE {TargetLedgerWhere}""", new { @ref = targetJournalNumber, modes }))
            .Select(r => r.StrN("paymentId")).Where(p => !string.IsNullOrEmpty(p)).Distinct().Select(p => p!).ToArray();
        var payments = await db.QueryAsync(
            $"""SELECT id, type::text AS type FROM "Payment" WHERE "isArchived" = FALSE AND ("journalEntryId" = @jid {(paymentIds.Length > 0 ? "OR id = ANY(@ids)" : "")})""",
            new { jid = targetJournalId, ids = paymentIds });
        await db.ExecAsync($"""DELETE FROM "LedgerEntry" WHERE {TargetLedgerWhere}""", new { @ref = targetJournalNumber, modes });
        if (party is null)
        {
            if (payments.Count > 0)
                await db.ExecAsync("""DELETE FROM "Payment" WHERE id = ANY(@ids)""", new { ids = payments.Select(p => p.Str("id")).ToArray() });
            return null;
        }
        var isCustomer = party.Type == "CUSTOMER";
        var paymentType = isCustomer ? "STANDALONE_CUSTOMER_RECEIPT" : "STANDALONE_VENDOR_PAYMENT";
        var keep = payments.FirstOrDefault(p => p.Str("type") == paymentType);
        var remove = payments.Where(p => p.Str("id") != keep?.Str("id")).Select(p => p.Str("id")).ToArray();
        var method = targetAccount.Str("accountSubType") == "CASH" ? "CASH" : "BANK";
        if (remove.Length > 0)
            await db.ExecAsync("""DELETE FROM "Payment" WHERE id = ANY(@remove)""", new { remove });
        var data = new Dictionary<string, object?>
        {
            ["paymentDate"] = transferDate, ["type"] = paymentType, ["amount"] = Js.Dec(amount), ["paymentMethod"] = method,
            ["accountId"] = targetAccount.Str("id"), ["chequeNumber"] = null, ["chequeBank"] = null, ["chequeClearDate"] = null,
            ["onlineReference"] = null, ["reference"] = targetJournalNumber, ["notes"] = description, ["b2cPurchaseId"] = null,
            ["b2cSaleId"] = null, ["expenseId"] = null, ["vendorId"] = party.VendorId, ["customerId"] = party.CustomerId,
            ["journalEntryId"] = targetJournalId, ["mode"] = targetMode
        };
        string paymentId;
        if (keep is not null)
        {
            await db.UpdateByIdAsync("Payment", keep.Str("id"), data);
            paymentId = keep.Str("id");
        }
        else
        {
            data["paymentNumber"] = await Numbers.GenerateAsync(db, $"{(isCustomer ? "RCPT" : "PAY")}-{Dates.CurrentYear}", "Payment", "paymentNumber", useTransactionClient: true);
            data["createdById"] = userId;
            data["createdAt"] = createdAt;
            paymentId = (await db.InsertAsync("Payment", data)).Str("id");
        }
        return await db.InsertAsync("LedgerEntry", new Dictionary<string, object?>
        {
            ["date"] = transferDate, ["ledgerType"] = "B2C", ["transactionType"] = isCustomer ? "RECEIPT" : "PAYMENT",
            ["customerId"] = party.CustomerId, ["vendorId"] = party.VendorId, ["reference"] = targetJournalNumber,
            ["debit"] = isCustomer ? Js.Dec(amount) : 0m, ["credit"] = isCustomer ? 0m : Js.Dec(amount), ["paymentMethod"] = method,
            ["notes"] = description, ["accountId"] = targetAccount.Str("id"), ["paymentId"] = paymentId, ["createdById"] = userId,
            ["mode"] = targetMode, ["createdAt"] = createdAt
        });
    }

    // ---------- bank accounts (settings > banks) ----------

    private static string? Trim(object? v) => v is string s && s.Trim().Length > 0 ? s.Trim() : null;
    private static string? Collapse(object? v) => v is string s && Whitespace().Replace(s.Trim(), " ") is { Length: > 0 } c ? c : null;

    /// <summary>normalizeBankInput(body)</summary>
    public static Dictionary<string, object?> NormalizeBankInput(IDictionary<string, object?> body)
    {
        object? Get(string k) => body.TryGetValue(k, out var v) ? v : null;
        var name = Get("name") is string n ? Whitespace().Replace(n.Trim(), " ") : "";
        if (name.Length == 0)
            throw new TransferValidationError("Bank name is required");
        var isActiveRaw = Get("isActive");
        var isActive = isActiveRaw is null || isActiveRaw switch { bool b => b, string s => s.Length > 0, double d => d != 0 && !double.IsNaN(d), _ => true };
        string? iban = null;
        if (Collapse(Get("bankIban")) is { } ibanText)
        {
            var compact = Whitespace().Replace(ibanText, "").ToUpperInvariant();
            if (!IbanPattern().IsMatch(compact))
                throw new TransferValidationError("IBAN format is invalid");
            iban = string.Join(' ', Enumerable.Range(0, (compact.Length + 3) / 4).Select(i => compact.Substring(i * 4, Math.Min(4, compact.Length - i * 4))));
        }
        string? swift = null;
        if (Collapse(Get("bankSwiftCode")) is { } swiftText)
        {
            swift = Whitespace().Replace(swiftText, "").ToUpperInvariant();
            if (!SwiftPattern().IsMatch(swift))
                throw new TransferValidationError("SWIFT code must be 8 or 11 characters");
        }
        return new Dictionary<string, object?>
        {
            ["name"] = name, ["description"] = Trim(Get("description")), ["bankAccountTitle"] = Collapse(Get("bankAccountTitle")),
            ["bankAccountNumber"] = Collapse(Get("bankAccountNumber")), ["bankIban"] = iban, ["bankSwiftCode"] = swift,
            ["bankPhoneNumber"] = Collapse(Get("bankPhoneNumber")), ["bankBranchCode"] = Collapse(Get("bankBranchCode")),
            ["bankBranchAddress"] = Trim(Get("bankBranchAddress")), ["isActive"] = isActive
        };
    }

    private static async Task EnsureUniqueBankNameAsync(Db db, string name, string? excludeId = null)
    {
        if (await db.FirstAsync(
                $"""SELECT id FROM "ChartOfAccounts" WHERE "accountSubType" = 'BANK' {(excludeId is not null ? "AND id <> @excludeId" : "")} AND lower(name) = lower(@name) LIMIT 1""",
                new { name, excludeId = excludeId ?? "" }) is not null)
            throw new TransferValidationError("A bank with this name already exists");
    }

    private static async Task EnsureAnotherActiveBankAsync(Db db)
    {
        var count = await db.ScalarAsync<long>("""SELECT count(*) FROM "ChartOfAccounts" WHERE "accountSubType" = 'BANK' AND "isActive" = TRUE""");
        if (count <= 1)
            throw new TransferValidationError("At least one active bank account must remain available");
    }

    private static async Task<string> NextBankCodeAsync(Db db)
    {
        var max = 1019d;
        foreach (var r in await db.QueryAsync("""SELECT code FROM "ChartOfAccounts" WHERE "accountSubType" = 'BANK'"""))
        {
            var n = Js.ParseInt(r.Str("code"));
            if (!Js.IsFinite(n) || n < 1020 || n > 1099)
                continue;
            max = Math.Max(max, n);
        }
        var next = Math.Max(max + 1, 1020);
        if (next > 1099)
            throw new TransferValidationError("No bank account codes are available in the current chart structure");
        return Js.Str(next);
    }

    /// <summary>getBankUsage(tx, accountId)</summary>
    public static async Task<(bool HasHistory, long ReferenceCount)> BankUsageAsync(Db db, string accountId)
    {
        var count = await db.ScalarAsync<long>(
            """
            SELECT (SELECT count(*) FROM "Payment" WHERE "accountId" = @accountId) + (SELECT count(*) FROM "LedgerEntry" WHERE "accountId" = @accountId)
                 + (SELECT count(*) FROM "JournalLine" WHERE "accountId" = @accountId) + (SELECT count(*) FROM "GeneralLedgerEntry" WHERE "accountId" = @accountId)
            """, new { accountId });
        return (count > 0, count);
    }

    public static async Task<Row> CreateBankAsync(Db db, Dictionary<string, object?> input)
    {
        await EnsureUniqueBankNameAsync(db, (string)input["name"]!);
        var code = await NextBankCodeAsync(db);
        var parent = await db.ScalarAsync<string>("""SELECT id FROM "ChartOfAccounts" WHERE code = '1000' LIMIT 1""");
        var data = new Dictionary<string, object?>(input)
        {
            ["code"] = code, ["accountType"] = "ASSET", ["accountSubType"] = "BANK", ["parentId"] = parent, ["isControl"] = false
        };
        return await db.InsertAsync("ChartOfAccounts", data);
    }

    public static async Task<Row> UpdateBankAsync(Db db, string id, Dictionary<string, object?> input)
    {
        var bank = await db.FirstAsync("""SELECT * FROM "ChartOfAccounts" WHERE id = @id AND "accountSubType" = 'BANK' LIMIT 1""", new { id })
                   ?? throw new TransferValidationError("Bank account not found");
        await EnsureUniqueBankNameAsync(db, (string)input["name"]!, bank.Str("id"));
        if (bank.Bool("isActive") && input["isActive"] is false)
            await EnsureAnotherActiveBankAsync(db);
        return (await db.UpdateByIdAsync("ChartOfAccounts", bank.Str("id"), input))!;
    }

    public static async Task<Row> DeleteBankAsync(Db db, string id)
    {
        var bank = await db.FirstAsync("""SELECT * FROM "ChartOfAccounts" WHERE id = @id AND "accountSubType" = 'BANK' LIMIT 1""", new { id })
                   ?? throw new TransferValidationError("Bank account not found");
        if ((await BankUsageAsync(db, bank.Str("id"))).HasHistory)
            throw new TransferValidationError("Banks with accounting history cannot be permanently removed. Deactivate this bank instead.");
        if (bank.Bool("isActive"))
            await EnsureAnotherActiveBankAsync(db);
        await db.ExecAsync("""DELETE FROM "ChartOfAccounts" WHERE id = @id""", new { id = bank.Str("id") });
        return bank;
    }

    // ---------- transfers ----------

    /// <summary>getActiveCashBankAccount(tx, id, allowInactiveId)</summary>
    public static async Task<Row> CashBankAccountAsync(Db db, string id, string? allowInactiveId = null)
    {
        var allow = allowInactiveId is not null && id == allowInactiveId;
        return await db.FirstAsync(
                   $"""SELECT * FROM "ChartOfAccounts" WHERE id = @id AND "accountSubType" IN ('CASH', 'BANK') AND ("isActive" = TRUE {(allow ? "OR id = @allow" : "")}) LIMIT 1""",
                   new { id, allow = allowInactiveId ?? "" })
               ?? throw new TransferValidationError("Selected account must be an active cash or bank account");
    }

    /// <summary>ensureInterModeAccounts(tx)</summary>
    public static async Task<(Row Receivable, Row Payable)> InterModeAccountsAsync(Db db)
    {
        var assets = await db.ScalarAsync<string>("""SELECT id FROM "ChartOfAccounts" WHERE code = '1000' LIMIT 1""");
        var liabilities = await db.ScalarAsync<string>("""SELECT id FROM "ChartOfAccounts" WHERE code = '2000' LIMIT 1""");
        if (assets is null || liabilities is null)
            throw new TransferValidationError("Required chart of accounts control accounts are missing");
        var receivable = await db.FirstAsync("""SELECT * FROM "ChartOfAccounts" WHERE code = @code""", new { code = InterModeReceivableCode });
        var payable = await db.FirstAsync("""SELECT * FROM "ChartOfAccounts" WHERE code = @code""", new { code = InterModePayableCode });
        if (receivable is not null && (receivable.Str("accountType") != "ASSET" || receivable.Str("accountSubType") != "CURRENT_ASSET"))
            throw new TransferValidationError($"Account code {InterModeReceivableCode} is already in use and is not a Current Asset account. Resolve this chart-of-accounts conflict before using mode transfers.");
        if (payable is not null && (payable.Str("accountType") != "LIABILITY" || payable.Str("accountSubType") != "CURRENT_LIABILITY"))
            throw new TransferValidationError($"Account code {InterModePayableCode} is already in use and is not a Current Liability account. Resolve this chart-of-accounts conflict before using mode transfers.");
        receivable = receivable is not null
            ? receivable.Bool("isActive") ? receivable : (await db.UpdateByIdAsync("ChartOfAccounts", receivable.Str("id"), new Dictionary<string, object?> { ["isActive"] = true }))!
            : await db.InsertAsync("ChartOfAccounts", new Dictionary<string, object?>
            {
                ["code"] = InterModeReceivableCode, ["name"] = "Inter-Mode Receivable", ["accountType"] = "ASSET", ["accountSubType"] = "CURRENT_ASSET",
                ["parentId"] = assets, ["isControl"] = false, ["isActive"] = true
            });
        payable = payable is not null
            ? payable.Bool("isActive") ? payable : (await db.UpdateByIdAsync("ChartOfAccounts", payable.Str("id"), new Dictionary<string, object?> { ["isActive"] = true }))!
            : await db.InsertAsync("ChartOfAccounts", new Dictionary<string, object?>
            {
                ["code"] = InterModePayableCode, ["name"] = "Inter-Mode Payable", ["accountType"] = "LIABILITY", ["accountSubType"] = "CURRENT_LIABILITY",
                ["parentId"] = liabilities, ["isControl"] = false, ["isActive"] = true
            });
        return (receivable, payable);
    }

    private static async Task<Row> SimpleJournalAsync(Db db, string journalNumber, DateTime date, string description, double amount,
        string debitAccount, string creditAccount, string userId, string mode)
    {
        var amountDec = Js.Dec(amount);
        var journal = await CashBankService.CreateJournalAsync(db, new Dictionary<string, object?>
        {
            ["journalNumber"] = journalNumber, ["journalType"] = "GENERAL", ["status"] = "APPROVED", ["date"] = date,
            ["description"] = description, ["totalDebit"] = amountDec, ["totalCredit"] = amountDec, ["createdById"] = userId,
            ["approvedById"] = userId, ["approvedAt"] = Dates.UtcNow, ["mode"] = mode
        },
        [
            new() { ["accountId"] = debitAccount, ["lineNumber"] = 1, ["description"] = description, ["debit"] = amountDec, ["credit"] = 0m },
            new() { ["accountId"] = creditAccount, ["lineNumber"] = 2, ["description"] = description, ["debit"] = 0m, ["credit"] = amountDec }
        ]);
        foreach (var (account, debit, credit) in new[] { (debitAccount, amountDec, 0m), (creditAccount, 0m, amountDec) })
        {
            await db.InsertAsync("GeneralLedgerEntry", new Dictionary<string, object?>
            {
                ["accountId"] = account, ["date"] = date, ["journalId"] = journal.Str("id"), ["reference"] = journalNumber,
                ["description"] = description, ["debit"] = debit, ["credit"] = credit, ["balance"] = 0m, ["mode"] = mode
            });
        }
        await GlBalance.RebuildAsync(db, [creditAccount, debitAccount], mode);
        return journal;
    }

    /// <summary>createCashBankTransfer(tx, { amount, fromAccountId, toAccountId, date, notes, mode, userId })</summary>
    public static async Task<(Row Journal, Row From, Row To)> CreateCashBankTransferAsync(Db db, object? amountValue, string? fromAccountId,
        string? toAccountId, object? date, string? notes, string mode, string userId)
    {
        var amount = Js.Number(amountValue);
        if (!Js.IsFinite(amount) || amount <= 0)
            throw new TransferValidationError("Transfer amount must be greater than zero");
        if (string.IsNullOrEmpty(fromAccountId) || string.IsNullOrEmpty(toAccountId))
            throw new TransferValidationError("Both source and destination accounts are required");
        if (fromAccountId == toAccountId)
            throw new TransferValidationError("Source and destination accounts must be different");
        var from = await CashBankAccountAsync(db, fromAccountId);
        var to = await CashBankAccountAsync(db, toAccountId);
        var day = Dates.ParseLocalDate(date);
        var journalNumber = await Numbers.GenerateAsync(db, $"JV-CBT-{Dates.CurrentYear}", "JournalEntry", "journalNumber");
        var description = string.IsNullOrEmpty(notes) ? $"Transfer from {from.Str("name")} to {to.Str("name")}" : notes;
        var journal = await SimpleJournalAsync(db, journalNumber, day, description, amount, to.Str("id"), from.Str("id"), userId, mode);
        return (journal, from, to);
    }

    /// <summary>createOwnerWithdrawal(tx, { amount, accountId, date, notes, mode, userId })</summary>
    public static async Task<(Row Journal, Row Account, Row OwnerCapital)> CreateOwnerWithdrawalAsync(Db db, object? amountValue, string? accountId,
        object? date, string? notes, string mode, string userId)
    {
        var amount = Js.Number(amountValue);
        if (!Js.IsFinite(amount) || amount <= 0)
            throw new TransferValidationError("Withdrawal amount must be greater than zero");
        if (string.IsNullOrEmpty(accountId))
            throw new TransferValidationError("Withdrawal account is required");
        var account = await CashBankAccountAsync(db, accountId);
        var capital = await InventoryService.AccountByCodeAsync(db, PartyOpeningBalance.OwnerCapitalCode)
                      ?? throw new TransferValidationError("Owner Capital account could not be found");
        var day = Dates.ParseLocalDate(date);
        var journalNumber = await Numbers.GenerateAsync(db, $"JV-OWN-{Dates.CurrentYear}", "JournalEntry", "journalNumber");
        var journal = await SimpleJournalAsync(db, journalNumber, day, notes ?? "", amount, capital.Str("id"), account.Str("id"), userId, mode);
        return (journal, account, capital);
    }

    public sealed class ModeTransferResult
    {
        public required string Id { get; init; }
        public required string TransferNumber { get; init; }
        public required Row FromJournal { get; init; }
        public required Row ToJournal { get; init; }
        public required Row FromAccount { get; init; }
        public required Row ToAccount { get; init; }
        public required Row InterModeReceivableAccount { get; init; }
        public required Row InterModePayableAccount { get; init; }
        public TargetParty? TargetParty { get; init; }
    }

    /// <summary>createModeTransfer(tx, input)</summary>
    public static async Task<ModeTransferResult> CreateModeTransferAsync(Db db, object? amountValue, string? fromMode, string? toMode,
        string? fromAccountId, string? toAccountId, TargetPartyRef? targetParty, object? date, object? notes, string userId)
    {
        var amount = Js.Number(amountValue);
        if (!Js.IsFinite(amount) || amount <= 0)
            throw new TransferValidationError("Transfer amount must be greater than zero");
        if (string.IsNullOrEmpty(fromMode) || string.IsNullOrEmpty(toMode))
            throw new TransferValidationError("Both sender and receiver modes are required");
        if (fromMode == toMode)
            throw new TransferValidationError("Sender and receiver modes must be different");
        if (string.IsNullOrEmpty(fromAccountId) || string.IsNullOrEmpty(toAccountId))
            throw new TransferValidationError("Both sender and receiver accounts are required");
        var from = await CashBankAccountAsync(db, fromAccountId);
        var to = await CashBankAccountAsync(db, toAccountId);
        var (receivable, payable) = await InterModeAccountsAsync(db);
        var party = await ResolveTargetPartyAsync(db, targetParty, toMode);
        var control = await ControlAccountAsync(db, party);
        var lines = TargetLines(amount, to.Str("id"), payable.Str("id"), party, control?.StrN("id"));
        var totals = Totals(lines);
        var day = Dates.ParseLocalDate(date);
        var year = Dates.CurrentYear;
        var transferNumber = await Numbers.GenerateAsync(db, $"MTR-{year}", "ModeTransfer", "transferNumber", useTransactionClient: true);
        var (normalizedNotes, outgoing, incoming) = Descriptions(fromMode, toMode, from.Str("name"), to.Str("name"), notes);
        var outNumber = await Numbers.GenerateAsync(db, $"JV-MTR-OUT-{year}", "JournalEntry", "journalNumber", useTransactionClient: true);
        var inNumber = await Numbers.GenerateAsync(db, $"JV-MTR-IN-{year}", "JournalEntry", "journalNumber", useTransactionClient: true);
        var amountDec = Js.Dec(amount);
        var outJournal = await CashBankService.CreateJournalAsync(db, new Dictionary<string, object?>
        {
            ["journalNumber"] = outNumber, ["journalType"] = "GENERAL", ["status"] = "APPROVED", ["date"] = day, ["reference"] = transferNumber,
            ["description"] = outgoing, ["totalDebit"] = amountDec, ["totalCredit"] = amountDec, ["createdById"] = userId,
            ["approvedById"] = userId, ["approvedAt"] = Dates.UtcNow, ["mode"] = fromMode
        },
        [
            new() { ["accountId"] = receivable.Str("id"), ["lineNumber"] = 1, ["description"] = outgoing, ["debit"] = amountDec, ["credit"] = 0m },
            new() { ["accountId"] = from.Str("id"), ["lineNumber"] = 2, ["description"] = outgoing, ["debit"] = 0m, ["credit"] = amountDec }
        ]);
        var inJournal = await CashBankService.CreateJournalAsync(db, new Dictionary<string, object?>
        {
            ["journalNumber"] = inNumber, ["journalType"] = "GENERAL", ["status"] = "APPROVED", ["date"] = day, ["reference"] = transferNumber,
            ["description"] = incoming, ["totalDebit"] = Js.Dec(totals.Debit), ["totalCredit"] = Js.Dec(totals.Credit), ["createdById"] = userId,
            ["approvedById"] = userId, ["approvedAt"] = Dates.UtcNow, ["mode"] = toMode
        }, lines.Select((l, i) => new Dictionary<string, object?>
        {
            ["accountId"] = l.AccountId, ["lineNumber"] = i + 1, ["description"] = incoming, ["debit"] = Js.Dec(l.Debit), ["credit"] = Js.Dec(l.Credit),
            ["customerId"] = l.CustomerId, ["vendorId"] = l.VendorId
        }).ToList());
        var glRows = new List<Dictionary<string, object?>>
        {
            new() { ["accountId"] = receivable.Str("id"), ["date"] = day, ["journalId"] = outJournal.Str("id"), ["reference"] = transferNumber, ["description"] = outgoing, ["debit"] = amountDec, ["credit"] = 0m, ["balance"] = 0m, ["mode"] = fromMode },
            new() { ["accountId"] = from.Str("id"), ["date"] = day, ["journalId"] = outJournal.Str("id"), ["reference"] = transferNumber, ["description"] = outgoing, ["debit"] = 0m, ["credit"] = amountDec, ["balance"] = 0m, ["mode"] = fromMode }
        };
        glRows.AddRange(lines.Select(l => new Dictionary<string, object?>
        {
            ["accountId"] = l.AccountId, ["date"] = day, ["journalId"] = inJournal.Str("id"), ["reference"] = transferNumber, ["description"] = incoming,
            ["debit"] = Js.Dec(l.Debit), ["credit"] = Js.Dec(l.Credit), ["balance"] = 0m, ["mode"] = toMode, ["customerId"] = l.CustomerId, ["vendorId"] = l.VendorId
        }));
        await db.InsertManyAsync("GeneralLedgerEntry", glRows);
        var transfer = await db.InsertAsync("ModeTransfer", new Dictionary<string, object?>
        {
            ["transferNumber"] = transferNumber, ["transferDate"] = day, ["amount"] = amountDec, ["notes"] = normalizedNotes,
            ["fromMode"] = fromMode, ["toMode"] = toMode, ["fromAccountId"] = from.Str("id"), ["toAccountId"] = to.Str("id"),
            ["fromJournalId"] = outJournal.Str("id"), ["toJournalId"] = inJournal.Str("id"), ["createdById"] = userId
        });
        await SyncTargetSettlementAsync(db, inJournal.Str("id"), inJournal.Str("journalNumber"), toMode, null, day, amount, to, party, userId,
            incoming, inJournal.Date("createdAt"));
        await GlBalance.RebuildAsync(db, [receivable.Str("id"), from.Str("id")], fromMode);
        await GlBalance.RebuildAsync(db, lines.Select(l => l.AccountId).Distinct(), toMode);
        return new ModeTransferResult
        {
            Id = transfer.Str("id"), TransferNumber = transfer.Str("transferNumber"), FromJournal = outJournal, ToJournal = inJournal,
            FromAccount = from, ToAccount = to, InterModeReceivableAccount = receivable, InterModePayableAccount = payable, TargetParty = party
        };
    }

    [GeneratedRegex("\\s+")] private static partial Regex Whitespace();
    [GeneratedRegex("^[A-Z]{2}[0-9A-Z]{13,32}$")] private static partial Regex IbanPattern();
    [GeneratedRegex("^[A-Z0-9]{8}(?:[A-Z0-9]{3})?$")] private static partial Regex SwiftPattern();
}
