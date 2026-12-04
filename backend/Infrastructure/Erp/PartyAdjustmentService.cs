using Poultry.Domain;
using Poultry.Infrastructure.Database;

namespace Poultry.Infrastructure.Erp;

/// <summary>PartyAdjustmentValidationError</summary>
public sealed class PartyAdjustmentError(string message) : Exception(message);

/// <summary>lib/accounting/party-adjustment-service.ts and party-adjustment-reference.ts</summary>
public static class PartyAdjustmentService
{
    public sealed class Input
    {
        public DateTime Date { get; init; }
        public double Amount { get; init; }
        public string SourcePartyType { get; init; } = "";
        public string SourcePartyId { get; init; } = "";
        public string TargetPartyType { get; init; } = "";
        public string TargetPartyId { get; init; } = "";
        public string Notes { get; init; } = "";
        public string Mode { get; init; } = "";
    }

    public static string Reference(string sourceType, string sourceId, string targetType, string targetId) =>
        string.Join(':', "PARTY-ADJUSTMENT", sourceType, sourceId, targetType, targetId);

    public static (string SourceType, string SourceId, string TargetType, string TargetId)? ParseReference(string? reference)
    {
        if (string.IsNullOrEmpty(reference))
            return null;
        var p = reference.Split(':');
        if (p.Length != 5 || p[0] != "PARTY-ADJUSTMENT" || p[1] is not ("VENDOR" or "CUSTOMER") || p[2].Length == 0
            || p[3] is not ("VENDOR" or "CUSTOMER") || p[4].Length == 0)
            return null;
        return (p[1], p[2], p[3], p[4]);
    }

    /// <summary>normalizePartyAdjustmentInput(body, { fallbackMode, allowZeroAmount })</summary>
    public static Input Normalize(IDictionary<string, object?> body, string fallbackMode, bool allowZeroAmount = false)
    {
        object? Get(string k) => body.TryGetValue(k, out var v) ? v : null;
        var amount = body.ContainsKey("amount") ? Js.Number(Get("amount")) : double.NaN;
        if (!Js.IsFinite(amount))
            throw new PartyAdjustmentError("Amount must be a valid number");
        if (amount < 0)
            throw new PartyAdjustmentError("Amount cannot be negative");
        if (!allowZeroAmount && amount == 0)
            throw new PartyAdjustmentError("Amount must be greater than zero");
        string Type(object? v, string label) => v is "VENDOR" or "CUSTOMER" ? (string)v : throw new PartyAdjustmentError(label + " is invalid");
        string Id(object? v, string label) => v is string s && s.Trim().Length > 0 ? s.Trim() : throw new PartyAdjustmentError(label + " is required");
        var sourceType = Type(Get("sourcePartyType"), "Source party type");
        var targetType = Type(Get("targetPartyType"), "Target party type");
        var sourceId = Id(Get("sourcePartyId"), "Source party");
        var targetId = Id(Get("targetPartyId"), "Target party");
        if (sourceType == targetType && sourceId == targetId)
            throw new PartyAdjustmentError("Source and target party must be different");
        var date = Dates.ParseRequiredDate(Get("date"), "Adjustment date", m => new InventoryValidationError(m));
        var modeValue = Get("mode");
        string mode;
        if (modeValue is null or "")
            mode = fallbackMode;
        else
            mode = BusinessModes.Parse(modeValue as string) ?? throw new PartyAdjustmentError("Mode is invalid");
        return new Input
        {
            Date = date, Amount = amount, SourcePartyType = sourceType, SourcePartyId = sourceId, TargetPartyType = targetType,
            TargetPartyId = targetId, Notes = Get("notes") is string n ? n.Trim() : "", Mode = mode
        };
    }

    private static string BalanceKind(string type, double balance) =>
        type == "VENDOR" ? (balance > 0.005 ? "payable" : "available") : (balance > 0.005 ? "receivable" : "available");

    private static async Task<double> PartyBalanceAsync(Db db, string type, string id, string mode, string? excludeReference)
    {
        var balance = await PartyBalance.GetAsync(db, id, type, mode, excludeReference);
        return (double)balance["balance"]!;
    }

    private static async Task<(string Id, string Type, string Label)> PartyAsync(Db db, string type, string id, string mode)
    {
        if (type == "VENDOR")
        {
            var v = await db.FirstAsync("""SELECT id, "personName", "companyName" FROM "Vendor" WHERE id = @id AND mode = @mode AND "isArchived" = FALSE LIMIT 1""", new { id, mode })
                    ?? throw new PartyAdjustmentError("Selected vendor is not available in the current mode");
            return (v.Str("id"), "VENDOR", v.StrN("companyName") is { Length: > 0 } c ? $"{v.Str("personName")} ({c})" : v.Str("personName"));
        }
        var cu = await db.FirstAsync("""SELECT id, name FROM "Customer" WHERE id = @id AND mode = @mode AND "isArchived" = FALSE LIMIT 1""", new { id, mode })
                 ?? throw new PartyAdjustmentError("Selected customer is not available in the current mode");
        return (cu.Str("id"), "CUSTOMER", cu.Str("name"));
    }

