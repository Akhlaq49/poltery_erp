using Poultry.Api.Http;
using Poultry.Domain;
using Poultry.Infrastructure.Database;
using Poultry.Infrastructure.Erp;

/// <summary>app/api/cash-bank-transfers, app/api/owner-withdrawals, app/api/mode-transfers (+ [id])</summary>
internal static class TransfersController
{
    private static string? NotesOrNull(object? value) => value is string s && s.Trim().Length > 0 ? s.Trim() : null;

    private static IResult Fail(Exception e, string log, string fallback, string? notFoundMessage = null)
    {
        if (e is TransferValidationError)
            return Req.Error(e.Message, notFoundMessage is not null && e.Message == notFoundMessage ? 404 : 400);
        if (e.Message == "Unauthorized")
            return Req.Error("Unauthorized", 401);
        if (e.Message == "Forbidden")
            return Req.Error("Forbidden", 403);
        Console.Error.WriteLine(log + e.Message);
        return Req.Error(Api.PrismaMessage(e, fallback), 500);
    }

    /// <summary>JV-CBT / JV-OWN journal with its lines and line accounts.</summary>
    private static async Task<Row?> LoadJournalAsync(Db db, string id, string mode, string prefix)
    {
        var journal = await db.FirstAsync(
            """SELECT * FROM "JournalEntry" WHERE id = @id AND mode = @mode AND "isArchived" = FALSE AND "journalType" = 'GENERAL' AND "journalNumber" LIKE @prefix LIMIT 1""",
            new { id, mode, prefix = prefix + "%" });
        if (journal is null)
            return null;
        journal["lines"] = await AccountOpeningBalance.JournalLinesAsync(db, id);
        return journal;
    }

    private static async Task<Row> SettlementAccountAsync(Db db, string id, string? keepId, string message)
    {
        var allow = keepId is not null && id == keepId;
        return await db.FirstAsync(
                   $"""SELECT id, code, name, "accountSubType", "isActive" FROM "ChartOfAccounts" WHERE id = @id AND "accountSubType" IN ('CASH', 'BANK') AND ("isActive" = TRUE {(allow ? "OR id = @keepId" : "")}) LIMIT 1""",
                   new { id, keepId = keepId ?? "" })
               ?? throw new TransferValidationError(message);
    }

    private static async Task RewriteTwoLineJournalAsync(Db db, Row journal, string userId, string mode, DateTime date, string description,
        double amount, string debitAccount, string creditAccount)
    {
        var amountDec = Js.Dec(amount);
        var id = journal.Str("id");
        await db.UpdateByIdAsync("JournalEntry", id, new Dictionary<string, object?>
        {
            ["date"] = date, ["description"] = description, ["totalDebit"] = amountDec, ["totalCredit"] = amountDec, ["status"] = "APPROVED",
            ["approvedById"] = userId, ["approvedAt"] = journal.DateN("approvedAt") ?? Dates.UtcNow, ["mode"] = mode
        });
        await db.ExecAsync("""DELETE FROM "JournalLine" WHERE "journalId" = @id""", new { id });
        await db.ExecAsync("""DELETE FROM "GeneralLedgerEntry" WHERE "journalId" = @id""", new { id });
        foreach (var (account, line, debit, credit) in new[] { (debitAccount, 1, amountDec, 0m), (creditAccount, 2, 0m, amountDec) })
            await db.InsertAsync("JournalLine", new Dictionary<string, object?>
            {
                ["journalId"] = id, ["accountId"] = account, ["lineNumber"] = line, ["description"] = description, ["debit"] = debit, ["credit"] = credit
            });
        foreach (var (account, debit, credit) in new[] { (debitAccount, amountDec, 0m), (creditAccount, 0m, amountDec) })
            await db.InsertAsync("GeneralLedgerEntry", new Dictionary<string, object?>
            {
                ["accountId"] = account, ["date"] = date, ["journalId"] = id, ["reference"] = journal.Str("journalNumber"), ["description"] = description,
                ["debit"] = debit, ["credit"] = credit, ["balance"] = 0m, ["mode"] = mode, ["createdAt"] = journal.Date("createdAt")
            });
    }

