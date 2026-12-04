using Poultry.Domain;
using Poultry.Infrastructure.Database;

namespace Poultry.Infrastructure.Erp;

/// <summary>lib/accounting/party-opening-balance.ts</summary>
public static class PartyOpeningBalance
{
    public const string ReferencePrefix = "PARTY-OPENING";
    public const string OwnerCapitalCode = "3100";

    public sealed record Result(double? OpeningBalance, string? OpeningBalanceDate, string? JournalId);

    private static DateTime CreatedAtFor(object? effectiveDate) => Dates.ParseLocalDate(effectiveDate).AddMilliseconds(-43_200_000);

    /// <summary>getVendorOpeningBalance(entry): debit - credit</summary>
    public static double? VendorValue(Row? entry) => entry is null ? null : entry.Num("debit") - entry.Num("credit");

    /// <summary>getCustomerOpeningBalance(entry): credit - debit</summary>
    public static double? CustomerValue(Row? entry) => entry is null ? null : entry.Num("credit") - entry.Num("debit");

    private static async Task<DateTime?> UpsertLedgerAsync(Db db, string entityField, string entityId, double amount,
        object? effectiveDate, string userId, string mode, double debit, double credit)
    {
        var entries = await db.QueryAsync(
            $"""SELECT * FROM "LedgerEntry" WHERE "{entityField}" = @entityId AND "transactionType" = 'OPENING_BALANCE' AND "isArchived" = FALSE ORDER BY date DESC, "createdAt" DESC""",
            new { entityId });
        var current = entries.FirstOrDefault();
        var stale = entries.Skip(1).Select(e => e.Str("id")).ToArray();
        if (stale.Length > 0)
            await db.ExecAsync("""DELETE FROM "LedgerEntry" WHERE id = ANY(@stale)""", new { stale });
        if (amount == 0)
        {
            if (current is not null)
                await db.ExecAsync("""DELETE FROM "LedgerEntry" WHERE id = @id""", new { id = current.Str("id") });
            return null;
        }
        var date = Dates.ParseLocalDate(effectiveDate);
        var createdAt = CreatedAtFor(effectiveDate);
        if (current is not null)
        {
            await db.UpdateByIdAsync("LedgerEntry", current.Str("id"), new Dictionary<string, object?>
            {
                ["date"] = date, ["debit"] = Js.Dec(debit), ["credit"] = Js.Dec(credit), ["createdAt"] = createdAt, ["mode"] = mode,
                ["createdById"] = userId, ["reference"] = "Opening Balance", ["notes"] = "Opening balance carried forward"
            });
        }
        else
        {
            await db.InsertAsync("LedgerEntry", new Dictionary<string, object?>
            {
                ["date"] = date, ["ledgerType"] = "B2C", ["transactionType"] = "OPENING_BALANCE", [entityField] = entityId,
                ["reference"] = "Opening Balance", ["debit"] = Js.Dec(debit), ["credit"] = Js.Dec(credit), ["createdAt"] = createdAt,
                ["createdById"] = userId, ["notes"] = "Opening balance carried forward", ["mode"] = mode
            });
        }
        return date;
    }

    private static async Task DeleteJournalsAsync(Db db, string[] journalIds, string mode)
    {
        if (journalIds.Length == 0)
            return;
        var accounts = (await db.QueryAsync("""SELECT "accountId" FROM "JournalLine" WHERE "journalId" = ANY(@journalIds)""", new { journalIds }))
            .Select(r => r.StrN("accountId")).Where(a => !string.IsNullOrEmpty(a)).Distinct().ToList();
        await db.ExecAsync("""DELETE FROM "GeneralLedgerEntry" WHERE "journalId" = ANY(@journalIds)""", new { journalIds });
        await db.ExecAsync("""DELETE FROM "JournalLine" WHERE "journalId" = ANY(@journalIds)""", new { journalIds });
        await db.ExecAsync("""DELETE FROM "JournalEntry" WHERE id = ANY(@journalIds)""", new { journalIds });
        if (accounts.Count > 0)
            await GlBalance.RebuildAsync(db, accounts, mode);
    }

