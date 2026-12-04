using Poultry.Api.Http;
using Poultry.Domain;
using Poultry.Infrastructure.Database;
using Poultry.Infrastructure.Erp;

/// <summary>app/api/payments/{customer,vendor}, app/api/payments/{customer,vendor}/[id], app/api/payments/transactions</summary>
internal static class PaymentsController
{
    /// <summary>Error with an explicit HTTP status (class `x` in the original routes).</summary>
    private sealed class StatusError(string message, int status) : Exception(message)
    {
        public int Status { get; } = status;
    }

    private sealed record Spec(
        bool Vendor, string PartyField, string AccountField, string LinkField, string LedgerType, string JournalType,
        string ControlCode, string Entity, string Noun, string NounCap, string NumberPrefix, string LinkedType, string StandaloneType)
    {
        public PaymentAllocation.Party Party => Vendor ? PaymentAllocation.Vendor : PaymentAllocation.Customer;
    }

    private static readonly Spec CustomerSpec = new(false, "customerId", "depositAccountId", "b2cSaleId", "RECEIPT", "CASH_RECEIPT",
        "1100", "CustomerReceipt", "receipt", "Receipt", "RCPT", "CUSTOMER_RECEIPT", "STANDALONE_CUSTOMER_RECEIPT");

    private static readonly Spec VendorSpec = new(true, "vendorId", "accountId", "b2cPurchaseId", "PAYMENT", "CASH_DISBURSEMENT",
        "2100", "VendorPayment", "payment", "Payment", "PAY", "VENDOR_PAYMENT", "STANDALONE_VENDOR_PAYMENT");

    public static void Map(RouteGroupBuilder api)
    {
        foreach (var (path, spec) in new[] { ("customer", CustomerSpec), ("vendor", VendorSpec) })
        {
            api.MapPost($"/payments/{path}", Api.Handle(r => CreateAsync(r, spec)));
            api.MapPut($"/payments/{path}", Api.Handle(r => UpdateAsync(r, spec)));
            api.MapGet($"/payments/{path}/{{id}}", Api.Handle(async (r, id) =>
            {
                try
                {
                    await r.RequirePermissionAsync(Resources.Ledger, "canView");
                    var mode = BusinessModes.Resolve(r.Query("mode"));
                    var result = await DetailAsync(r.Db, spec, id, mode);
                    return result is null ? Req.Error("Payment not found", 404) : Req.Json(result);
                }
                catch (Exception e)
                {
                    Console.Error.WriteLine($"Fetch {(spec.Vendor ? "vendor" : "customer")} payment error: " + e.Message);
                    return Req.Error(Api.PrismaMessage(e, "Failed to fetch payment"), 500);
                }
            }));
        }

        api.MapGet("/payments/transactions", Api.Handle(async r =>
        {
            try
            {
                await r.RequirePermissionAsync(Resources.Ledger, "canView");
                var type = r.Query("type");
                var personId = r.Query("personId");
                var query = r.Query("query") ?? "";
                var mode = BusinessModes.Resolve(r.Query("mode"));
                var exclude = r.Query("excludePaymentId") is { Length: > 0 } x ? x : null;
                if (type is not ("VENDOR" or "CUSTOMER"))
                    return Req.Error("A valid payment type is required", 400);
                if (string.IsNullOrEmpty(personId))
                    return Req.Json(new { items = Array.Empty<object>() });
                var items = await r.Db.TransactionAsync(db => PaymentAllocation.OutstandingAsync(db,
                    type == "VENDOR" ? PaymentAllocation.Vendor : PaymentAllocation.Customer, personId, mode, query, exclude));
                return Req.Json(new { items });
            }
            catch (Exception e)
            {
                Console.Error.WriteLine("Payment transaction lookup error: " + e.Message);
                return Req.Error(Api.PrismaMessage(e, "Failed to fetch linked transactions"), 500);
            }
        }));
    }

    private static string? TrimOrNull(object? value) => PurchaseController.TrimOrNull(value);

    private static IResult MapError(Exception e, Spec spec, string fallback)
    {
        Console.Error.WriteLine($"{(spec.Vendor ? "Vendor payment" : "Customer receipt")} error: " + e.Message);
        return e switch
        {
            StatusError s => Req.Error(s.Message, s.Status),
            InventoryValidationError v => Req.Error(v.Message, 400),
            _ when e.Message == "Unauthorized" => Req.Error(e.Message, 401),
            _ when e.Message == "Forbidden" => Req.Error(e.Message, 403),
            _ => Req.Error(Api.PrismaMessage(e, fallback), 500)
        };
    }

