using Poultry.Api.Http;
using Poultry.Domain;
using Poultry.Infrastructure.Database;
using Poultry.Infrastructure.Erp;

/// <summary>app/api/b2c-purchase and app/api/b2c-purchase/[id]</summary>
internal static class PurchaseController
{
    public static void Map(RouteGroupBuilder api)
    {
        api.MapGet("/b2c-purchase", Api.Handle(async r =>
        {
            try
            {
                await r.RequirePermissionAsync(Resources.B2CPurchase, "canView");
                var suffix = r.Query("suffix");
                var mode = BusinessModes.Resolve(r.Query("mode"));
                if (string.IsNullOrEmpty(suffix))
                {
                    var all = await r.Db.QueryAsync(
                        """SELECT * FROM "B2CPurchase" WHERE "isArchived" = FALSE AND mode = @mode ORDER BY "purchaseDate" DESC, "createdAt" DESC""", new { mode });
                    await IncludeDocumentAsync(r.Db, all);
                    return Req.Json(all);
                }
                var matches = await r.Db.QueryAsync(
                    """SELECT * FROM "B2CPurchase" WHERE id LIKE @pattern AND mode = @mode AND "isArchived" = FALSE""",
                    new { pattern = "%" + Numbers.EscapeLike(suffix), mode });
                if (matches.Count == 0)
                    return Req.Error("Not found", 404);
                await IncludeDocumentAsync(r.Db, matches);
                var k = matches[0];
                var payment = k["payment"] as Row;
                return Req.Json(new Dictionary<string, object?>
                {
                    ["id"] = k["id"], ["purchaseDate"] = k["purchaseDate"], ["vendorId"] = k["vendorId"], ["vehicleId"] = k["vehicleId"],
                    ["weightKg"] = k.Num("weightKg"), ["ratePerKg"] = k.Num("ratePerKg"), ["totalCost"] = k.Num("totalCost"), ["notes"] = k["notes"],
                    ["paidAmount"] = payment?.Num("amount") ?? 0, ["paymentMethod"] = payment?["paymentMethod"],
                    ["paymentAccountId"] = payment?["accountId"], ["chequeNumber"] = payment?["chequeNumber"],
                    ["chequeBank"] = payment?["chequeBank"], ["chequeClearDate"] = payment?["chequeClearDate"],
                    ["onlineReference"] = payment?["onlineReference"]
                });
            }
            catch (Exception e)
            {
                Console.Error.WriteLine("GET Purchase error: " + e.Message);
                return Req.Error(Api.PrismaMessage(e, "Failed to fetch purchase"), 500);
            }
        }));

        api.MapPost("/b2c-purchase", Api.Handle(async r =>
        {
            try
            {
                var user = await r.RequirePermissionAsync(Resources.B2CPurchase, "canCreate");
                var b = await r.BodyAsync();
                var mode = BusinessModes.Resolve(b.Str("mode"));
                var purchaseDate = InventoryService.ParseRequiredDate(b.Get("purchaseDate"), "Purchase date");
                var vendorId = TrimOrNull(b.Get("vendorId"));
                var vehicleId = TrimOrNull(b.Get("vehicleId"));
                var weight = Js.Number(b.Get("weightKg"));
                var rate = Js.Number(b.Get("ratePerKg"));
                var paid = IsBlank(b.Get("paidAmount")) ? 0 : Js.Number(b.Get("paidAmount"));
                var notes = TrimOrNull(b.Get("notes")) ?? "";
                var method = JsValue.Truthy(b.Get("paymentMethod")) ? b.Get("paymentMethod") : "CASH";
                var accountId = TrimOrNull(b.Get("paymentAccountId"));
                var isCheque = Equals(method, "CHEQUE");
                var chequeNumber = isCheque ? TrimOrNull(b.Get("chequeNumber")) : null;
                var chequeBank = isCheque ? TrimOrNull(b.Get("chequeBank")) : null;
                var chequeClearDate = isCheque && JsValue.Truthy(b.Get("chequeClearDate")) ? b.Get("chequeClearDate") : null;
                var onlineReference = Equals(method, "ONLINE") ? TrimOrNull(b.Get("onlineReference")) : null;

                if (vendorId is null)
                    throw new InventoryValidationError("Vendor is required");
                if (!Js.IsFinite(weight) || weight <= 0)
                    throw new InventoryValidationError("Weight must be greater than zero");
                if (!Js.IsFinite(rate) || rate <= 0)
                    throw new InventoryValidationError("Rate per KG must be greater than zero");
                var total = Rounding.Total(weight, rate);
                if (!Js.IsFinite(total) || total <= 0)
                    throw new InventoryValidationError("Total cost must be greater than zero");
                if (!Js.IsFinite(paid) || paid < 0)
                    throw new InventoryValidationError("Paid amount is invalid");
                if (paid > total)
                    throw new InventoryValidationError("Payment amount cannot exceed total cost");

                var year = Dates.CurrentYear;
                var purchaseNumber = await Numbers.GenerateAsync(r.Db, $"PUR-{year}", "B2CPurchase", "purchaseNumber");
                var journalNumber = await Numbers.GenerateAsync(r.Db, $"JV-PUR-{year}", "JournalEntry", "journalNumber");
                var created = await r.Db.TransactionAsync(async db =>
                {
                    await InventoryService.EnsureVendorAsync(db, vendorId, mode);
                    await InventoryService.EnsureVehicleAsync(db, vehicleId, mode);
                    var item = await InventoryService.EnsureItemAsync(db);
                    var stock = await InventoryService.InventoryAccountAsync(db);
                    var ap = await InventoryService.AccountByCodeAsync(db, "2100");
                    if (stock is null || ap is null)
                        throw new InventoryValidationError("Required purchase accounts (Poultry Stock and Accounts Payable) are not configured");
                    var purchase = await db.InsertAsync("B2CPurchase", new Dictionary<string, object?>
                    {
                        ["purchaseDate"] = purchaseDate, ["vendorId"] = vendorId, ["vehicleId"] = vehicleId,
                        ["weightKg"] = Js.Dec(weight), ["ratePerKg"] = Js.Dec(rate), ["totalCost"] = Js.Dec(total), ["notes"] = notes,
                        ["purchaseNumber"] = purchaseNumber, ["mode"] = mode, ["createdById"] = user.Id
                    });
                    await PostPurchaseAsync(db, purchase, item, stock, ap, journalNumber, purchaseDate, vendorId, weight, rate, total, notes, mode, user.Id, null, null);
                    if (paid > 0)
                    {
                        await CashBankService.CreateVendorPaymentAsync(db, new CashBankService.PaymentInput
                        {
                            Date = purchaseDate, PartyId = vendorId, Amount = paid, PaymentMethod = method, AccountId = accountId,
                            ChequeNumber = chequeNumber, ChequeBank = chequeBank, ChequeClearDate = chequeClearDate,
                            OnlineReference = onlineReference, Notes = notes, Mode = mode, UserId = user.Id, B2CPurchaseId = purchase.Str("id")
                        });
                    }
                    await InventoryService.RecalculateFromAsync(db, mode, purchaseDate);
                    await Audit.LogAsync(db, user.Id, "CREATE", "B2CPurchase", purchase.Str("id"), null, purchase, mode);
                    return purchase;
                });
                return Req.Json(created, 201);
            }
            catch (InventoryValidationError e)
            {
                return Req.Error(e.Message, 400);
            }
            catch (Exception e)
            {
                Console.Error.WriteLine("Purchase creation error: " + e.Message);
                return Req.Error(Api.ErrorMessage(e, "Failed to create purchase"), 500);
            }
        }));

        api.MapGet("/b2c-purchase/{id}", Api.Handle(async (r, id) =>
        {
            try
            {
                await r.RequirePermissionAsync(Resources.B2CPurchase, "canView");
                var mode = BusinessModes.Resolve(r.Query("mode"));
                var purchase = await r.Db.FirstAsync("""SELECT * FROM "B2CPurchase" WHERE id = @id AND mode = @mode AND "isArchived" = FALSE LIMIT 1""", new { id, mode });
                if (purchase is null)
                    return Req.Error("Purchase not found", 404);
                await r.Db.IncludeReverseOneAsync([purchase], "payment", "Payment", "b2cPurchaseId");
                await r.Db.IncludeManyAsync([purchase], "ledgerEntries", "LedgerEntry", "b2cPurchaseId");
                return Req.Json(purchase);
            }
            catch (Exception e)
            {
                Console.Error.WriteLine("Fetch purchase error: " + e.Message);
                return Req.Error(Api.PrismaMessage(e, "Failed to fetch purchase"), 500);
            }
        }));

        api.MapPut("/b2c-purchase/{id}", Api.Handle(async (r, id) =>
        {
            try
            {
                var user = await r.RequirePermissionAsync(Resources.B2CPurchase, "canEdit");
                if (!(user.Permissions.TryGetValue(Resources.B2CPurchase, out var perm) && perm.CanEdit))
                    return Req.Error("You do not have permission to edit purchases", 403);
                var n = await r.BodyAsync();
                var requestMode = BusinessModes.Resolve(r.Query("mode"), n.Str("mode"));
                var updated = await r.Db.TransactionAsync(db => UpdateAsync(db, id, n, requestMode, user.Id));
                return Req.Json(updated);
            }
            catch (InventoryValidationError e)
            {
                return Req.Error(e.Message, 400);
            }
            catch (Exception e)
            {
                Console.Error.WriteLine("Purchase update error: " + e.Message);
                return Req.Error(Api.ErrorMessage(e, "Failed to update purchase"), 500);
            }
        }));

        api.MapDelete("/b2c-purchase/{id}", Api.Handle(async (r, id) =>
        {
            try
            {
                var user = await r.RequirePermissionAsync(Resources.B2CPurchase, "canDelete");
                var mode = BusinessModes.Resolve(r.Query("mode"));
                var archived = await r.Db.TransactionAsync(async db =>
                {
                    var purchase = await db.FirstAsync("""SELECT * FROM "B2CPurchase" WHERE id = @id AND mode = @mode AND "isArchived" = FALSE LIMIT 1""", new { id, mode })
                                   ?? throw new InventoryValidationError("Purchase not found");
                    await ArchiveService.ArchiveB2CPurchaseAsync(db, id);
                    await Audit.LogAsync(db, user.Id, "ARCHIVE", "B2CPurchase", id, purchase, null, purchase.Str("mode"));
                    return purchase;
                });
                return Req.Json(new { success = true, archivedPurchase = archived });
            }
            catch (InventoryValidationError e)
            {
                return Req.Error(e.Message, 400);
            }
            catch (Exception e)
            {
                Console.Error.WriteLine("Purchase archiving error: " + e.Message);
                return Req.Error(Api.ErrorMessage(e, "Failed to archive purchase"), 500);
            }
        }));
    }