    private static async Task<string?> UpsertJournalAsync(Db db, string entityType, string entityId, double amount,
        object? effectiveDate, string userId, string mode)
    {
        var date = Dates.ParseLocalDate(effectiveDate);
        var createdAt = CreatedAtFor(effectiveDate);
        var reference = $"{ReferencePrefix}:{entityType}:{entityId}";
        var journals = await db.QueryAsync(
            """SELECT * FROM "JournalEntry" WHERE reference = @reference AND mode = @mode AND "isArchived" = FALSE ORDER BY date DESC, "createdAt" DESC""",
            new { reference, mode });
        var current = journals.FirstOrDefault();
        await DeleteJournalsAsync(db, journals.Skip(1).Select(j => j.Str("id")).ToArray(), mode);
        if (amount == 0)
        {
            if (current is not null)
                await DeleteJournalsAsync(db, [current.Str("id")], mode);
            return null;
        }

        var ownerCapital = await InventoryService.AccountByCodeAsync(db, OwnerCapitalCode);
        var receivable = await InventoryService.AccountByCodeAsync(db, "1100");
        var payable = await InventoryService.AccountByCodeAsync(db, "2100");
        if (ownerCapital is null || receivable is null || payable is null)
            throw new Exception("Required party opening balance accounts (1100, 2100, 3100) are not configured");

        var absolute = Math.Abs(amount);
        var positive = amount > 0;
        string debitAccount, creditAccount;
        if (entityType == "customer")
            (debitAccount, creditAccount) = positive ? (receivable.Str("id"), ownerCapital.Str("id")) : (ownerCapital.Str("id"), receivable.Str("id"));
        else
            (debitAccount, creditAccount) = positive ? (ownerCapital.Str("id"), payable.Str("id")) : (payable.Str("id"), ownerCapital.Str("id"));

        var currentLineAccounts = current is null
            ? new List<string?>()
            : (await db.QueryAsync("""SELECT "accountId" FROM "JournalLine" WHERE "journalId" = @id AND "isArchived" = FALSE""", new { id = current.Str("id") }))
                .Select(r => r.StrN("accountId")).ToList();
        var journalNumber = current?.Str("journalNumber") ?? await Numbers.GenerateAsync(db, $"JV-POB-{Dates.CurrentYear}", "JournalEntry", "journalNumber");
        var description = entityType == "customer" ? "Customer opening balance" : "Vendor opening balance";
        var customerId = entityType == "customer" ? entityId : null;
        var vendorId = entityType == "customer" ? null : entityId;
        var affected = new List<string?> { debitAccount, creditAccount };
        affected.AddRange(currentLineAccounts);
        var amountDec = Js.Dec(absolute);

        Row journal;
        if (current is not null)
        {
            journal = (await db.UpdateByIdAsync("JournalEntry", current.Str("id"), new Dictionary<string, object?>
            {
                ["journalType"] = "GENERAL", ["status"] = "POSTED", ["date"] = date, ["reference"] = reference, ["description"] = description,
                ["totalDebit"] = amountDec, ["totalCredit"] = amountDec, ["createdById"] = userId, ["approvedById"] = userId,
                ["approvedAt"] = current.DateN("approvedAt") ?? Dates.UtcNow, ["postedById"] = userId,
                ["postedAt"] = current.DateN("postedAt") ?? Dates.UtcNow, ["mode"] = mode, ["createdAt"] = createdAt
            }))!;
            await db.ExecAsync("""DELETE FROM "JournalLine" WHERE "journalId" = @id""", new { id = current.Str("id") });
            await db.ExecAsync("""DELETE FROM "GeneralLedgerEntry" WHERE "journalId" = @id""", new { id = current.Str("id") });
            journal = current;
        }
        else
        {
            journal = await db.InsertAsync("JournalEntry", new Dictionary<string, object?>
            {
                ["journalNumber"] = journalNumber, ["journalType"] = "GENERAL", ["status"] = "POSTED", ["date"] = date,
                ["reference"] = reference, ["description"] = description, ["totalDebit"] = amountDec, ["totalCredit"] = amountDec,
                ["createdById"] = userId, ["approvedById"] = userId, ["approvedAt"] = Dates.UtcNow, ["postedById"] = userId,
                ["postedAt"] = Dates.UtcNow, ["mode"] = mode, ["createdAt"] = createdAt
            });
        }
        var journalId = journal.Str("id");
        foreach (var (account, line, debit, credit) in new[] { (debitAccount, 1, amountDec, 0m), (creditAccount, 2, 0m, amountDec) })
        {
            await db.InsertAsync("JournalLine", new Dictionary<string, object?>
            {
                ["journalId"] = journalId, ["accountId"] = account, ["lineNumber"] = line, ["description"] = description,
                ["debit"] = debit, ["credit"] = credit, ["customerId"] = customerId, ["vendorId"] = vendorId
            });
        }
        foreach (var (account, debit, credit) in new[] { (debitAccount, amountDec, 0m), (creditAccount, 0m, amountDec) })
        {
            await db.InsertAsync("GeneralLedgerEntry", new Dictionary<string, object?>
            {
                ["accountId"] = account, ["date"] = date, ["journalId"] = journalId, ["reference"] = journalNumber,
                ["description"] = description, ["debit"] = debit, ["credit"] = credit, ["balance"] = 0m,
                ["customerId"] = customerId, ["vendorId"] = vendorId, ["mode"] = mode, ["createdAt"] = createdAt
            });
        }
        await GlBalance.RebuildAsync(db, affected, mode);
        return journalId;
    }