    private static async Task<IResult> CreateAsync(Req r, Spec spec)
    {
        try
        {
            var user = await r.RequirePermissionAsync(Resources.Ledger, "canCreate");
            var b = await r.BodyAsync();
            var date = b.Get("date");
            var partyId = TrimOrNull(b.Get(spec.PartyField));
            var transactionId = TrimOrNull(b.Get("transactionId"));
            var amount = Js.Number(b.Get("amount"));
            var method = JsValue.Truthy(b.Get("paymentMethod")) ? b.Get("paymentMethod") : "CASH";
            var accountId = TrimOrNull(b.Get(spec.AccountField));
            var notes = TrimOrNull(b.Get("notes")) ?? "";
            var isCheque = Equals(method, "CHEQUE");
            var chequeNumber = isCheque ? TrimOrNull(b.Get("chequeNumber")) : null;
            var chequeBank = isCheque ? TrimOrNull(b.Get("chequeBank")) : null;
            var chequeClearDate = isCheque && JsValue.Truthy(b.Get("chequeClearDate")) ? b.Get("chequeClearDate") : null;
            var onlineReference = Equals(method, "ONLINE") ? TrimOrNull(b.Get("onlineReference")) : null;
            var mode = BusinessModes.Resolve(b.Str("mode"));
            var absolute = Math.Abs(amount);
            if (partyId is null || !JsValue.Truthy(date) || !Js.IsFinite(amount))
                return Req.Error($"Date, {(spec.Vendor ? "vendor" : "customer")}, and amount are required", 400);
            if (Math.Abs(amount) < 0.005)
                return Req.Error("Amount cannot be zero", 400);

            var payment = await r.Db.TransactionAsync(async db =>
            {
                if (spec.Vendor)
                    await InventoryService.EnsureVendorAsync(db, partyId, mode);
                else
                    await InventoryService.EnsureCustomerAsync(db, partyId, mode);
                if (transactionId is not null)
                    await PaymentAllocation.ValidateAsync(db, spec.Party, transactionId, partyId, mode, absolute);
                var input = new CashBankService.PaymentInput
                {
                    Date = date, PartyId = partyId, Amount = absolute, PaymentMethod = method, AccountId = accountId, Notes = notes,
                    ChequeNumber = chequeNumber, ChequeBank = chequeBank, ChequeClearDate = chequeClearDate, OnlineReference = onlineReference,
                    Mode = mode, UserId = user.Id, TransactionLinkMode = transactionId is not null ? "ledgerOnly" : "direct"
                };
                if (spec.Vendor)
                {
                    input.B2CPurchaseId = transactionId;
                    return await CashBankService.CreateVendorPaymentAsync(db, input);
                }
                input.B2CSaleId = transactionId;
                return await CashBankService.CreateCustomerReceiptAsync(db, input);
            });
            return Req.Json(payment, 201);
        }
        catch (Exception e)
        {
            return MapError(e, spec, $"Failed to process {spec.Noun}");
        }
    }

    private sealed record Located(Row? Payment, Row LedgerEntry, Row? Journal);

