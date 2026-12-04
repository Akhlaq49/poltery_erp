using Poultry.Api.Http;
using Poultry.Domain;
using Poultry.Infrastructure.Database;
using Poultry.Infrastructure.Erp;

/// <summary>app/api/ledger/{entry,balance}, app/api/accounts/{balance,opening-balance}, app/api/liquid-funds</summary>
internal static class LedgerController
{
    public static void Map(RouteGroupBuilder api)
    {
        api.MapGet("/ledger/entry", Api.Handle(async r =>
        {
            try
            {
                await r.RequirePermissionAsync(Resources.Ledger, "canView");
                var suffix = r.Query("suffix");
                var id = r.Query("id");
                var mode = BusinessModes.Resolve(r.Query("mode"));
                if (!string.IsNullOrEmpty(id))
                {
                    var entry = await r.Db.FirstAsync("""SELECT * FROM "LedgerEntry" WHERE id = @id AND mode = @mode AND "isArchived" = FALSE""", new { id, mode });
                    var result = new Dictionary<string, object?>();
                    string? accountId = null;
                    if (entry is not null)
                    {
                        await IncludePartiesAsync(r.Db, [entry]);
                        foreach (var (k, v) in entry)
                            result[k] = v;
                        accountId = entry.StrN("accountId");
                        var type = entry.Str("transactionType");
                        if (accountId is null && type is "PAYMENT" or "RECEIPT")
                        {
                            var journal = await r.Db.FirstAsync(
                                """SELECT id FROM "JournalEntry" WHERE "journalNumber" LIKE @pattern AND "journalType" = @journalType::"JournalType" AND "isArchived" = FALSE LIMIT 1""",
                                new { pattern = "%" + Numbers.EscapeLike(entry.Str("id")[^6..]), journalType = type == "PAYMENT" ? "CASH_DISBURSEMENT" : "CASH_RECEIPT" });
                            if (journal is not null)
                            {
                                var line = await r.Db.ScalarAsync<string>(
                                    $"""SELECT "accountId" FROM "JournalLine" WHERE "journalId" = @jid AND "isArchived" = FALSE AND {(type == "PAYMENT" ? "credit" : "debit")} > 0 LIMIT 1""",
                                    new { jid = journal.Str("id") });
                                if (line is not null)
                                    accountId = line;
                            }
                        }
                    }
                    result["accountId"] = accountId;
                    return Req.Json(result);
                }
                if (!string.IsNullOrEmpty(suffix))
                {
                    var entries = await r.Db.QueryAsync("""SELECT * FROM "LedgerEntry" WHERE id LIKE @pattern AND mode = @mode AND "isArchived" = FALSE""",
                        new { pattern = "%" + Numbers.EscapeLike(suffix), mode });
                    await IncludePartiesAsync(r.Db, entries);
                    return Req.Json(entries);
                }
                return Req.Error("Query parameter required", 400);
            }
            catch (Exception e)
            {
                return Req.Error(Api.PrismaMessage(e, "Failed to fetch ledger entry"), 500);
            }
        }));

        api.MapPost("/ledger/entry", Api.Handle(async r =>
        {
            try
            {
                var user = await r.RequirePermissionAsync(Resources.Ledger, "canCreate");
                var b = await r.BodyAsync();
                var mode = BusinessModes.Resolve(b.Str("mode"));
                if (!b.Truthy("date") || !b.Truthy("ledgerType") || !b.Truthy("transactionType") || !b.Truthy("reference"))
                    return Req.Error("Date, ledger type, transaction type and reference are required", 400);
                var row = await r.Db.InsertAsync("LedgerEntry", new Dictionary<string, object?>
                {
                    ["date"] = Dates.ParseLocalDate(b.Get("date")), ["ledgerType"] = b.Get("ledgerType"), ["transactionType"] = b.Get("transactionType"),
                    ["vendorId"] = Prisma.OrNull(b.Get("vendorId")), ["customerId"] = Prisma.OrNull(b.Get("customerId")), ["reference"] = b.Get("reference"),
                    ["debit"] = JsValue.Truthy(b.Get("debit")) ? Prisma.ToDecimal(b.Get("debit")) : 0m,
                    ["credit"] = JsValue.Truthy(b.Get("credit")) ? Prisma.ToDecimal(b.Get("credit")) : 0m,
                    ["paymentMethod"] = Prisma.OrNull(b.Get("paymentMethod")), ["chequeNumber"] = Prisma.OrNull(b.Get("chequeNumber")),
                    ["chequeBank"] = Prisma.OrNull(b.Get("chequeBank")), ["chequeClearDate"] = Dates.ParseLocalDateOrNull(b.Get("chequeClearDate")),
                    ["onlineRef"] = Prisma.OrNull(b.Get("onlineRef")), ["notes"] = Prisma.OrNull(b.Get("notes")), ["createdById"] = user.Id, ["mode"] = mode
                });
                await Audit.LogAsync(r.Db, user.Id, "CREATE", "LedgerEntry", row.Str("id"), null, row, mode);
                return Req.Json(row, 201);
            }
            catch (Exception e)
            {
                Console.Error.WriteLine("POST /api/ledger/entry error: " + e.Message);
                return Req.Error(Api.PrismaMessage(e, "Failed to create ledger entry"), 500);
            }
        }));

        api.MapGet("/ledger/balance", Api.Handle(async r =>
        {
            try
            {
                var entityId = r.Query("entityId");
                var type = r.Query("type") is "VENDOR" or "CUSTOMER" ? r.Query("type") : null;
                var mode = BusinessModes.Resolve(r.Query("mode"));
                var exclude = r.Query("excludeReference");
                if (string.IsNullOrEmpty(entityId) || type is null)
                    return Req.Error("Entity ID and Type are required", 400);
                await r.RequirePermissionAsync(type == "VENDOR" ? Resources.Vendors : Resources.Customers, "canView");
                return Req.Json(await PartyBalance.GetAsync(r.Db, entityId, type, mode, exclude));
            }
            catch (Exception e)
            {
                Console.Error.WriteLine("Balance fetch error: " + e.Message);
                return Req.Error(Api.PrismaMessage(e, "Failed to fetch balance"), 500);
            }
        }));

        api.MapGet("/accounts/balance", Api.Handle(async r =>
        {
            try
            {
                await RequireCashBankAsync(r, "canView", "canCreate", "canEdit");
                var accountId = r.Query("accountId");
                var mode = BusinessModes.Resolve(r.Query("mode"));
                var asOfDate = r.Query("asOfDate");
                if (string.IsNullOrEmpty(accountId))
                    return Req.Error("Account ID is required", 400);
                var account = (await LiquidFunds.AccountsAsync(r.Db, mode, string.IsNullOrEmpty(asOfDate) ? null : asOfDate, accountId, includeInactive: true)).FirstOrDefault();
                if (account is null)
                    return Req.Error("Cash or bank account not found", 404);
                return Req.Json(new Dictionary<string, object?>
                {
                    ["balance"] = account["balance"], ["totalDebit"] = account["totalDebit"], ["totalCredit"] = account["totalCredit"],
                    ["account"] = account.Pick("id", "code", "name", "accountSubType", "isActive"), ["asOfDate"] = asOfDate
                });
            }
            catch (Exception e)
            {
                return CashBankError(e, "GET /api/accounts/balance error: ", "Failed to fetch account balance");
            }
        }));

        api.MapGet("/liquid-funds", Api.Handle(async r =>
        {
            try
            {
                await RequireCashBankAsync(r, "canView", "canCreate", "canEdit");
                var mode = BusinessModes.Resolve(r.Query("mode"));
                var asOfDate = r.Query("asOfDate");
                var snapshot = await LiquidFunds.SnapshotAsync(r.Db, mode, string.IsNullOrEmpty(asOfDate) ? null : asOfDate, includeInactive: true);
                return Req.Json(new Dictionary<string, object?>
                {
                    ["mode"] = mode, ["asOfDate"] = asOfDate, ["cashBalance"] = snapshot.CashBalance, ["bankBalance"] = snapshot.BankBalance,
                    ["liquidBalance"] = snapshot.LiquidBalance, ["accounts"] = snapshot.Accounts
                });
            }
            catch (Exception e)
            {
                return CashBankError(e, "GET /api/liquid-funds error: ", "Failed to fetch liquid-funds snapshot");
            }
        }));

        api.MapPost("/accounts/opening-balance", Api.Handle(async r =>
        {
            try
            {
                var user = await r.RequirePermissionAsync(Resources.CashBankLedger, "canCreate");
                var b = await r.BodyAsync();
                var mode = BusinessModes.Resolve(b.Str("mode"));
                var accountId = b.Get("accountId");
                if (!JsValue.Truthy(accountId) || !b.Has("amount") || !b.Truthy("date"))
                    return Req.Error("Account, Amount, and Date are required", 400);
                var amount = Js.Number(b.Get("amount"));
                var journal = await r.Db.TransactionAsync(async db =>
                {
                    var created = await AccountOpeningBalance.CreateAsync(db, JsValue.ToStr(accountId), amount, b.Get("date"), b.Get("notes"), user.Id, mode);
                    await Audit.LogAsync(db, user.Id, "CREATE", "AccountOpeningBalance", created.Journal.Str("id"), null, new Dictionary<string, object?>
                    {
                        ["journalNumber"] = created.Journal.Str("journalNumber"), ["accountId"] = accountId, ["amount"] = amount, ["date"] = b.Get("date")
                    }, mode);
                    return created.Journal;
                });
                return Req.Json(journal, 201);
            }
            catch (Exception e)
            {
                Console.Error.WriteLine("Opening balance error: " + e.Message);
                if (e is AccountOpeningBalanceError)
                    return Req.Error(e.Message, 400);
                return CashBankError(e, null, "Failed to record opening balance");
            }
        }));

        api.MapGet("/accounts/opening-balance/{id}", Api.Handle(async (r, id) =>
        {
            try
            {
                await RequireCashBankAsync(r, "canView", "canEdit");
                var mode = BusinessModes.Resolve(r.Query("mode"));
                var existing = await r.Db.TransactionAsync(db => AccountOpeningBalance.GetAsync(db, id, mode));
                if (existing is null)
                    return Req.Error("Opening balance not found", 404);
                return Req.Json(new Dictionary<string, object?>
                {
                    ["id"] = existing.Journal.Str("id"), ["journalNumber"] = existing.Journal.Str("journalNumber"), ["date"] = existing.Journal["date"],
                    ["accountId"] = existing.Account.Str("id"), ["amount"] = existing.Amount, ["notes"] = existing.Notes, ["mode"] = mode
                });
            }
            catch (Exception e)
            {
                Console.Error.WriteLine("Fetch opening balance error: " + e.Message);
                if (e is AccountOpeningBalanceError)
                    return Req.Error(e.Message, 400);
                return CashBankError(e, null, "Failed to fetch opening balance");
            }
        }));

        api.MapPut("/accounts/opening-balance/{id}", Api.Handle(async (r, id) =>
        {
            try
            {
                var user = await RequireCashBankAsync(r, "canEdit");
                var b = await r.BodyAsync();
                var mode = BusinessModes.Resolve(b.Str("mode"));
                var amount = Js.Number(b.Get("amount"));
                if (!b.Truthy("accountId") || !Js.IsFinite(amount) || !b.Truthy("date"))
                    return Req.Error("Account, amount, and date are required", 400);
                var result = await r.Db.TransactionAsync(async db =>
                {
                    var updated = await AccountOpeningBalance.UpdateAsync(db, id, JsValue.ToStr(b.Get("accountId")), amount, b.Get("date"), b.Get("notes"), user.Id, mode);
                    await Audit.LogAsync(db, user.Id, "UPDATE", "AccountOpeningBalance", id, updated["previous"], updated["current"], mode);
                    return updated;
                });
                return Req.Json(result);
            }
            catch (Exception e)
            {
                Console.Error.WriteLine("Update opening balance error: " + e.Message);
                if (e is AccountOpeningBalanceError)
                    return Req.Error(e.Message, e.Message == "Opening balance record not found" ? 404 : 400);
                return CashBankError(e, null, "Failed to update opening balance");
            }
        }));
    }

    private static async Task IncludePartiesAsync(Db db, List<Row> rows)
    {
        await db.IncludeOneAsync(rows, "vendor", "Vendor", "vendorId");
        await db.IncludeOneAsync(rows, "customer", "Customer", "customerId");
        await db.IncludeOneAsync(rows, "expense", "Expense", "expenseId");
    }

    /// <summary>Session required, plus any of the given cash_bank_ledger actions.</summary>
    internal static async Task<SessionUser> RequireCashBankAsync(Req r, params string[] actions)
    {
        var user = await r.SessionAsync() ?? throw new ErpError("Unauthorized");
        return actions.Any(a => Access.Has(user, Resources.CashBankLedger, a)) ? user : throw new ErpError("Forbidden");
    }

    internal static IResult CashBankError(Exception e, string? log, string fallback)
    {
        if (e.Message == "Unauthorized")
            return Req.Error("Unauthorized", 401);
        if (e.Message == "Forbidden")
            return Req.Error(e.Message, 403);
        if (log is not null)
            Console.Error.WriteLine(log + e.Message);
        return Req.Error(Api.PrismaMessage(e, fallback), 500);
    }
}