    /// <summary>setVendorOpeningBalance(tx, { vendorId, amount, effectiveDate, userId, mode })</summary>
    public static async Task<Result> SetVendorAsync(Db db, string vendorId, double amount, object? effectiveDate, string userId, string mode)
    {
        var absolute = Math.Abs(amount);
        var positive = amount > 0;
        var date = await UpsertLedgerAsync(db, "vendorId", vendorId, amount, effectiveDate, userId, mode, positive ? absolute : 0, positive ? 0 : absolute);
        var journalId = await UpsertJournalAsync(db, "vendor", vendorId, amount, effectiveDate, userId, mode);
        return new Result(amount == 0 ? null : amount, date is null ? null : Dates.Iso(date.Value), journalId);
    }

    /// <summary>setCustomerOpeningBalance(tx, { customerId, amount, effectiveDate, userId, mode })</summary>
    public static async Task<Result> SetCustomerAsync(Db db, string customerId, double amount, object? effectiveDate, string userId, string mode)
    {
        var absolute = Math.Abs(amount);
        var positive = amount > 0;
        var date = await UpsertLedgerAsync(db, "customerId", customerId, amount, effectiveDate, userId, mode, positive ? 0 : absolute, positive ? absolute : 0);
        var journalId = await UpsertJournalAsync(db, "customer", customerId, amount, effectiveDate, userId, mode);
        return new Result(amount == 0 ? null : amount, date is null ? null : Dates.Iso(date.Value), journalId);
    }
}

/// <summary>Errors from lib/accounting/account-opening-balance.ts (AccountOpeningBalanceError).</summary>
public sealed class AccountOpeningBalanceError(string message) : Exception(message);

/// <summary>lib/accounting/account-opening-balance.ts</summary>
public static class AccountOpeningBalance
{
    private static DateTime CreatedAtFor(object? date) => Dates.ParseLocalDate(date).AddMilliseconds(-43_200_000);

    private static (double Abs, string Debit, string Credit) Sides(Row account, string offsetId, double amount)
    {
        var abs = Math.Abs(amount);
        var positive = amount >= 0;
        var debitNormal = account.Str("accountType") is "ASSET" or "EXPENSE";
        return debitNormal
            ? (abs, positive ? account.Str("id") : offsetId, positive ? offsetId : account.Str("id"))
            : (abs, positive ? offsetId : account.Str("id"), positive ? account.Str("id") : offsetId);
    }

    /// <summary>Signed amount of an opening-balance journal line relative to the account's normal side.</summary>
    public static double LineAmount(Row line)
    {
        var debit = line.Num("debit");
        var credit = line.Num("credit");
        var type = ((Row)line["account"]!).Str("accountType");
        if (type is "ASSET" or "EXPENSE")
            return debit > 0 ? debit : -credit;
        return credit > 0 ? credit : -debit;
    }