    /// <summary>Finds the payment, its first ledger entry and its journal (helper `u` in the original route).</summary>
    private static async Task<Located?> LocateAsync(Db db, Spec spec, string id, string mode)
    {
        async Task<Row?> JournalFor(Row? payment, Row? ledger)
        {
            if (payment?["journalEntry"] is Row existing)
                return existing;
            var reference = payment?.StrN("reference") is { Length: > 0 } pr ? pr : ledger?.StrN("reference") is { Length: > 0 } lr ? lr : null;
            if (reference is null)
                return null;
            var journal = await db.FirstAsync(
                $"""SELECT * FROM "JournalEntry" WHERE "journalNumber" = @reference AND "journalType" = '{spec.JournalType}' AND mode = @mode AND "isArchived" = FALSE LIMIT 1""",
                new { reference, mode });
            if (journal is not null)
                await db.IncludeManyAsync([journal], "lines", "JournalLine", "journalId", "\"isArchived\" = FALSE", columns: "\"accountId\"");
            return journal;
        }

        async Task IncludePaymentJournal(Row payment)
        {
            await db.IncludeOneAsync([payment], "journalEntry", "JournalEntry", "journalEntryId");
            if (payment["journalEntry"] is Row j)
                await db.IncludeManyAsync([j], "lines", "JournalLine", "journalId", "\"isArchived\" = FALSE", columns: "\"accountId\"");
        }

        var payment = await db.FirstAsync("""SELECT * FROM "Payment" WHERE id = @id AND mode = @mode AND "isArchived" = FALSE LIMIT 1""", new { id, mode });
        if (payment is not null)
        {
            await IncludePaymentJournal(payment);
            var ledger = await db.FirstAsync(
                $"""SELECT * FROM "LedgerEntry" WHERE "paymentId" = @pid AND "isArchived" = FALSE AND "transactionType" = '{spec.LedgerType}' ORDER BY "createdAt" ASC LIMIT 1""",
                new { pid = payment.Str("id") });
            ledger ??= await db.FirstAsync(
                $"""SELECT * FROM "LedgerEntry" WHERE "paymentId" = @pid AND mode = @mode AND "isArchived" = FALSE AND "transactionType" = '{spec.LedgerType}' ORDER BY "createdAt" ASC LIMIT 1""",
                new { pid = payment.Str("id"), mode });
            if (ledger is not null)
                return new Located(payment, ledger, await JournalFor(payment, ledger));
        }
        var entry = await db.FirstAsync(
            $"""SELECT * FROM "LedgerEntry" WHERE id = @id AND mode = @mode AND "isArchived" = FALSE AND "transactionType" = '{spec.LedgerType}' LIMIT 1""",
            new { id, mode });
        if (entry is null)
            return null;
        Row? linkedPayment = null;
        if (entry.StrN("paymentId") is { } paymentId)
        {
            linkedPayment = await db.FirstAsync("""SELECT * FROM "Payment" WHERE id = @paymentId""", new { paymentId });
            if (linkedPayment is not null)
                await IncludePaymentJournal(linkedPayment);
        }
        return new Located(linkedPayment, entry, await JournalFor(linkedPayment, entry));
    }