    private static async Task ValidateBalancesAsync(Db db, Input d, string? excludeReference)
    {
        if (d.Amount == 0)
            return;
        var source = await PartyBalanceAsync(db, d.SourcePartyType, d.SourcePartyId, d.Mode, excludeReference);
        if (source <= 0.005)
            throw new PartyAdjustmentError($"Selected source {d.SourcePartyType.ToLowerInvariant()} has no {BalanceKind(d.SourcePartyType, source)} balance available for adjustment");
        if (d.Amount > source + 0.01)
            throw new PartyAdjustmentError($"Adjustment exceeds the available {BalanceKind(d.SourcePartyType, source)} balance. Available: PKR {Js.ToFixed(source, 2)}");
        if (d.SourcePartyType != d.TargetPartyType)
        {
            var target = await PartyBalanceAsync(db, d.TargetPartyType, d.TargetPartyId, d.Mode, excludeReference);
            if (target <= 0.005)
                throw new PartyAdjustmentError($"Selected target {d.TargetPartyType.ToLowerInvariant()} has no {BalanceKind(d.TargetPartyType, target)} balance available to settle");
            if (d.Amount > target + 0.01)
                throw new PartyAdjustmentError($"Adjustment exceeds the target {BalanceKind(d.TargetPartyType, target)} balance. Available: PKR {Js.ToFixed(target, 2)}");
        }
    }

    private sealed record LedgerSide(string TransactionType, string? VendorId, string? CustomerId, double Debit, double Credit);
    private sealed record JournalSide(string AccountId, double Debit, double Credit, string? VendorId, string? CustomerId);

    private static LedgerSide Ledger(string type, string id, string txType, double debit, double credit) =>
        new(txType, type == "VENDOR" ? id : null, type == "CUSTOMER" ? id : null, debit, credit);