    private static async Task IncludeDocumentAsync(Db db, List<Row> rows)
    {
        await db.IncludeOneAsync(rows, "vendor", "Vendor", "vendorId");
        await db.IncludeOneAsync(rows, "vehicle", "Vehicle", "vehicleId");
        await db.IncludeReverseOneAsync(rows, "payment", "Payment", "b2cPurchaseId");
    }

    /// <summary>Inventory movement, PURCHASE ledger entry, journal (Dr Poultry Stock / Cr AP) and GL lines.</summary>
    private static async Task PostPurchaseAsync(Db db, Row purchase, Row item, Row stock, Row ap, string journalNumber, DateTime date,
        string vendorId, double weight, double rate, double total, string notes, string mode, string userId,
        DateTime? movementCreatedAt, DateTime? createdAt)
    {
        var description = notes.Length > 0 ? notes : purchase.Str("purchaseNumber");
        await db.InsertAsync("InventoryTransaction", new Dictionary<string, object?>
        {
            ["itemId"] = item.Str("id"), ["date"] = date, ["type"] = "PURCHASE", ["quantity"] = Js.Dec(weight),
            ["unitCost"] = Js.Dec(rate), ["totalCost"] = Js.Dec(total), ["reference"] = journalNumber, ["notes"] = notes,
            ["mode"] = mode, ["b2cPurchaseId"] = purchase.Str("id"), ["isArchived"] = false, ["createdAt"] = movementCreatedAt
        });
        await db.InsertAsync("LedgerEntry", new Dictionary<string, object?>
        {
            ["date"] = date, ["ledgerType"] = "B2C", ["transactionType"] = "PURCHASE", ["vendorId"] = vendorId,
            ["reference"] = journalNumber, ["weightKg"] = Js.Dec(weight), ["ratePerKg"] = Js.Dec(rate), ["debit"] = Js.Dec(total),
            ["credit"] = 0m, ["notes"] = notes, ["createdById"] = userId, ["b2cPurchaseId"] = purchase.Str("id"), ["mode"] = mode,
            ["createdAt"] = createdAt
        });
        var journal = await CashBankService.CreateJournalAsync(db, new Dictionary<string, object?>
        {
            ["journalNumber"] = journalNumber, ["journalType"] = "PURCHASE", ["status"] = "APPROVED", ["date"] = date,
            ["reference"] = purchase.Str("purchaseNumber"), ["description"] = description, ["totalDebit"] = Js.Dec(total),
            ["totalCredit"] = Js.Dec(total), ["createdById"] = userId, ["approvedById"] = userId, ["approvedAt"] = Dates.UtcNow,
            ["mode"] = mode, ["createdAt"] = createdAt
        },
        [
            new() { ["accountId"] = stock.Str("id"), ["lineNumber"] = 1, ["description"] = description, ["debit"] = Js.Dec(total), ["credit"] = 0m, ["vendorId"] = vendorId },
            new() { ["accountId"] = ap.Str("id"), ["lineNumber"] = 2, ["description"] = description, ["debit"] = 0m, ["credit"] = Js.Dec(total), ["vendorId"] = vendorId }
        ]);
        await CashBankService.AddGlEntryAsync(db, stock.Str("id"), date, journal.Str("id"), journalNumber, description, Js.Dec(total), 0m, mode, createdAt, vendorId: vendorId);
        await CashBankService.AddGlEntryAsync(db, ap.Str("id"), date, journal.Str("id"), journalNumber, description, 0m, Js.Dec(total), mode, createdAt, vendorId: vendorId);
    }