    public static async Task<List<Row>> JournalLinesAsync(Db db, string journalId)
    {
        var lines = await db.QueryAsync(
            """
            SELECT l.*, a.id AS "a_id", a.code AS "a_code", a.name AS "a_name", a."accountType"::text AS "a_accountType",
                   a."accountSubType"::text AS "a_accountSubType", a."isActive" AS "a_isActive"
            FROM "JournalLine" l JOIN "ChartOfAccounts" a ON a.id = l."accountId"
            WHERE l."journalId" = @journalId AND l."isArchived" = FALSE ORDER BY l."lineNumber" ASC
            """, new { journalId });
        return lines.Select(l =>
        {
            var account = new Row
            {
                ["id"] = l["a_id"], ["code"] = l["a_code"], ["name"] = l["a_name"], ["accountType"] = l["a_accountType"],
                ["accountSubType"] = l["a_accountSubType"], ["isActive"] = l["a_isActive"]
            };
            var row = l.Without("a_id", "a_code", "a_name", "a_accountType", "a_accountSubType", "a_isActive");
            row["account"] = account;
            return row;
        }).ToList();
    }

    public sealed record Existing(Row Journal, Row Account, double Amount, string Notes);

    /// <summary>getAccountOpeningBalance(tx, journalId, mode)</summary>
    public static async Task<Existing?> GetAsync(Db db, string journalId, string mode)
    {
        var journal = await db.FirstAsync(
            """SELECT * FROM "JournalEntry" WHERE id = @journalId AND mode = @mode AND "isArchived" = FALSE AND "journalNumber" LIKE 'JV-OPEN-%'""",
            new { journalId, mode });
        if (journal is null)
            return null;
        var lines = await JournalLinesAsync(db, journalId);
        journal["lines"] = lines;
        var line = lines.FirstOrDefault(l => ((Row)l["account"]!).Str("accountSubType") is "CASH" or "BANK")
                   ?? lines.FirstOrDefault(l => ((Row)l["account"]!).Str("code") != PartyOpeningBalance.OwnerCapitalCode)
                   ?? throw new AccountOpeningBalanceError("Opening balance account line could not be determined");
        return new Existing(journal, (Row)line["account"]!, LineAmount(line), journal.StrN("description") ?? "");
    }

    private static async Task<(Row Account, Row Offset)> AccountsAsync(Db db, string accountId)
    {
        var account = await db.FirstAsync("""SELECT id, code, name, "accountType"::text AS "accountType" FROM "ChartOfAccounts" WHERE id = @accountId""", new { accountId })
                      ?? throw new AccountOpeningBalanceError("Account not found");
        var offset = await db.FirstAsync("""SELECT id, code, name FROM "ChartOfAccounts" WHERE code = '3100' AND "isActive" = TRUE LIMIT 1""")
                     ?? throw new AccountOpeningBalanceError("Owner Capital account (3100) not found for offset");
        return (account, offset);
    }

    private static async Task WriteLinesAsync(Db db, string journalId, string journalNumber, (double Abs, string Debit, string Credit) s,
        DateTime date, DateTime createdAt, string notes, string mode)
    {
        var amount = Js.Dec(s.Abs);
        await db.InsertAsync("JournalLine", new Dictionary<string, object?>
        {
            ["journalId"] = journalId, ["accountId"] = s.Debit, ["lineNumber"] = 1, ["description"] = notes,
            ["debit"] = amount, ["credit"] = 0m, ["createdAt"] = createdAt
        });
        await db.InsertAsync("JournalLine", new Dictionary<string, object?>
        {
            ["journalId"] = journalId, ["accountId"] = s.Credit, ["lineNumber"] = 2, ["description"] = notes,
            ["debit"] = 0m, ["credit"] = amount, ["createdAt"] = createdAt
        });
        foreach (var (account, debit, credit) in new[] { (s.Debit, amount, 0m), (s.Credit, 0m, amount) })
        {
            await db.InsertAsync("GeneralLedgerEntry", new Dictionary<string, object?>
            {
                ["accountId"] = account, ["date"] = date, ["journalId"] = journalId, ["reference"] = journalNumber,
                ["description"] = notes, ["debit"] = debit, ["credit"] = credit, ["balance"] = 0m, ["mode"] = mode, ["createdAt"] = createdAt
            });
        }
    }

    public sealed record Created(Row Journal, Row Account, Row OffsetAccount, double Amount, string Notes);