    /// <summary>writePartyAdjustment (helper `z`)</summary>
    private static async Task<(string JournalId, string JournalNumber)> WriteAsync(Db db, Input d, string journalNumber, string userId, Row? existing)
    {
        if (d.SourcePartyType == "VENDOR") await InventoryService.EnsureVendorAsync(db, d.SourcePartyId, d.Mode);
        else await InventoryService.EnsureCustomerAsync(db, d.SourcePartyId, d.Mode);
        if (d.TargetPartyType == "VENDOR") await InventoryService.EnsureVendorAsync(db, d.TargetPartyId, d.Mode);
        else await InventoryService.EnsureCustomerAsync(db, d.TargetPartyId, d.Mode);
        var source = await PartyAsync(db, d.SourcePartyType, d.SourcePartyId, d.Mode);
        var target = await PartyAsync(db, d.TargetPartyType, d.TargetPartyId, d.Mode);
        await ValidateBalancesAsync(db, d, journalNumber);
        var ar = await InventoryService.AccountByCodeAsync(db, "1100");
        var ap = await InventoryService.AccountByCodeAsync(db, "2100");
        if (ar is null || ap is null)
            throw new PartyAdjustmentError("Required party adjustment accounts (1100 and 2100) are not configured");
        var (arId, apId) = (ar.Str("id"), ap.Str("id"));

        var a = d.Amount;
        var same = d.SourcePartyType == d.TargetPartyType;
        var sourceLedger = d.SourcePartyType == "VENDOR"
            ? Ledger("VENDOR", d.SourcePartyId, "PAYMENT", 0, a)
            : Ledger("CUSTOMER", d.SourcePartyId, "RECEIPT", a, 0);
        var targetLedger = same
            ? (d.TargetPartyType == "VENDOR" ? Ledger("VENDOR", d.TargetPartyId, "PURCHASE", a, 0) : Ledger("CUSTOMER", d.TargetPartyId, "SALE", 0, a))
            : (d.TargetPartyType == "VENDOR" ? Ledger("VENDOR", d.TargetPartyId, "PAYMENT", 0, a) : Ledger("CUSTOMER", d.TargetPartyId, "RECEIPT", a, 0));
        var sourceLine = d.SourcePartyType == "VENDOR"
            ? new JournalSide(apId, a, 0, d.SourcePartyId, null)
            : new JournalSide(arId, 0, a, null, d.SourcePartyId);
        var targetLine = same
            ? (d.TargetPartyType == "VENDOR" ? new JournalSide(apId, 0, a, d.TargetPartyId, null) : new JournalSide(arId, a, 0, null, d.TargetPartyId))
            : (d.TargetPartyType == "VENDOR" ? new JournalSide(apId, a, 0, d.TargetPartyId, null) : new JournalSide(arId, 0, a, null, d.TargetPartyId));

        var reference = Reference(d.SourcePartyType, d.SourcePartyId, d.TargetPartyType, d.TargetPartyId);
        var description = d.Notes.Length > 0 ? d.Notes : $"Party adjustment from {source.Label} to {target.Label}";
        var createdAt = existing?.DateN("createdAt") ?? Dates.UtcNow;
        var affected = new List<string?> { apId, arId };
        if (existing is not null)
            affected.AddRange(((List<Row>)existing["lines"]!).Select(l => l.StrN("accountId")));
        var amountDec = Js.Dec(a);
        if (existing is not null)
        {
            await db.ExecAsync("""DELETE FROM "LedgerEntry" WHERE reference = @journalNumber AND mode = @mode""", new { journalNumber, mode = d.Mode });
            await db.ExecAsync("""DELETE FROM "GeneralLedgerEntry" WHERE "journalId" = @id""", new { id = existing.Str("id") });
            await db.ExecAsync("""DELETE FROM "JournalLine" WHERE "journalId" = @id""", new { id = existing.Str("id") });
            await db.UpdateByIdAsync("JournalEntry", existing.Str("id"), new Dictionary<string, object?>
            {
                ["journalType"] = "ADJUSTMENT", ["status"] = existing.Str("status"), ["date"] = d.Date, ["reference"] = reference,
                ["description"] = description, ["totalDebit"] = amountDec, ["totalCredit"] = amountDec, ["createdById"] = existing.Str("createdById"),
                ["approvedById"] = existing.StrN("approvedById") ?? userId, ["approvedAt"] = existing.DateN("approvedAt") ?? Dates.UtcNow,
                ["postedById"] = existing.StrN("postedById") ?? userId, ["postedAt"] = existing.DateN("postedAt") ?? Dates.UtcNow,
                ["mode"] = d.Mode, ["createdAt"] = createdAt
            });
        }
        else
        {
            await db.InsertAsync("JournalEntry", new Dictionary<string, object?>
            {
                ["journalNumber"] = journalNumber, ["journalType"] = "ADJUSTMENT", ["status"] = "POSTED", ["date"] = d.Date, ["reference"] = reference,
                ["description"] = description, ["totalDebit"] = amountDec, ["totalCredit"] = amountDec, ["createdById"] = userId,
                ["approvedById"] = userId, ["approvedAt"] = Dates.UtcNow, ["postedById"] = userId, ["postedAt"] = Dates.UtcNow,
                ["mode"] = d.Mode, ["createdAt"] = createdAt
            });
        }
        var journal = await db.FirstAsync("""SELECT id, "createdAt" FROM "JournalEntry" WHERE "journalNumber" = @journalNumber""", new { journalNumber })
                      ?? throw new Exception("Party adjustment journal could not be created");
        var journalId = journal.Str("id");
        var lineNo = 1;
        foreach (var l in new[] { sourceLine, targetLine })
        {
            await db.InsertAsync("JournalLine", new Dictionary<string, object?>
            {
                ["journalId"] = journalId, ["accountId"] = l.AccountId, ["lineNumber"] = lineNo++, ["description"] = description,
                ["debit"] = Js.Dec(l.Debit), ["credit"] = Js.Dec(l.Credit), ["vendorId"] = l.VendorId, ["customerId"] = l.CustomerId
            });
        }
        foreach (var l in new[] { sourceLine, targetLine })
        {
            await db.InsertAsync("GeneralLedgerEntry", new Dictionary<string, object?>
            {
                ["accountId"] = l.AccountId, ["date"] = d.Date, ["journalId"] = journalId, ["reference"] = journalNumber, ["description"] = description,
                ["debit"] = Js.Dec(l.Debit), ["credit"] = Js.Dec(l.Credit), ["balance"] = 0m, ["vendorId"] = l.VendorId, ["customerId"] = l.CustomerId,
                ["mode"] = d.Mode, ["createdAt"] = journal.Date("createdAt")
            });
        }
        foreach (var l in new[] { sourceLedger, targetLedger })
        {
            await db.InsertAsync("LedgerEntry", new Dictionary<string, object?>
            {
                ["date"] = d.Date, ["ledgerType"] = "B2C", ["transactionType"] = l.TransactionType, ["vendorId"] = l.VendorId,
                ["customerId"] = l.CustomerId, ["reference"] = journalNumber, ["debit"] = Js.Dec(l.Debit), ["credit"] = Js.Dec(l.Credit),
                ["notes"] = d.Notes.Length > 0 ? d.Notes : null, ["createdById"] = userId, ["mode"] = d.Mode, ["createdAt"] = journal.Date("createdAt")
            });
        }
        await GlBalance.RebuildAsync(db, affected, d.Mode);
        return (journalId, journalNumber);
    }