    public static void Map(RouteGroupBuilder api)
    {
        // ----- cash/bank transfers -----
        api.MapPost("/cash-bank-transfers", Api.Handle(async r =>
        {
            try
            {
                var user = await r.RequirePermissionAsync(Resources.CashBankLedger, "canCreate");
                var b = await r.BodyAsync();
                var mode = BusinessModes.Resolve(b.Str("mode"));
                var result = await r.Db.TransactionAsync(async db =>
                {
                    var t = await TransferService.CreateCashBankTransferAsync(db, Js.Number(b.Get("amount")), b.Get("fromAccountId") as string,
                        b.Get("toAccountId") as string, b.Get("date"), NotesOrNull(b.Get("notes")), mode, user.Id);
                    await Audit.LogAsync(db, user.Id, "CREATE", "CashBankTransfer", t.Journal.Str("id"), null, new Dictionary<string, object?>
                    {
                        ["journalNumber"] = t.Journal.Str("journalNumber"), ["amount"] = Js.Number(b.Get("amount")), ["fromAccountId"] = t.From.Str("id"),
                        ["toAccountId"] = t.To.Str("id"), ["mode"] = mode
                    }, mode);
                    return t;
                });
                return Req.Json(new { success = true, journalId = result.Journal.Str("id"), journalNumber = result.Journal.Str("journalNumber") }, 201);
            }
            catch (Exception e)
            {
                return Fail(e, "POST /api/cash-bank-transfers error: ", "Failed to record cash/bank transfer");
            }
        }));

        api.MapGet("/cash-bank-transfers/{id}", Api.Handle(async (r, id) =>
        {
            try
            {
                await LedgerController.RequireCashBankAsync(r, "canView", "canEdit");
                var mode = BusinessModes.Resolve(r.Query("mode"));
                var journal = await r.Db.TransactionAsync(db => LoadJournalAsync(db, id, mode, "JV-CBT-"));
                if (journal is null)
                    return Req.Error("Transfer not found", 404);
                var (from, to, amount) = TransferLines(journal);
                return Req.Json(new Dictionary<string, object?>
                {
                    ["id"] = journal.Str("id"), ["journalNumber"] = journal.Str("journalNumber"), ["date"] = journal["date"],
                    ["fromAccountId"] = from.Str("accountId"), ["toAccountId"] = to.Str("accountId"), ["amount"] = amount,
                    ["notes"] = journal.StrN("description") ?? "", ["mode"] = mode
                });
            }
            catch (Exception e)
            {
                Console.Error.WriteLine("Fetch cash/bank transfer error: " + e.Message);
                return Fail(e, "", "Failed to fetch cash/bank transfer");
            }
        }));

        api.MapPut("/cash-bank-transfers/{id}", Api.Handle(async (r, id) =>
        {
            try
            {
                var user = await LedgerController.RequireCashBankAsync(r, "canEdit");
                var b = await r.BodyAsync();
                var mode = BusinessModes.Resolve(b.Str("mode"));
                var amount = Js.Number(b.Get("amount"));
                if (!b.Truthy("fromAccountId") || !b.Truthy("toAccountId") || !b.Truthy("date"))
                    return Req.Error("Both transfer accounts and date are required", 400);
                if (!Js.IsFinite(amount) || amount <= 0)
                    return Req.Error("Transfer amount must be greater than zero", 400);
                if (Equals(b.Get("fromAccountId"), b.Get("toAccountId")))
                    return Req.Error("Source and destination accounts must be different", 400);
                var result = await r.Db.TransactionAsync(async db =>
                {
                    var journal = await LoadJournalAsync(db, id, mode, "JV-CBT-") ?? throw new TransferValidationError("Transfer not found");
                    var (fromLine, toLine, oldAmount) = TransferLines(journal);
                    const string message = "Both transfer accounts must be active cash or bank accounts";
                    var from = await SettlementAccountAsync(db, JsValue.ToStr(b.Get("fromAccountId")), fromLine.Str("accountId"), message);
                    var to = await SettlementAccountAsync(db, JsValue.ToStr(b.Get("toAccountId")), toLine.Str("accountId"), message);
                    var date = Dates.ParseLocalDate(b.Get("date"));
                    var description = NotesOrNull(b.Get("notes")) ?? $"Transfer from {from.Str("name")} to {to.Str("name")}";
                    var affected = ((List<Row>)journal["lines"]!).Select(l => l.StrN("accountId")).Append(from.Str("id")).Append(to.Str("id")).Distinct().ToList();
                    await RewriteTwoLineJournalAsync(db, journal, user.Id, mode, date, description, amount, to.Str("id"), from.Str("id"));
                    await GlBalance.RebuildAsync(db, affected, mode);
                    await Audit.LogAsync(db, user.Id, "UPDATE", "CashBankTransfer", journal.Str("id"),
                        new Dictionary<string, object?>
                        {
                            ["fromAccountId"] = fromLine.Str("accountId"), ["toAccountId"] = toLine.Str("accountId"), ["amount"] = oldAmount,
                            ["date"] = journal["date"], ["notes"] = journal.StrN("description") ?? ""
                        },
                        new Dictionary<string, object?>
                        {
                            ["fromAccountId"] = from.Str("id"), ["toAccountId"] = to.Str("id"), ["amount"] = amount, ["date"] = date, ["notes"] = description
                        }, mode);
                    return new Dictionary<string, object?>
                    {
                        ["id"] = journal.Str("id"), ["journalNumber"] = journal.Str("journalNumber"), ["fromAccountId"] = from.Str("id"),
                        ["toAccountId"] = to.Str("id"), ["amount"] = amount, ["date"] = date, ["notes"] = description
                    };
                });
                return Req.Json(result);
            }
            catch (Exception e)
            {
                Console.Error.WriteLine("Update cash/bank transfer error: " + e.Message);
                return Fail(e, "", "Failed to update cash/bank transfer", "Transfer not found");
            }
        }));

        // ----- owner withdrawals -----
        api.MapPost("/owner-withdrawals", Api.Handle(async r =>
        {
            try
            {
                var user = await r.RequirePermissionAsync(Resources.CashBankLedger, "canCreate");
                var b = await r.BodyAsync();
                var mode = BusinessModes.Resolve(b.Str("mode"));
                var result = await r.Db.TransactionAsync(async db =>
                {
                    var w = await TransferService.CreateOwnerWithdrawalAsync(db, Js.Number(b.Get("amount")), b.Get("accountId") as string,
                        b.Get("date"), NotesOrNull(b.Get("notes")), mode, user.Id);
                    await Audit.LogAsync(db, user.Id, "CREATE", "OwnerWithdrawal", w.Journal.Str("id"), null, new Dictionary<string, object?>
                    {
                        ["journalNumber"] = w.Journal.Str("journalNumber"), ["accountId"] = w.Account.Str("id"), ["accountName"] = w.Account.Str("name"),
                        ["amount"] = Js.Number(b.Get("amount")), ["mode"] = mode
                    }, mode);
                    return w;
                });
                return Req.Json(new { success = true, journalId = result.Journal.Str("id"), journalNumber = result.Journal.Str("journalNumber") }, 201);
            }
            catch (Exception e)
            {
                return Fail(e, "POST /api/owner-withdrawals error: ", "Failed to record owner withdrawal");
            }
        }));

        api.MapGet("/owner-withdrawals/{id}", Api.Handle(async (r, id) =>
        {
            try
            {
                await LedgerController.RequireCashBankAsync(r, "canView", "canEdit");
                var mode = BusinessModes.Resolve(r.Query("mode"));
                var journal = await r.Db.TransactionAsync(db => LoadJournalAsync(db, id, mode, "JV-OWN-"));
                if (journal is null)
                    return Req.Error("Owner withdrawal not found", 404);
                var (_, settlement, amount) = WithdrawalLines(journal);
                return Req.Json(new Dictionary<string, object?>
                {
                    ["id"] = journal.Str("id"), ["journalNumber"] = journal.Str("journalNumber"), ["date"] = journal["date"],
                    ["accountId"] = settlement.Str("accountId"), ["amount"] = amount, ["notes"] = journal.StrN("description") ?? "", ["mode"] = mode
                });
            }
            catch (Exception e)
            {
                Console.Error.WriteLine("Fetch owner withdrawal error: " + e.Message);
                return Fail(e, "", "Failed to fetch owner withdrawal");
            }
        }));

        api.MapPut("/owner-withdrawals/{id}", Api.Handle(async (r, id) =>
        {
            try
            {
                var user = await LedgerController.RequireCashBankAsync(r, "canEdit");
                var b = await r.BodyAsync();
                var mode = BusinessModes.Resolve(b.Str("mode"));
                var amount = Js.Number(b.Get("amount"));
                var isZero = Math.Abs(amount) < 0.005;
                if (!b.Truthy("accountId") || !b.Truthy("date"))
                    return Req.Error("Withdrawal account and date are required", 400);
                if (!Js.IsFinite(amount) || amount < 0)
                    return Req.Error("Withdrawal amount cannot be negative", 400);
                var result = await r.Db.TransactionAsync<object>(async db =>
                {
                    var journal = await LoadJournalAsync(db, id, mode, "JV-OWN-") ?? throw new TransferValidationError("Owner withdrawal not found");
                    var (capitalLine, settlement, oldAmount) = WithdrawalLines(journal);
                    var affected = ((List<Row>)journal["lines"]!).Select(l => l.StrN("accountId")).Distinct().ToList();
                    var oldValue = new Dictionary<string, object?>
                    {
                        ["accountId"] = settlement.Str("accountId"), ["amount"] = oldAmount, ["date"] = journal["date"], ["notes"] = journal.StrN("description") ?? ""
                    };
                    if (isZero)
                    {
                        await PurchaseController.DeleteJournalAsync(db, journal.Str("id"));
                        await GlBalance.RebuildAsync(db, affected, mode);
                        await Audit.LogAsync(db, user.Id, "UPDATE", "OwnerWithdrawal", journal.Str("id"), oldValue, new Dictionary<string, object?>
                        {
                            ["accountId"] = settlement.Str("accountId"), ["amount"] = 0, ["date"] = Dates.ParseLocalDate(b.Get("date")),
                            ["notes"] = journal.StrN("description") ?? "", ["removed"] = true
                        }, mode);
                        return new Dictionary<string, object?> { ["id"] = journal.Str("id"), ["journalNumber"] = journal.Str("journalNumber"), ["deleted"] = true };
                    }
                    var account = await SettlementAccountAsync(db, JsValue.ToStr(b.Get("accountId")), settlement.Str("accountId"),
                        "Withdrawal account must be an active cash or bank account");
                    var date = Dates.ParseLocalDate(b.Get("date"));
                    var notes = NotesOrNull(b.Get("notes")) ?? "";
                    if (!affected.Contains(account.Str("id")))
                        affected.Add(account.Str("id"));
                    await RewriteTwoLineJournalAsync(db, journal, user.Id, mode, date, notes, amount, capitalLine.Str("accountId"), account.Str("id"));
                    await GlBalance.RebuildAsync(db, affected, mode);
                    await Audit.LogAsync(db, user.Id, "UPDATE", "OwnerWithdrawal", journal.Str("id"), oldValue, new Dictionary<string, object?>
                    {
                        ["accountId"] = account.Str("id"), ["amount"] = amount, ["date"] = date, ["notes"] = notes
                    }, mode);
                    return new Dictionary<string, object?>
                    {
                        ["id"] = journal.Str("id"), ["journalNumber"] = journal.Str("journalNumber"), ["accountId"] = account.Str("id"),
                        ["amount"] = amount, ["date"] = date, ["notes"] = notes
                    };
                });
                return Req.Json(result);
            }
            catch (Exception e)
            {
                Console.Error.WriteLine("Update owner withdrawal error: " + e.Message);
                return Fail(e, "", "Failed to update owner withdrawal", "Owner withdrawal not found");
            }
        }));

        // ----- mode transfers -----
        api.MapPost("/mode-transfers", Api.Handle(async r =>
        {
            try
            {
                var user = await r.RequirePermissionAsync(Resources.CashBankLedger, "canCreate");
                var b = await r.BodyAsync();
                var fromMode = BusinessModes.Resolve(b.Str("fromMode"));
                var toMode = BusinessModes.Resolve(b.Str("toMode"));
                var target = TransferService.ParseTargetParty(b.Get("targetPartyType"), b.Get("targetPartyId"));
                var result = await r.Db.TransactionAsync(async db =>
                {
                    var t = await TransferService.CreateModeTransferAsync(db, Js.Number(b.Get("amount")), fromMode, toMode,
                        b.Get("fromAccountId") as string ?? "", b.Get("toAccountId") as string ?? "", target,
                        b.Get("date") is string d ? d : Dates.UtcNow, NotesOrNull(b.Get("notes")), user.Id);
                    var newValue = new Dictionary<string, object?>
                    {
                        ["transferNumber"] = t.TransferNumber, ["amount"] = Js.Number(b.Get("amount")), ["date"] = b.Get("date"), ["fromMode"] = fromMode,
                        ["toMode"] = toMode, ["fromAccountId"] = t.FromAccount.Str("id"), ["toAccountId"] = t.ToAccount.Str("id"),
                        ["fromJournalId"] = t.FromJournal.Str("id"), ["toJournalId"] = t.ToJournal.Str("id"),
                        ["targetPartyType"] = t.TargetParty?.Type, ["targetPartyId"] = t.TargetParty?.Id
                    };
                    await Audit.LogAsync(db, user.Id, "CREATE", "ModeTransfer", t.Id, null, newValue, fromMode);
                    if (toMode != fromMode)
                        await Audit.LogAsync(db, user.Id, "CREATE", "ModeTransfer", t.Id, null, newValue, toMode);
                    return t;
                });
                return Req.Json(new
                {
                    success = true, id = result.Id, transferNumber = result.TransferNumber,
                    fromJournalId = result.FromJournal.Str("id"), toJournalId = result.ToJournal.Str("id")
                }, 201);
            }
            catch (Exception e)
            {
                return Fail(e, "POST /api/mode-transfers error: ", "Failed to record mode transfer");
            }
        }));

        api.MapGet("/mode-transfers/{id}", Api.Handle(async (r, id) =>
        {
            try
            {
                await LedgerController.RequireCashBankAsync(r, "canView", "canEdit");
                var found = await r.Db.TransactionAsync(async db =>
                {
                    var transfer = await LoadModeTransferAsync(db, id);
                    if (transfer is null)
                        return null;
                    var party = await TransferService.FindTargetPartyAsync(db, ((Row)transfer["toJournal"]!).Str("journalNumber"), transfer.Str("toJournalId"), transfer.Str("toMode"));
                    return (Transfer: transfer, Party: party) as (Row Transfer, TransferService.TargetPartyRef? Party)?;
                });
                if (found is null)
                    return Req.Error("Mode transfer not found", 404);
                var (t, p) = found.Value;
                return Req.Json(new Dictionary<string, object?>
                {
                    ["id"] = t.Str("id"), ["transferNumber"] = t.Str("transferNumber"), ["date"] = t["transferDate"], ["amount"] = t.Num("amount"),
                    ["notes"] = t.StrN("notes") ?? "", ["fromMode"] = t["fromMode"], ["toMode"] = t["toMode"], ["fromAccountId"] = t["fromAccountId"],
                    ["toAccountId"] = t["toAccountId"], ["fromJournalId"] = t["fromJournalId"], ["toJournalId"] = t["toJournalId"],
                    ["targetPartyType"] = p?.Type, ["targetPartyId"] = p?.Id
                });
            }
            catch (Exception e)
            {
                Console.Error.WriteLine("Fetch mode transfer error: " + e.Message);
                return Fail(e, "", "Failed to fetch mode transfer");
            }
        }));

        api.MapPut("/mode-transfers/{id}", Api.Handle(async (r, id) =>
        {
            try
            {
                var user = await LedgerController.RequireCashBankAsync(r, "canEdit");
                var b = await r.BodyAsync();
                var fromMode = BusinessModes.Resolve(b.Str("fromMode"));
                var toMode = BusinessModes.Resolve(b.Str("toMode"));
                var amount = Js.Number(b.Get("amount"));
                var target = TransferService.ParseTargetParty(b.Get("targetPartyType"), b.Get("targetPartyId"));
                if (!b.Truthy("fromAccountId") || !b.Truthy("toAccountId") || !b.Truthy("date"))
                    return Req.Error("Both transfer accounts and date are required", 400);
                if (!Js.IsFinite(amount) || amount <= 0)
                    return Req.Error("Transfer amount must be greater than zero", 400);
                if (fromMode == toMode)
                    return Req.Error("Sender and receiver modes must be different", 400);
                var result = await r.Db.TransactionAsync(db => UpdateModeTransferAsync(db, id, b, fromMode, toMode, amount, target, user.Id));
                return Req.Json(result);
            }
            catch (Exception e)
            {
                Console.Error.WriteLine("Update mode transfer error: " + e.Message);
                return Fail(e, "", "Failed to update mode transfer", "Mode transfer not found");
            }
        }));
    }