    private static async Task<IResult> UpdateAsync(Req r, Spec spec)
    {
        try
        {
            var user = await r.RequirePermissionAsync(Resources.Ledger, "canEdit");
            var b = await r.BodyAsync();
            var requestMode = BusinessModes.Resolve(r.Query("mode"), b.Str("mode"));
            var id = TrimOrNull(b.Get("id"));
            var date = b.Get("date");
            var partyId = TrimOrNull(b.Get(spec.PartyField));
            var transactionId = TrimOrNull(b.Get("transactionId"));
            var amount = Js.Number(b.Get("amount"));
            var methodValue = JsValue.Truthy(b.Get("paymentMethod")) ? b.Get("paymentMethod") : "CASH";
            var accountId = TrimOrNull(b.Get(spec.AccountField));
            var notes = TrimOrNull(b.Get("notes")) ?? "";
            var isCheque = Equals(methodValue, "CHEQUE");
            var chequeNumber = isCheque ? TrimOrNull(b.Get("chequeNumber")) : null;
            var chequeBank = isCheque ? TrimOrNull(b.Get("chequeBank")) : null;
            var chequeClearDate = isCheque && JsValue.Truthy(b.Get("chequeClearDate")) ? b.Get("chequeClearDate") : null;
            var onlineReference = Equals(methodValue, "ONLINE") ? TrimOrNull(b.Get("onlineReference")) : null;
            var absolute = Math.Abs(amount);
            var isZero = Math.Abs(amount) < 0.005;
            if (id is null || partyId is null || !Js.IsFinite(amount))
                return Req.Error($"{spec.NounCap} ID, {(spec.Vendor ? "vendor" : "customer")}, and amount are required", 400);

            var result = await r.Db.TransactionAsync<object>(async db =>
            {
                var located = await LocateAsync(db, spec, id, requestMode) ?? throw new StatusError($"{spec.NounCap} record not found", 404);
                var (payment, entry, journal) = located;
                if (journal is null)
                    throw new StatusError("Linked journal entry could not be found", 409);
                var mode = entry.Str("mode");
                var newDate = JsValue.Truthy(date) ? Dates.ParseLocalDate(date) : entry.Date("date");
                var oldAmount = Math.Max(Math.Abs(entry.Num("debit")), Math.Abs(entry.Num("credit")));
                var affected = new List<string?> { entry.StrN("accountId") ?? "", payment?.StrN("accountId") ?? "" };
                affected.AddRange(((List<Row>)journal["lines"]!).Select(l => l.StrN("accountId")));
                var oldValue = new Dictionary<string, object?>
                {
                    ["paymentId"] = payment?.StrN("id"), [spec.PartyField] = entry[spec.PartyField], ["amount"] = oldAmount,
                    ["date"] = entry["date"], [spec.LinkField] = entry[spec.LinkField]
                };

                if (isZero)
                {
                    await db.ExecAsync("""DELETE FROM "GeneralLedgerEntry" WHERE "journalId" = @id""", new { id = journal.Str("id") });
                    await db.ExecAsync("""DELETE FROM "JournalLine" WHERE "journalId" = @id""", new { id = journal.Str("id") });
                    await db.ExecAsync(
                        $"""DELETE FROM "LedgerEntry" WHERE mode = @mode AND "transactionType" = '{spec.LedgerType}' AND "isArchived" = FALSE AND (id = @entryId {(payment is not null ? "OR \"paymentId\" = @paymentId" : "")})""",
                        new { mode, entryId = entry.Str("id"), paymentId = payment?.StrN("id") ?? "" });
                    if (payment is not null && await db.ExecAsync("""DELETE FROM "Payment" WHERE id = @id""", new { id = payment.Str("id") }) == 0)
                        throw new RecordMissingException();
                    if (await db.ExecAsync("""DELETE FROM "JournalEntry" WHERE id = @id""", new { id = journal.Str("id") }) == 0)
                        throw new RecordMissingException();
                    await GlBalance.RebuildAsync(db, affected.Where(a => !string.IsNullOrEmpty(a)), mode);
                    await Audit.LogAsync(db, user.Id, "UPDATE", spec.Entity, payment?.StrN("id") ?? entry.Str("id"), oldValue,
                        new Dictionary<string, object?> { [spec.PartyField] = partyId, ["amount"] = 0, ["date"] = newDate, [spec.LinkField] = null, ["removed"] = true },
                        mode);
                    return new Dictionary<string, object?> { ["id"] = payment?.StrN("id") ?? entry.Str("id"), ["deleted"] = true };
                }

                var method = PaymentMethods.Normalize(methodValue);
                var existingAccount = payment?.StrN("accountId") is { Length: > 0 } pa ? pa : entry.StrN("accountId");
                var account = await CashBankService.ResolveSettlementAccountAsync(db, method, accountId,
                    accountId is not null && accountId == existingAccount ? existingAccount : null);
                if (spec.Vendor)
                    await InventoryService.EnsureVendorAsync(db, partyId, mode);
                else
                    await InventoryService.EnsureCustomerAsync(db, partyId, mode);
                var directLink = payment?.StrN(spec.LinkField) is { Length: > 0 } dl ? dl : null;
                var link = transactionId;
                if (directLink is not null)
                {
                    if (link is not null && link != directLink)
                        throw new InventoryValidationError(spec.Vendor
                            ? "This payment is managed by its linked purchase and cannot be reassigned here"
                            : "This receipt is managed by its linked sale and cannot be reassigned here");
                    link = directLink;
                }
                if (link is not null)
                    await PaymentAllocation.ValidateAsync(db, spec.Party, link, partyId, mode, absolute, payment?.StrN("id"));
                affected.Add(account.Str("id"));
                var control = await InventoryService.AccountByCodeAsync(db, spec.ControlCode)
                              ?? throw new Exception(spec.Vendor ? "Accounts payable account is not configured" : "Accounts receivable account is not configured");
                affected.Add(control.Str("id"));
                var amountDec = Js.Dec(absolute);
                var clearDate = Dates.ParseLocalDateOrNull(chequeClearDate);

                var updatedEntry = await db.UpdateByIdAsync("LedgerEntry", entry.Str("id"), new Dictionary<string, object?>
                {
                    ["date"] = newDate, [spec.PartyField] = partyId, ["reference"] = journal.Str("journalNumber"),
                    ["debit"] = spec.Vendor ? 0m : amountDec, ["credit"] = spec.Vendor ? amountDec : 0m, ["paymentMethod"] = method,
                    ["chequeNumber"] = chequeNumber, ["chequeBank"] = chequeBank, ["chequeClearDate"] = clearDate,
                    ["onlineRef"] = onlineReference, ["notes"] = notes, ["accountId"] = account.Str("id"), [spec.LinkField] = link
                }) ?? throw new RecordMissingException();
                await db.UpdateByIdAsync("JournalEntry", journal.Str("id"), new Dictionary<string, object?>
                {
                    ["date"] = newDate, ["description"] = notes.Length > 0 ? notes : journal.StrN("description") ?? "",
                    ["totalDebit"] = amountDec, ["totalCredit"] = amountDec, ["mode"] = mode
                });
                await db.ExecAsync("""DELETE FROM "JournalLine" WHERE "journalId" = @id""", new { id = journal.Str("id") });
                await db.ExecAsync("""DELETE FROM "GeneralLedgerEntry" WHERE "journalId" = @id""", new { id = journal.Str("id") });
                var (debitAccount, creditAccount) = spec.Vendor ? (control.Str("id"), account.Str("id")) : (account.Str("id"), control.Str("id"));
                foreach (var (acc, line, debit, credit) in new[] { (debitAccount, 1, amountDec, 0m), (creditAccount, 2, 0m, amountDec) })
                {
                    await db.InsertAsync("JournalLine", new Dictionary<string, object?>
                    {
                        ["journalId"] = journal.Str("id"), ["accountId"] = acc, ["lineNumber"] = line, ["description"] = notes,
                        ["debit"] = debit, ["credit"] = credit, [spec.PartyField] = partyId
                    });
                }
                await CashBankService.AddGlEntryAsync(db, debitAccount, newDate, journal.Str("id"), journal.Str("journalNumber"), notes, amountDec, 0m, mode,
                    journal.Date("createdAt"), vendorId: spec.Vendor ? partyId : null, customerId: spec.Vendor ? null : partyId);
                await CashBankService.AddGlEntryAsync(db, creditAccount, newDate, journal.Str("id"), journal.Str("journalNumber"), notes, 0m, amountDec, mode,
                    journal.Date("createdAt"), vendorId: spec.Vendor ? partyId : null, customerId: spec.Vendor ? null : partyId);

                var paymentData = new Dictionary<string, object?>
                {
                    ["paymentDate"] = newDate, ["type"] = link is not null ? spec.LinkedType : spec.StandaloneType, ["amount"] = amountDec,
                    ["paymentMethod"] = method, ["accountId"] = account.Str("id"), ["chequeNumber"] = chequeNumber, ["chequeBank"] = chequeBank,
                    ["chequeClearDate"] = clearDate, ["onlineReference"] = onlineReference, ["reference"] = journal.Str("journalNumber"),
                    ["notes"] = notes, [spec.PartyField] = partyId, [spec.LinkField] = directLink is not null ? link : null, ["mode"] = mode
                };
                if (payment is not null)
                {
                    await db.UpdateByIdAsync("Payment", payment.Str("id"), paymentData);
                    await db.UpdateByIdAsync("LedgerEntry", entry.Str("id"), new Dictionary<string, object?> { ["paymentId"] = payment.Str("id") });
                }
                else
                {
                    paymentData["paymentNumber"] = await Numbers.GenerateAsync(db, $"{spec.NumberPrefix}-{Dates.CurrentYear}", "Payment", "paymentNumber");
                    paymentData["journalEntryId"] = journal.Str("id");
                    paymentData["createdById"] = user.Id;
                    paymentData["createdAt"] = entry.Date("createdAt");
                    var created = await db.InsertAsync("Payment", paymentData);
                    await db.UpdateByIdAsync("LedgerEntry", entry.Str("id"), new Dictionary<string, object?> { ["paymentId"] = created.Str("id") });
                }
                await GlBalance.RebuildAsync(db, affected.Where(a => !string.IsNullOrEmpty(a)), mode);
                await Audit.LogAsync(db, user.Id, "UPDATE", spec.Entity, payment?.StrN("id") ?? entry.Str("id"), oldValue,
                    new Dictionary<string, object?> { [spec.PartyField] = partyId, ["amount"] = absolute, ["date"] = newDate, [spec.LinkField] = link },
                    mode);
                return updatedEntry;
            });
            return Req.Json(result);
        }
        catch (Exception e)
        {
            return MapError(e, spec, $"Failed to update {spec.Noun}");
        }
    }

