using Poultry.Api.Http;
using Poultry.Domain;
using Poultry.Infrastructure.Database;
using Poultry.Infrastructure.Erp;

/// <summary>app/api/expenses and app/api/expenses/[id]</summary>
internal static class ExpenseController
{
    public static void Map(RouteGroupBuilder api)
    {
        api.MapGet("/expenses", Api.Handle(async r =>
        {
            try
            {
                await r.RequirePermissionAsync(Resources.Expenses, "canView");
                var suffix = r.Query("suffix");
                var mode = BusinessModes.Resolve(r.Query("mode"));
                if (string.IsNullOrEmpty(suffix))
                {
                    var all = await r.Db.QueryAsync("""SELECT * FROM "Expense" WHERE "isArchived" = FALSE AND mode = @mode ORDER BY "expenseDate" DESC""", new { mode });
                    await IncludeListAsync(r.Db, all);
                    return Req.Json(all);
                }
                var matches = await r.Db.QueryAsync("""SELECT * FROM "Expense" WHERE id LIKE @pattern AND mode = @mode AND "isArchived" = FALSE""",
                    new { pattern = "%" + Numbers.EscapeLike(suffix), mode });
                if (matches.Count == 0)
                    return Req.Error("Not found", 404);
                await IncludeListAsync(r.Db, matches);
                var k = matches[0];
                var payment = k["payment"] as Row;
                return Req.Json(new Dictionary<string, object?>
                {
                    ["id"] = k["id"], ["expenseDate"] = k["expenseDate"], ["type"] = k["type"], ["amount"] = k.Num("amount"),
                    ["employeeId"] = k["employeeId"], ["paymentMethod"] = k["paymentMethod"], ["accountId"] = payment?["accountId"],
                    ["chequeNumber"] = payment?["chequeNumber"] ?? k["chequeNumber"], ["chequeBank"] = payment?["chequeBank"] ?? k["chequeBank"],
                    ["chequeClearDate"] = payment?["chequeClearDate"] ?? k["chequeClearDate"],
                    ["onlineRef"] = payment?["onlineReference"] ?? k["onlineRef"], ["notes"] = k["notes"], ["vehicles"] = k["vehicles"]
                });
            }
            catch (Exception e)
            {
                Console.Error.WriteLine("GET Expense error: " + e.Message);
                return Req.Error(Api.PrismaMessage(e, "Failed to fetch expense"), 500);
            }
        }));

        api.MapPost("/expenses", Api.Handle(async r =>
        {
            try
            {
                var user = await r.RequirePermissionAsync(Resources.Expenses, "canCreate");
                var b = await r.BodyAsync();
                var input = ExpenseService.Normalize(b, fallbackMode: BusinessModes.Resolve(b.Str("mode")));
                var expenseNumber = await Numbers.GenerateAsync(r.Db, $"EXP-{Dates.CurrentYear}", "Expense", "expenseNumber");
                var created = await r.Db.TransactionAsync(async db =>
                {
                    var (expenseAccount, paymentAccount) = await ExpenseService.ResolveAccountsAsync(db, input);
                    var expense = await db.InsertAsync("Expense", new Dictionary<string, object?>
                    {
                        ["expenseDate"] = input.ExpenseDate, ["expenseNumber"] = expenseNumber, ["entryDate"] = Dates.UtcNow, ["type"] = input.Type,
                        ["amount"] = Js.Dec(input.Amount), ["employeeId"] = input.EmployeeId, ["paymentMethod"] = input.PaymentMethod,
                        ["chequeNumber"] = input.ChequeNumber, ["chequeBank"] = input.ChequeBank, ["chequeClearDate"] = input.ChequeClearDate,
                        ["onlineRef"] = input.OnlineRef, ["notes"] = input.Notes, ["isArchived"] = false, ["mode"] = input.Mode, ["createdById"] = user.Id
                    });
                    foreach (var vehicleId in input.VehicleIds)
                        await db.InsertAsync("ExpenseVehicle", new Dictionary<string, object?> { ["expenseId"] = expense.Str("id"), ["vehicleId"] = vehicleId });
                    await ExpenseService.PostAsync(db, expense.Str("id"), expenseNumber, input, expenseAccount, paymentAccount, user.Id, input.Mode);
                    await Audit.LogAsync(db, user.Id, "CREATE", "Expense", expense.Str("id"), null, expense, input.Mode);
                    return expense;
                });
                return Req.Json(created, 201);
            }
            catch (ExpenseValidationError e)
            {
                return Req.Error(e.Message, 400);
            }
            catch (Exception e)
            {
                Console.Error.WriteLine("POST /api/expenses error: " + e.Message);
                return Req.Error(Api.PrismaMessage(e, "Failed to create expense"), 500);
            }
        }));

        api.MapGet("/expenses/{id}", Api.Handle(async (r, id) =>
        {
            try
            {
                await r.RequirePermissionAsync(Resources.Expenses, "canView");
                var mode = BusinessModes.Resolve(r.Query("mode"));
                var expense = await r.Db.FirstAsync("""SELECT * FROM "Expense" WHERE id = @id AND mode = @mode AND "isArchived" = FALSE LIMIT 1""", new { id, mode });
                if (expense is null)
                    return Req.Error("Expense not found", 404);
                await r.Db.IncludeReverseOneAsync([expense], "payment", "Payment", "expenseId");
                await r.Db.IncludeManyAsync([expense], "ledgerEntries", "LedgerEntry", "expenseId");
                await r.Db.IncludeManyAsync([expense], "vehicles", "ExpenseVehicle", "expenseId");
                return Req.Json(expense);
            }
            catch (Exception e)
            {
                Console.Error.WriteLine("Fetch expense error: " + e.Message);
                return Req.Error(Api.PrismaMessage(e, "Failed to fetch expense"), 500);
            }
        }));

        api.MapPut("/expenses/{id}", Api.Handle(async (r, id) =>
        {
            try
            {
                var user = await r.RequirePermissionAsync(Resources.Expenses, "canEdit");
                var b = await r.BodyAsync();
                var requestMode = BusinessModes.Resolve(r.Query("mode"), b.Str("mode"));
                var existing = await r.Db.FirstAsync("""SELECT * FROM "Expense" WHERE id = @id AND mode = @requestMode AND "isArchived" = FALSE LIMIT 1""", new { id, requestMode });
                if (existing is null)
                    return Req.Error("Expense not found in current mode", 404);
                await IncludePaymentJournalAsync(r.Db, existing);
                await r.Db.IncludeManyAsync([existing], "ledgerEntries", "LedgerEntry", "expenseId");
                var mode = existing.Str("mode");
                var input = ExpenseService.Normalize(b, existing.Date("expenseDate"), mode, allowZeroAmount: true);
                var existingPayment = existing["payment"] as Row;
                input.AllowInactiveAccountId = input.AccountId is not null && input.AccountId == existingPayment?.StrN("accountId") ? existingPayment!.StrN("accountId") : null;
                var updated = await r.Db.TransactionAsync(async db =>
                {
                    var (expenseAccount, paymentAccount) = await ExpenseService.ResolveAccountsAsync(db, input);
                    var previousAccounts = await PreviousAccountsAsync(db, existing);
                    var payment = await db.FirstAsync("""SELECT * FROM "Payment" WHERE "expenseId" = @id AND "isArchived" = FALSE LIMIT 1""", new { id });
                    if (payment?.StrN("journalEntryId") is { } journalId)
                        await PurchaseController.DeleteJournalAsync(db, journalId);
                    else if (payment?.StrN("reference") is { Length: > 0 } reference)
                        await PurchaseController.DeleteJournalByNumberAsync(db, reference);
                    foreach (var entry in await db.QueryAsync("""SELECT * FROM "LedgerEntry" WHERE "expenseId" = @id AND "isArchived" = FALSE""", new { id }))
                    {
                        if (entry.StrN("reference") is { } reference && reference.StartsWith("JV-", StringComparison.Ordinal))
                        {
                            var journal = await db.ScalarAsync<string>("""SELECT id FROM "JournalEntry" WHERE "journalNumber" = @reference""", new { reference });
                            if (journal is not null && journal != payment?.StrN("journalEntryId"))
                                await PurchaseController.DeleteJournalAsync(db, journal);
                        }
                    }
                    await db.ExecAsync("""DELETE FROM "Payment" WHERE "expenseId" = @id""", new { id });
                    await db.ExecAsync("""DELETE FROM "LedgerEntry" WHERE "expenseId" = @id""", new { id });
                    await db.ExecAsync("""DELETE FROM "ExpenseVehicle" WHERE "expenseId" = @id""", new { id });
                    var expense = await db.UpdateByIdAsync("Expense", existing.Str("id"), new Dictionary<string, object?>
                    {
                        ["expenseDate"] = input.ExpenseDate, ["type"] = input.Type, ["amount"] = Js.Dec(input.Amount), ["employeeId"] = input.EmployeeId,
                        ["paymentMethod"] = input.PaymentMethod, ["chequeNumber"] = input.ChequeNumber, ["chequeBank"] = input.ChequeBank,
                        ["chequeClearDate"] = input.ChequeClearDate, ["onlineRef"] = input.OnlineRef, ["notes"] = input.Notes
                    }) ?? throw new RecordMissingException();
                    foreach (var vehicleId in input.VehicleIds)
                        await db.InsertAsync("ExpenseVehicle", new Dictionary<string, object?> { ["expenseId"] = expense.Str("id"), ["vehicleId"] = vehicleId });
                    await ExpenseService.PostAsync(db, expense.Str("id"), expense.Str("expenseNumber"), input, expenseAccount, paymentAccount, user.Id, mode);
                    await GlBalance.RebuildAsync(db, previousAccounts.Concat([expenseAccount.Str("id"), paymentAccount.Str("id")]), mode);
                    await Audit.LogAsync(db, user.Id, "UPDATE", "Expense", expense.Str("id"), existing, expense, mode);
                    return expense;
                });
                return Req.Json(updated);
            }
            catch (ExpenseValidationError e)
            {
                return Req.Error(e.Message, 400);
            }
            catch (Exception e)
            {
                Console.Error.WriteLine("Update expense error: " + e.Message);
                return Req.Error(Api.PrismaMessage(e, "Failed to update expense"), 500);
            }
        }));

        api.MapDelete("/expenses/{id}", Api.Handle(async (r, id) =>
        {
            try
            {
                var user = await r.RequirePermissionAsync(Resources.Expenses, "canDelete");
                var mode = BusinessModes.Resolve(r.Query("mode"));
                var existing = await r.Db.FirstAsync("""SELECT * FROM "Expense" WHERE id = @id AND mode = @mode AND "isArchived" = FALSE LIMIT 1""", new { id, mode });
                if (existing is null)
                    return Req.Error("Expense not found", 404);
                await IncludePaymentJournalAsync(r.Db, existing);
                await r.Db.TransactionAsync(async db =>
                {
                    await ArchiveService.ArchiveExpenseAsync(db, id);
                    await Audit.LogAsync(db, user.Id, "ARCHIVE", "Expense", id, existing, null, existing.Str("mode"));
                });
                return Req.Json(new { success = true });
            }
            catch (ExpenseValidationError e)
            {
                return Req.Error(e.Message, 400);
            }
            catch (Exception e)
            {
                Console.Error.WriteLine("Delete expense error: " + e.Message);
                return Req.Error(Api.PrismaMessage(e, "Failed to delete expense"), 500);
            }
        }));
    }