    private static (Row From, Row To, double Amount) TransferLines(Row journal)
    {
        var lines = (List<Row>)journal["lines"]!;
        var from = lines.FirstOrDefault(l => l.Dec("credit") > 0);
        var to = lines.FirstOrDefault(l => l.Dec("debit") > 0);
        if (from is null || to is null)
            throw new TransferValidationError("Transfer journal lines are incomplete or invalid");
        return (from, to, to.Num("debit"));
    }

    private static (Row Capital, Row Settlement, double Amount) WithdrawalLines(Row journal)
    {
        var lines = (List<Row>)journal["lines"]!;
        var capital = lines.FirstOrDefault(l => ((Row)l["account"]!).Str("code") == PartyOpeningBalance.OwnerCapitalCode && l.Dec("debit") > 0);
        var settlement = lines.FirstOrDefault(l => ((Row)l["account"]!).Str("accountSubType") is "CASH" or "BANK" && l.Dec("credit") > 0);
        if (capital is null || settlement is null)
            throw new TransferValidationError("Owner withdrawal journal lines are incomplete or invalid");
        return (capital, settlement, settlement.Num("credit"));
    }

    private static async Task<Row?> LoadModeTransferAsync(Db db, string id)
    {
        var transfer = await db.FirstAsync("""SELECT * FROM "ModeTransfer" WHERE id = @id AND "isArchived" = FALSE LIMIT 1""", new { id });
        if (transfer is null)
            return null;
        const string accountColumns = """id, code, name, "accountSubType", "isActive" """;
        await db.IncludeOneAsync([transfer], "fromAccount", "ChartOfAccounts", "fromAccountId", accountColumns);
        await db.IncludeOneAsync([transfer], "toAccount", "ChartOfAccounts", "toAccountId", accountColumns);
        await db.IncludeOneAsync([transfer], "fromJournal", "JournalEntry", "fromJournalId");
        await db.IncludeOneAsync([transfer], "toJournal", "JournalEntry", "toJournalId");
        foreach (var key in new[] { "fromJournal", "toJournal" })
            if (transfer[key] is Row j)
                await db.IncludeManyAsync([j], "lines", "JournalLine", "journalId", "\"isArchived\" = FALSE", "\"lineNumber\" ASC");
        return transfer;
    }