    /// <summary>createAccountOpeningBalance(tx, { accountId, amount, date, notes, userId, mode })</summary>
    public static async Task<Created> CreateAsync(Db db, string accountId, double amount, object? date, object? notesValue, string userId, string mode)
    {
        if (!Js.IsFinite(amount))
            throw new AccountOpeningBalanceError("Opening balance amount must be a valid number");
        var (account, offset) = await AccountsAsync(db, accountId);
        var day = Dates.ParseLocalDate(date);
        var createdAt = CreatedAtFor(date);
        var notes = notesValue is string n ? n.Trim() : "";
        var journalNumber = await Numbers.JournalAsync(db, "OPEN");
        var sides = Sides(account, offset.Str("id"), amount);
        var journal = await db.InsertAsync("JournalEntry", new Dictionary<string, object?>
        {
            ["journalNumber"] = journalNumber, ["journalType"] = "GENERAL", ["status"] = "POSTED", ["date"] = day,
            ["description"] = notes, ["totalDebit"] = Js.Dec(sides.Abs), ["totalCredit"] = Js.Dec(sides.Abs),
            ["createdById"] = userId, ["approvedById"] = userId, ["approvedAt"] = Dates.UtcNow, ["postedById"] = userId,
            ["postedAt"] = Dates.UtcNow, ["mode"] = mode, ["createdAt"] = createdAt
        });
        await WriteLinesAsync(db, journal.Str("id"), journalNumber, sides, day, createdAt, notes, mode);
        await GlBalance.RebuildAsync(db, [sides.Debit, sides.Credit], mode);
        journal["lines"] = await JournalLinesAsync(db, journal.Str("id"));
        return new Created(journal, account, offset, amount, notes);
    }

    /// <summary>updateAccountOpeningBalance(tx, { journalId, accountId, amount, date, notes, userId, mode })</summary>
    public static async Task<Dictionary<string, object?>> UpdateAsync(Db db, string journalId, string accountId, double amount,
        object? date, object? notesValue, string userId, string mode)
    {
        if (!Js.IsFinite(amount))
            throw new AccountOpeningBalanceError("Opening balance amount must be a valid number");
        var existing = await GetAsync(db, journalId, mode) ?? throw new AccountOpeningBalanceError("Opening balance record not found");
        var (account, offset) = await AccountsAsync(db, accountId);
        var day = Dates.ParseLocalDate(date);
        var createdAt = CreatedAtFor(date);
        var notes = notesValue is string n ? n.Trim() : "";
        var sides = Sides(account, offset.Str("id"), amount);
        var affected = ((List<Row>)existing.Journal["lines"]!).Select(l => l.StrN("accountId")).ToList();
        affected.Add(sides.Debit);
        affected.Add(sides.Credit);
        await db.UpdateByIdAsync("JournalEntry", existing.Journal.Str("id"), new Dictionary<string, object?>
        {
            ["date"] = day, ["description"] = notes, ["totalDebit"] = Js.Dec(sides.Abs), ["totalCredit"] = Js.Dec(sides.Abs),
            ["mode"] = mode, ["status"] = "POSTED", ["approvedById"] = userId,
            ["approvedAt"] = existing.Journal.DateN("approvedAt") ?? Dates.UtcNow, ["postedById"] = userId,
            ["postedAt"] = existing.Journal.DateN("postedAt") ?? Dates.UtcNow, ["createdAt"] = createdAt
        });
        await db.ExecAsync("""DELETE FROM "JournalLine" WHERE "journalId" = @id""", new { id = existing.Journal.Str("id") });
        await db.ExecAsync("""DELETE FROM "GeneralLedgerEntry" WHERE "journalId" = @id""", new { id = existing.Journal.Str("id") });
        await WriteLinesAsync(db, existing.Journal.Str("id"), existing.Journal.Str("journalNumber"), sides, day, createdAt, notes, mode);
        await GlBalance.RebuildAsync(db, affected, mode);
        return new Dictionary<string, object?>
        {
            ["journalId"] = existing.Journal.Str("id"),
            ["journalNumber"] = existing.Journal.Str("journalNumber"),
            ["previous"] = new Dictionary<string, object?>
            {
                ["accountId"] = existing.Account.Str("id"), ["amount"] = existing.Amount, ["notes"] = existing.Notes,
                ["date"] = existing.Journal.Date("date")
            },
            ["current"] = new Dictionary<string, object?> { ["accountId"] = account.Str("id"), ["amount"] = amount, ["notes"] = notes, ["date"] = day }
        };
    }
}