    private static async Task IncludeListAsync(Db db, List<Row> rows)
    {
        await db.IncludeOneAsync(rows, "employee", "Employee", "employeeId");
        await db.IncludeManyAsync(rows, "vehicles", "ExpenseVehicle", "expenseId");
        var links = rows.SelectMany(r => (List<Row>)r["vehicles"]!).ToList();
        await db.IncludeOneAsync(links, "vehicle", "Vehicle", "vehicleId");
        await db.IncludeReverseOneAsync(rows, "payment", "Payment", "expenseId");
    }

    /// <summary>include: { payment: { include: { journalEntry: { include: { lines: { select: { accountId } } } } } } }</summary>
    private static async Task IncludePaymentJournalAsync(Db db, Row expense)
    {
        await db.IncludeReverseOneAsync([expense], "payment", "Payment", "expenseId");
        if (expense["payment"] is Row payment)
        {
            await db.IncludeOneAsync([payment], "journalEntry", "JournalEntry", "journalEntryId");
            if (payment["journalEntry"] is Row journal)
                await db.IncludeManyAsync([journal], "lines", "JournalLine", "journalId", columns: "\"accountId\"");
        }
    }

    /// <summary>Accounts touched by the expense's current postings (helper `o` in the original route).</summary>
    private static async Task<List<string>> PreviousAccountsAsync(Db db, Row expense)
    {
        var accounts = new List<string>();
        void Add(string? a) { if (a is not null && !accounts.Contains(a)) accounts.Add(a); }
        var payment = expense["payment"] as Row;
        Add(payment?.StrN("accountId"));
        if (payment?["journalEntry"] is Row journal)
            foreach (var line in (List<Row>)journal["lines"]!)
                Add(line.StrN("accountId"));
        var references = (await db.QueryAsync(
                """SELECT reference FROM "LedgerEntry" WHERE "expenseId" = @id AND "isArchived" = FALSE AND reference LIKE 'JV-%'""", new { id = expense.Str("id") }))
            .Select(x => x.StrN("reference")).Where(x => !string.IsNullOrEmpty(x)).Distinct().ToArray();
        if (references.Length > 0)
            foreach (var line in await db.QueryAsync(
                         """SELECT l."accountId" FROM "JournalEntry" j JOIN "JournalLine" l ON l."journalId" = j.id WHERE j."journalNumber" = ANY(@references) AND j."isArchived" = FALSE""",
                         new { references }))
                Add(line.StrN("accountId"));
        foreach (var line in await db.QueryAsync(
                     """
                     SELECT l."accountId" FROM "JournalEntry" j JOIN "JournalLine" l ON l."journalId" = j.id
                     WHERE j."isArchived" = FALSE AND ((CHARINDEX(@id, coalesce(j.reference, '')) > 0 OR (@id = '' AND coalesce(j.reference, '') IS NOT NULL)) OR (CHARINDEX(@number, coalesce(j.reference, '')) > 0 OR (@number = '' AND coalesce(j.reference, '') IS NOT NULL)) OR (CHARINDEX(@number, j.description) > 0 OR (@number = '' AND j.description IS NOT NULL)))
                     """, new { id = expense.Str("id"), number = expense.Str("expenseNumber") }))
            Add(line.StrN("accountId"));
        return accounts;
    }
}