    private static async Task<Dictionary<string, object?>> UpdateModeTransferAsync(Db db, string id, JsObject b, string fromMode, string toMode,
        double amount, TransferService.TargetPartyRef? target, string userId)
    {
        var e = await LoadModeTransferAsync(db, id) ?? throw new TransferValidationError("Mode transfer not found");
        var fromJournal = (Row)e["fromJournal"]!;
        var toJournal = (Row)e["toJournal"]!;
        const string message = "Selected account must be an active cash or bank account";
        var from = await SettlementAccountAsync(db, JsValue.ToStr(b.Get("fromAccountId")), e.Str("fromAccountId"), message);
        var to = await SettlementAccountAsync(db, JsValue.ToStr(b.Get("toAccountId")), e.Str("toAccountId"), message);
        var (receivable, payable) = await TransferService.InterModeAccountsAsync(db);
        var previousParty = await TransferService.FindTargetPartyAsync(db, toJournal.Str("journalNumber"), e.Str("toJournalId"), e.Str("toMode"));
        var party = await TransferService.ResolveTargetPartyAsync(db, target, toMode);
        var control = await TransferService.ControlAccountAsync(db, party);
        var lines = TransferService.TargetLines(amount, to.Str("id"), payable.Str("id"), party, control?.StrN("id"));
        var totals = TransferService.Totals(lines);
        var date = Dates.ParseLocalDate(b.Get("date"));
        var (notes, outgoing, incoming) = TransferService.Descriptions(fromMode, toMode, from.Str("name"), to.Str("name"), NotesOrNull(b.Get("notes")));

        var affected = new Dictionary<string, List<string?>>();
        void Add(string mode, IEnumerable<string?> ids)
        {
            if (!affected.TryGetValue(mode, out var set))
                affected[mode] = set = [];
            foreach (var i in ids)
                if (!set.Contains(i))
                    set.Add(i);
        }
        Add(e.Str("fromMode"), new[] { e.StrN("fromAccountId"), receivable.Str("id") }.Concat(((List<Row>)fromJournal["lines"]!).Select(l => l.StrN("accountId"))));
        Add(e.Str("toMode"), new[] { e.StrN("toAccountId"), payable.Str("id") }.Concat(((List<Row>)toJournal["lines"]!).Select(l => l.StrN("accountId"))));
        Add(fromMode, [from.Str("id"), receivable.Str("id")]);
        Add(toMode, lines.Select(l => (string?)l.AccountId));

        var amountDec = Js.Dec(amount);
        await db.UpdateByIdAsync("JournalEntry", e.Str("fromJournalId"), new Dictionary<string, object?>
        {
            ["date"] = date, ["reference"] = e.Str("transferNumber"), ["description"] = outgoing, ["totalDebit"] = amountDec, ["totalCredit"] = amountDec,
            ["status"] = "APPROVED", ["approvedById"] = userId, ["approvedAt"] = fromJournal.DateN("approvedAt") ?? Dates.UtcNow, ["mode"] = fromMode
        });
        await db.UpdateByIdAsync("JournalEntry", e.Str("toJournalId"), new Dictionary<string, object?>
        {
            ["date"] = date, ["reference"] = e.Str("transferNumber"), ["description"] = incoming, ["totalDebit"] = Js.Dec(totals.Debit),
            ["totalCredit"] = Js.Dec(totals.Credit), ["status"] = "APPROVED", ["approvedById"] = userId,
            ["approvedAt"] = toJournal.DateN("approvedAt") ?? Dates.UtcNow, ["mode"] = toMode
        });
        var journalIds = new[] { e.Str("fromJournalId"), e.Str("toJournalId") };
        await db.ExecAsync("""DELETE FROM "JournalLine" WHERE "journalId" = ANY(@journalIds)""", new { journalIds });
        await db.ExecAsync("""DELETE FROM "GeneralLedgerEntry" WHERE "journalId" = ANY(@journalIds)""", new { journalIds });
        var newLines = new List<Dictionary<string, object?>>
        {
            new() { ["journalId"] = e.Str("fromJournalId"), ["accountId"] = receivable.Str("id"), ["lineNumber"] = 1, ["description"] = outgoing, ["debit"] = amountDec, ["credit"] = 0m },
            new() { ["journalId"] = e.Str("fromJournalId"), ["accountId"] = from.Str("id"), ["lineNumber"] = 2, ["description"] = outgoing, ["debit"] = 0m, ["credit"] = amountDec }
        };
        newLines.AddRange(lines.Select((l, i) => new Dictionary<string, object?>
        {
            ["journalId"] = e.Str("toJournalId"), ["accountId"] = l.AccountId, ["lineNumber"] = i + 1, ["description"] = incoming,
            ["debit"] = Js.Dec(l.Debit), ["credit"] = Js.Dec(l.Credit), ["customerId"] = l.CustomerId, ["vendorId"] = l.VendorId
        }));
        await db.InsertManyAsync("JournalLine", newLines);
        var gl = new List<Dictionary<string, object?>>
        {
            new() { ["accountId"] = receivable.Str("id"), ["date"] = date, ["journalId"] = e.Str("fromJournalId"), ["reference"] = e.Str("transferNumber"), ["description"] = outgoing, ["debit"] = amountDec, ["credit"] = 0m, ["balance"] = 0m, ["mode"] = fromMode, ["createdAt"] = fromJournal.Date("createdAt") },
            new() { ["accountId"] = from.Str("id"), ["date"] = date, ["journalId"] = e.Str("fromJournalId"), ["reference"] = e.Str("transferNumber"), ["description"] = outgoing, ["debit"] = 0m, ["credit"] = amountDec, ["balance"] = 0m, ["mode"] = fromMode, ["createdAt"] = fromJournal.Date("createdAt") }
        };
        gl.AddRange(lines.Select(l => new Dictionary<string, object?>
        {
            ["accountId"] = l.AccountId, ["date"] = date, ["journalId"] = e.Str("toJournalId"), ["reference"] = e.Str("transferNumber"), ["description"] = incoming,
            ["debit"] = Js.Dec(l.Debit), ["credit"] = Js.Dec(l.Credit), ["balance"] = 0m, ["mode"] = toMode, ["createdAt"] = toJournal.Date("createdAt"),
            ["customerId"] = l.CustomerId, ["vendorId"] = l.VendorId
        }));
        await db.InsertManyAsync("GeneralLedgerEntry", gl);
        await db.UpdateByIdAsync("ModeTransfer", e.Str("id"), new Dictionary<string, object?>
        {
            ["transferDate"] = date, ["amount"] = amountDec, ["notes"] = notes, ["fromMode"] = fromMode, ["toMode"] = toMode,
            ["fromAccountId"] = from.Str("id"), ["toAccountId"] = to.Str("id")
        });
        await TransferService.SyncTargetSettlementAsync(db, e.Str("toJournalId"), toJournal.Str("journalNumber"), toMode, [e.Str("toMode")], date,
            amount, to, party, userId, incoming, toJournal.Date("createdAt"));
        foreach (var (mode, ids) in affected)
            await GlBalance.RebuildAsync(db, ids, mode);

        var oldValue = new Dictionary<string, object?>
        {
            ["transferNumber"] = e.Str("transferNumber"), ["amount"] = e.Num("amount"), ["date"] = Dates.Iso(e.Date("transferDate")), ["notes"] = e["notes"],
            ["fromMode"] = e["fromMode"], ["toMode"] = e["toMode"], ["fromAccountId"] = e["fromAccountId"], ["toAccountId"] = e["toAccountId"],
            ["fromJournalId"] = e["fromJournalId"], ["toJournalId"] = e["toJournalId"], ["targetPartyType"] = previousParty?.Type, ["targetPartyId"] = previousParty?.Id
        };
        var newValue = new Dictionary<string, object?>
        {
            ["transferNumber"] = e.Str("transferNumber"), ["amount"] = amount, ["date"] = Dates.Iso(date), ["notes"] = notes, ["fromMode"] = fromMode,
            ["toMode"] = toMode, ["fromAccountId"] = from.Str("id"), ["toAccountId"] = to.Str("id"), ["fromJournalId"] = e["fromJournalId"],
            ["toJournalId"] = e["toJournalId"], ["targetPartyType"] = party?.Type, ["targetPartyId"] = party?.Id
        };
        foreach (var mode in new[] { e.Str("fromMode"), e.Str("toMode"), fromMode, toMode }.Distinct())
            await Audit.LogAsync(db, userId, "UPDATE", "ModeTransfer", e.Str("id"), oldValue, newValue, mode);
        return new Dictionary<string, object?>
        {
            ["id"] = e.Str("id"), ["transferNumber"] = e.Str("transferNumber"), ["fromMode"] = fromMode, ["toMode"] = toMode,
            ["fromAccountId"] = from.Str("id"), ["toAccountId"] = to.Str("id"), ["amount"] = amount, ["date"] = date, ["notes"] = notes,
            ["targetPartyType"] = party?.Type, ["targetPartyId"] = party?.Id
        };
    }
}