    /// <summary>Deletes a journal (GL rows, lines, entry) by journal number — helper `w` in the original route.</summary>
    internal static async Task DeleteJournalByNumberAsync(Db db, string? journalNumber)
    {
        if (string.IsNullOrEmpty(journalNumber))
            return;
        var journalId = await db.ScalarAsync<string>("""SELECT id FROM "JournalEntry" WHERE "journalNumber" = @journalNumber""", new { journalNumber });
        if (journalId is not null)
            await DeleteJournalAsync(db, journalId);
    }

    internal static async Task DeleteJournalAsync(Db db, string journalId)
    {
        await db.ExecAsync("""DELETE FROM "GeneralLedgerEntry" WHERE "journalId" = @journalId""", new { journalId });
        await db.ExecAsync("""DELETE FROM "JournalLine" WHERE "journalId" = @journalId""", new { journalId });
        if (await db.ExecAsync("""DELETE FROM "JournalEntry" WHERE id = @journalId""", new { journalId }) == 0)
            throw new RecordMissingException();
    }

    private static async Task<Row> UpdateAsync(Db db, string id, JsObject n, string requestMode, string userId)
    {
        var purchase = await db.FirstAsync("""SELECT * FROM "B2CPurchase" WHERE id = @id AND mode = @requestMode AND "isArchived" = FALSE LIMIT 1""", new { id, requestMode })
                       ?? throw new InventoryValidationError("Purchase not found in current mode");
        await db.IncludeReverseOneAsync([purchase], "payment", "Payment", "b2cPurchaseId");
        await db.IncludeManyAsync([purchase], "ledgerEntries", "LedgerEntry", "b2cPurchaseId");
        await db.IncludeManyAsync([purchase], "inventoryTransactions", "InventoryTransaction", "b2cPurchaseId", "\"isArchived\" = FALSE", null, null, "id, \"createdAt\"");
        var payment = purchase["payment"] as Row;
        var ledgerEntries = (List<Row>)purchase["ledgerEntries"]!;
        var movements = (List<Row>)purchase["inventoryTransactions"]!;

        var currentPaid = payment?.Num("amount") is { } amt && amt != 0 ? amt : 0;
        var vendorId = n.Has("vendorId") ? TrimOrNull(n.Get("vendorId")) : purchase.StrN("vendorId");
        var vehicleId = n.Has("vehicleId") ? TrimOrNull(n.Get("vehicleId")) : purchase.StrN("vehicleId");
        var weight = IsBlank(n.Get("weightKg")) ? purchase.Num("weightKg") : Js.Number(n.Get("weightKg"));
        var rate = IsBlank(n.Get("ratePerKg")) ? purchase.Num("ratePerKg") : Js.Number(n.Get("ratePerKg"));
        var total = Rounding.Changed(weight, rate, purchase.Num("weightKg"), purchase.Num("ratePerKg")) ? Rounding.Total(weight, rate) : purchase.Num("totalCost");
        var paid = IsBlank(n.Get("paidAmount")) ? currentPaid : Js.Number(n.Get("paidAmount"));
        var notes = n.Has("notes") ? TrimOrNull(n.Get("notes")) ?? "" : purchase.StrN("notes") ?? "";
        object method = n.Has("paymentMethod") ? (JsValue.Truthy(n.Get("paymentMethod")) ? n.Get("paymentMethod")! : "CASH") : (payment?.StrN("paymentMethod") is { Length: > 0 } pm ? pm : "CASH");
        var accountId = n.Has("paymentAccountId") ? TrimOrNull(n.Get("paymentAccountId")) : payment?.StrN("accountId") is { Length: > 0 } pa ? pa : null;
        var isCheque = Equals(method, "CHEQUE");
        var chequeNumber = isCheque ? (n.Has("chequeNumber") ? TrimOrNull(n.Get("chequeNumber")) : NullIfEmpty(payment?.StrN("chequeNumber"))) : null;
        var chequeBank = isCheque ? (n.Has("chequeBank") ? TrimOrNull(n.Get("chequeBank")) : NullIfEmpty(payment?.StrN("chequeBank"))) : null;
        object? chequeClearDate = isCheque ? (n.Has("chequeClearDate") ? (JsValue.Truthy(n.Get("chequeClearDate")) ? n.Get("chequeClearDate") : null) : payment?.DateN("chequeClearDate")) : null;
        var onlineReference = Equals(method, "ONLINE") ? (n.Has("onlineReference") ? TrimOrNull(n.Get("onlineReference")) : NullIfEmpty(payment?.StrN("onlineReference"))) : null;

        if (string.IsNullOrEmpty(vendorId))
            throw new InventoryValidationError("Vendor is required");
        if (!Js.IsFinite(weight) || weight <= 0)
            throw new InventoryValidationError("Weight must be greater than zero");
        if (!Js.IsFinite(rate) || rate <= 0)
            throw new InventoryValidationError("Rate per KG must be greater than zero");
        if (!Js.IsFinite(total) || total <= 0)
            throw new InventoryValidationError("Total cost must be greater than zero");
        if (!Js.IsFinite(paid) || paid < 0)
            throw new InventoryValidationError("Paid amount is invalid");
        if (paid > total)
            throw new InventoryValidationError("Payment amount cannot exceed total cost");

        var paymentId = payment?.StrN("id");
        var linkedManual = ledgerEntries.Where(l => !l.Bool("isArchived") && l.Str("transactionType") == "PAYMENT" && l.StrN("paymentId") is { Length: > 0 } && l.StrN("paymentId") != paymentId).ToList();
        var ownPayments = ledgerEntries.Where(l => !l.Bool("isArchived") && l.Str("transactionType") == "PAYMENT" && (l.StrN("paymentId") == paymentId || string.IsNullOrEmpty(l.StrN("paymentId")))).ToList();
        if (purchase.Str("vendorId") != vendorId && linkedManual.Count > 0)
            throw new InventoryValidationError("This purchase already has linked manual payments. Update or remove those payments before changing the vendor.");
        var linkedTotal = linkedManual.Aggregate(0d, (acc, l) => acc + l.Num("credit"));
        if (paid + linkedTotal > total + 0.01)
            throw new InventoryValidationError($"The updated purchase total cannot be lower than the linked payments already recorded against this purchase. Linked payments total: PKR {Js.ToFixed(linkedTotal, 2)}");

        var mode = purchase.Str("mode");
        var newDate = JsValue.Truthy(n.Get("purchaseDate")) ? InventoryService.ParseRequiredDate(n.Get("purchaseDate"), "Purchase date") : purchase.Date("purchaseDate");
        var oldDate = purchase.Date("purchaseDate");
        var recalcFrom = newDate < oldDate ? newDate : oldDate;
        await InventoryService.EnsureVendorAsync(db, vendorId, mode);
        await InventoryService.EnsureVehicleAsync(db, vehicleId, mode);
        var item = await InventoryService.EnsureItemAsync(db);
        var stock = await InventoryService.InventoryAccountAsync(db);
        var ap = await InventoryService.AccountByCodeAsync(db, "2100");
        if (stock is null || ap is null)
            throw new InventoryValidationError("Required purchase accounts (Poultry Stock and Accounts Payable) are not configured");

        var purchaseLedger = ledgerEntries.FirstOrDefault(l => l.Str("transactionType") == "PURCHASE");
        var paymentLedger = ledgerEntries.FirstOrDefault(l => l.Str("transactionType") == "PAYMENT" && l.StrN("paymentId") == paymentId);
        var ownLedgerIds = ownPayments.Select(l => l.Str("id")).ToArray();
        var paymentIds = ownPayments.Select(l => l.StrN("paymentId")).Append(paymentId).Where(x => !string.IsNullOrEmpty(x)).Distinct().Select(x => x!).ToArray();
        var references = ownPayments.Select(l => l.StrN("reference")).Where(x => !string.IsNullOrEmpty(x)).Distinct().ToList();
        var movement = movements.FirstOrDefault();
        var createdAt = purchaseLedger?.DateN("createdAt") ?? movement?.DateN("createdAt") ?? Dates.UtcNow;

        if (payment?.StrN("journalEntryId") is { } paymentJournalId)
            await DeleteJournalAsync(db, paymentJournalId);
        else if (payment?.StrN("reference") is { Length: > 0 } paymentReference)
            await DeleteJournalByNumberAsync(db, paymentReference);
        foreach (var reference in references)
            if (reference != payment?.StrN("reference"))
                await DeleteJournalByNumberAsync(db, reference);
        await DeleteJournalByNumberAsync(db, purchaseLedger?.StrN("reference"));
        var ledgerToDelete = ownLedgerIds.ToList();
        if (purchaseLedger is not null)
            ledgerToDelete.Add(purchaseLedger.Str("id"));
        if (ledgerToDelete.Count > 0)
            await db.ExecAsync("""DELETE FROM "LedgerEntry" WHERE id = ANY(@ids)""", new { ids = ledgerToDelete.ToArray() });
        else
            await db.ExecAsync("""DELETE FROM "LedgerEntry" WHERE FALSE""");
        if (paymentIds.Length > 0)
            await db.ExecAsync("""DELETE FROM "Payment" WHERE id = ANY(@paymentIds)""", new { paymentIds });
        await db.ExecAsync(
            purchaseLedger?.StrN("reference") is { Length: > 0 }
                ? """DELETE FROM "InventoryTransaction" WHERE "b2cPurchaseId" = @id OR reference = @reference"""
                : """DELETE FROM "InventoryTransaction" WHERE "b2cPurchaseId" = @id""",
            new { id, reference = purchaseLedger?.StrN("reference") ?? "" });

        var updated = await db.UpdateByIdAsync("B2CPurchase", purchase.Str("id"), new Dictionary<string, object?>
        {
            ["purchaseDate"] = newDate, ["vendorId"] = vendorId, ["vehicleId"] = vehicleId, ["weightKg"] = Js.Dec(weight),
            ["ratePerKg"] = Js.Dec(rate), ["totalCost"] = Js.Dec(total), ["notes"] = notes
        }) ?? throw new RecordMissingException();
        var journalNumber = await Numbers.GenerateAsync(db, $"JV-PUR-{Dates.CurrentYear}", "JournalEntry", "journalNumber");
        await PostPurchaseAsync(db, updated, item, stock, ap, journalNumber, newDate, vendorId, weight, rate, total, notes, mode, userId,
            movement?.DateN("createdAt") ?? purchaseLedger?.DateN("createdAt") ?? Dates.UtcNow, createdAt);
        if (paid > 0)
        {
            await CashBankService.CreateVendorPaymentAsync(db, new CashBankService.PaymentInput
            {
                Date = newDate, PartyId = vendorId, Amount = paid, PaymentMethod = method, AccountId = accountId,
                ChequeNumber = chequeNumber, ChequeBank = chequeBank, ChequeClearDate = chequeClearDate,
                OnlineReference = onlineReference, Notes = notes, Mode = mode, UserId = userId, B2CPurchaseId = updated.Str("id"),
                CreatedAt = paymentLedger?.DateN("createdAt") ?? createdAt,
                AllowInactiveAccountId = accountId is not null && accountId == payment?.StrN("accountId") ? payment!.StrN("accountId") : null
            });
        }
        await InventoryService.RecalculateFromAsync(db, mode, recalcFrom);
        await Audit.LogAsync(db, userId, "UPDATE", "B2CPurchase", updated.Str("id"), purchase, updated, mode);
        return updated;
    }

    internal static string? TrimOrNull(object? value) => value is string s && s.Trim() is { Length: > 0 } t ? t : null;
    internal static string? NullIfEmpty(string? value) => string.IsNullOrEmpty(value) ? null : value;
    internal static bool IsBlank(object? value) => value is null or "";
}

/// <summary>lib/accounting/rounding.ts</summary>
internal static class Rounding
{
    /// <summary>Math.round(weight * rate + Number.EPSILON)</summary>
    public static double Total(double weight, double rate) => Js.MathRound(weight * rate + Js.Epsilon);

    /// <summary>|w - oldW| > 0.0005 || |r - oldR| > 0.0005</summary>
    public static bool Changed(double weight, double rate, double oldWeight, double oldRate) =>
        Math.Abs(weight - oldWeight) > 0.0005 || Math.Abs(rate - oldRate) > 0.0005;
}