    /// <summary>getPartyAdjustment(tx, journalNumber, mode)</summary>
    public static async Task<Dictionary<string, object?>?> GetAsync(Db db, string journalNumber, string mode)
    {
        var j = await db.FirstAsync(
            """SELECT id, "journalNumber", date, reference, description, "totalDebit", "createdAt", mode FROM "JournalEntry" WHERE "journalNumber" = @journalNumber AND "journalType" = 'ADJUSTMENT' AND mode = @mode AND "isArchived" = FALSE LIMIT 1""",
            new { journalNumber, mode });
        if (j is null)
            return null;
        var parsed = ParseReference(j.StrN("reference")) ?? throw new PartyAdjustmentError("Party adjustment reference is malformed");
        var source = await PartyAsync(db, parsed.SourceType, parsed.SourceId, mode);
        var target = await PartyAsync(db, parsed.TargetType, parsed.TargetId, mode);
        var notes = (await db.QueryAsync("""SELECT notes FROM "LedgerEntry" WHERE reference = @n AND mode = @mode AND "isArchived" = FALSE ORDER BY "createdAt" ASC""",
            new { n = j.Str("journalNumber"), mode })).Select(r => r.StrN("notes")).FirstOrDefault(n => !string.IsNullOrEmpty(n)) ?? "";
        return new Dictionary<string, object?>
        {
            ["id"] = j.Str("journalNumber"), ["journalId"] = j.Str("id"), ["journalNumber"] = j.Str("journalNumber"), ["date"] = j["date"],
            ["amount"] = j.Num("totalDebit"), ["notes"] = notes, ["sourcePartyType"] = source.Type, ["sourcePartyId"] = source.Id,
            ["sourcePartyName"] = source.Label, ["targetPartyType"] = target.Type, ["targetPartyId"] = target.Id, ["targetPartyName"] = target.Label,
            ["description"] = j["description"], ["mode"] = j["mode"], ["createdAt"] = j["createdAt"]
        };
    }

    public static async Task<Dictionary<string, object?>?> CreateAsync(Db db, Input d, string userId)
    {
        var number = await Numbers.GenerateAsync(db, $"JV-ADJ-{Dates.CurrentYear}", "JournalEntry", "journalNumber");
        var (journalId, journalNumber) = await WriteAsync(db, d, number, userId, null);
        await Audit.LogAsync(db, userId, "CREATE", "PartyAdjustment", journalId, null, new Dictionary<string, object?>
        {
            ["journalNumber"] = journalNumber, ["sourcePartyType"] = d.SourcePartyType, ["sourcePartyId"] = d.SourcePartyId,
            ["targetPartyType"] = d.TargetPartyType, ["targetPartyId"] = d.TargetPartyId, ["amount"] = d.Amount, ["date"] = d.Date
        }, d.Mode);
        return await GetAsync(db, journalNumber, d.Mode);
    }

    public static async Task<Dictionary<string, object?>?> UpdateAsync(Db db, string journalNumber, Input d, string userId)
    {
        var existing = await db.FirstAsync(
            """SELECT id, status::text AS status, "journalNumber", reference, date, description, "totalDebit", "createdAt", "createdById", "approvedById", "approvedAt", "postedById", "postedAt" FROM "JournalEntry" WHERE "journalNumber" = @journalNumber AND "journalType" = 'ADJUSTMENT' AND mode = @mode AND "isArchived" = FALSE LIMIT 1""",
            new { journalNumber, mode = d.Mode }) ?? throw new PartyAdjustmentError("Party adjustment not found");
        await db.IncludeManyAsync([existing], "lines", "JournalLine", "journalId", "\"isArchived\" = FALSE", columns: "\"accountId\"");
        var (_, number) = await WriteAsync(db, d, journalNumber, userId, existing);
        await Audit.LogAsync(db, userId, "UPDATE", "PartyAdjustment", existing.Str("id"),
            new Dictionary<string, object?>
            {
                ["journalNumber"] = existing.Str("journalNumber"), ["reference"] = existing["reference"], ["amount"] = existing.Dec("totalDebit"),
                ["date"] = existing["date"], ["description"] = existing["description"]
            },
            new Dictionary<string, object?>
            {
                ["journalNumber"] = number, ["sourcePartyType"] = d.SourcePartyType, ["sourcePartyId"] = d.SourcePartyId,
                ["targetPartyType"] = d.TargetPartyType, ["targetPartyId"] = d.TargetPartyId, ["amount"] = d.Amount, ["date"] = d.Date
            }, d.Mode);
        return await GetAsync(db, number, d.Mode);
    }
}