    /// <summary>GET /api/payments/{party}/[id] (helper `n` in the original route).</summary>
    private static async Task<Dictionary<string, object?>?> DetailAsync(Db db, Spec spec, string id, string mode)
    {
        var payment = await db.FirstAsync("""SELECT * FROM "Payment" WHERE id = @id AND mode = @mode AND "isArchived" = FALSE LIMIT 1""", new { id, mode });
        if (payment is not null)
        {
            var ledger = await db.QueryAsync(
                $"""
                SELECT id, date, reference, notes, "paymentMethod", "chequeNumber", "chequeBank", "chequeClearDate", "onlineRef", "accountId",
                       "{spec.PartyField}", "{spec.LinkField}", "createdAt", mode
                FROM "LedgerEntry" WHERE "paymentId" = @id AND "isArchived" = FALSE AND "transactionType" = '{spec.LedgerType}' ORDER BY "createdAt" ASC LIMIT 1
                """, new { id = payment.Str("id") });
            var first = ledger.FirstOrDefault();
            var direct = payment.StrN(spec.LinkField) is { Length: > 0 } d ? d : null;
            var transactionId = direct ?? (first?.StrN(spec.LinkField) is { Length: > 0 } l ? l : null);
            var linked = transactionId is null ? null : await db.TransactionAsync(tx => PaymentAllocation.SummaryAsync(tx, spec.Party, transactionId,
                payment.StrN(spec.PartyField) is { Length: > 0 } p ? p : first?.StrN(spec.PartyField) ?? "", mode, payment.Str("id")));
            var result = new Dictionary<string, object?>(payment) { ["ledgerEntries"] = ledger };
            result["amount"] = Math.Abs(payment.Num("amount"));
            result["paymentId"] = payment.Str("id");
            result["partyType"] = spec.Vendor ? "VENDOR" : "CUSTOMER";
            result["transactionId"] = transactionId;
            result["transactionLinkKind"] = direct is not null ? "direct" : transactionId is not null ? "ledger" : "standalone";
            result["linkedTransaction"] = linked;
            return result;
        }
        var entry = await db.FirstAsync(
            $"""SELECT * FROM "LedgerEntry" WHERE id = @id AND mode = @mode AND "isArchived" = FALSE AND "transactionType" = '{spec.LedgerType}' LIMIT 1""",
            new { id, mode });
        if (entry is null)
            return null;
        if (entry.StrN("paymentId") is { } paymentId && await db.FirstAsync("""SELECT id FROM "Payment" WHERE id = @paymentId""", new { paymentId }) is not null)
            return await DetailAsync(db, spec, paymentId, mode);
        var link = entry.StrN(spec.LinkField) is { Length: > 0 } x ? x : null;
        var summary = link is null ? null : await db.TransactionAsync(tx => PaymentAllocation.SummaryAsync(tx, spec.Party, link, entry.StrN(spec.PartyField) ?? "", mode));
        return new Dictionary<string, object?>
        {
            ["id"] = entry.Str("id"), ["paymentId"] = null,
            ["amount"] = Math.Max(Math.Abs(entry.Num("debit")), Math.Abs(entry.Num("credit"))),
            ["paymentDate"] = entry["date"], ["paymentMethod"] = entry.StrN("paymentMethod") is { Length: > 0 } m ? m : "CASH",
            ["accountId"] = entry["accountId"], ["reference"] = entry["reference"], ["notes"] = entry["notes"],
            ["chequeNumber"] = entry["chequeNumber"], ["chequeBank"] = entry["chequeBank"], ["chequeClearDate"] = entry["chequeClearDate"],
            ["onlineReference"] = entry["onlineRef"], [spec.PartyField] = entry[spec.PartyField], ["mode"] = entry["mode"],
            ["createdAt"] = entry["createdAt"], ["partyType"] = spec.Vendor ? "VENDOR" : "CUSTOMER", ["transactionId"] = link,
            ["transactionLinkKind"] = link is not null ? "ledger" : "standalone", ["linkedTransaction"] = summary
        };
    }
}
