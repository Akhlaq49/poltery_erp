using Poultry.Api.Http;
using Poultry.Domain;
using Poultry.Infrastructure.Database;
using Poultry.Infrastructure.Erp;

/// <summary>app/api/b2c-sale, app/api/b2c-sale/[id], app/api/b2c-sale/check-stock</summary>
internal static class SaleController
{
    private static readonly string[] EditableInvoiceStatuses = ["DRAFT", "PENDING_FBR", "FBR_REJECTED"];

    public static void Map(RouteGroupBuilder api)
    {
        api.MapGet("/b2c-sale", Api.Handle(async r =>
        {
            try
            {
                await r.RequirePermissionAsync(Resources.B2CSale, "canView");
                var suffix = r.Query("suffix");
                var mode = BusinessModes.Resolve(r.Query("mode"));
                if (string.IsNullOrEmpty(suffix))
                {
                    var all = await r.Db.QueryAsync(
                        """SELECT * FROM "B2CSale" WHERE "isArchived" = FALSE AND mode = @mode ORDER BY "saleDate" DESC, "createdAt" DESC""", new { mode });
                    await IncludeDocumentAsync(r.Db, all);
                    return Req.Json(all);
                }
                var matches = await r.Db.QueryAsync(
                    """SELECT * FROM "B2CSale" WHERE id LIKE @pattern AND mode = @mode AND "isArchived" = FALSE""",
                    new { pattern = "%" + Numbers.EscapeLike(suffix), mode });
                if (matches.Count == 0)
                    return Req.Error("Not found", 404);
                await IncludeDocumentAsync(r.Db, matches);
                var k = matches[0];
                var payment = k["payment"] as Row;
                return Req.Json(new Dictionary<string, object?>
                {
                    ["id"] = k["id"], ["saleDate"] = k["saleDate"], ["customerId"] = k["customerId"], ["vehicleId"] = k["vehicleId"],
                    ["weightKg"] = k.Num("weightKg"), ["ratePerKg"] = k.Num("ratePerKg"), ["totalAmount"] = k.Num("totalAmount"), ["notes"] = k["notes"],
                    ["receivedAmount"] = payment?.Num("amount") ?? 0, ["paymentMethod"] = payment?["paymentMethod"],
                    ["depositAccountId"] = payment?["accountId"], ["chequeNumber"] = payment?["chequeNumber"],
                    ["chequeBank"] = payment?["chequeBank"], ["chequeClearDate"] = payment?["chequeClearDate"],
                    ["onlineReference"] = payment?["onlineReference"]
                });
            }
            catch (Exception e)
            {
                Console.Error.WriteLine("GET Sale error: " + e.Message);
                return Req.Error(Api.PrismaMessage(e, "Failed to fetch sale"), 500);
            }
        }));

        api.MapGet("/b2c-sale/check-stock", Api.Handle(async r =>
        {
            try
            {
                await r.RequirePermissionAsync(Resources.B2CSale, "canView");
                var mode = BusinessModes.Resolve(r.Query("mode"));
                var date = r.Query("date");
                var exclude = r.Query("excludeSaleId") is { Length: > 0 } x ? x : null;
                var day = !string.IsNullOrEmpty(date) ? Dates.ParseLocalDate(date) : Dates.UtcNow;
                var stock = await r.Db.TransactionAsync(db => InventoryService.AvailableStockAsync(db, mode, day, exclude));
                return Req.Json(new { availableStock = stock });
            }
            catch (Exception e)
            {
                Console.Error.WriteLine("Stock check error: " + e.Message);
                return Req.Error(Api.PrismaMessage(e, "Failed to check stock"), 500);
            }
        }));

        api.MapPost("/b2c-sale", Api.Handle(async r =>
        {
            try
            {
                var user = await r.RequirePermissionAsync(Resources.B2CSale, "canCreate");
                var b = await r.BodyAsync();
                var mode = BusinessModes.Resolve(b.Str("mode"));
                var saleDate = InventoryService.ParseRequiredDate(b.Get("saleDate"), "Sale date");
                var customerId = PurchaseController.TrimOrNull(b.Get("customerId"));
                var vehicleId = PurchaseController.TrimOrNull(b.Get("vehicleId"));
                var weight = Js.Number(b.Get("weightKg"));
                var rate = Js.Number(b.Get("ratePerKg"));
                var received = PurchaseController.IsBlank(b.Get("receivedAmount")) ? 0 : Js.Number(b.Get("receivedAmount"));
                var notes = PurchaseController.TrimOrNull(b.Get("notes")) ?? "";
                var method = JsValue.Truthy(b.Get("paymentMethod")) ? b.Get("paymentMethod") : "CASH";
                var accountId = PurchaseController.TrimOrNull(b.Get("depositAccountId"));
                var isCheque = Equals(method, "CHEQUE");
                var chequeNumber = isCheque ? PurchaseController.TrimOrNull(b.Get("chequeNumber")) : null;
                var chequeBank = isCheque ? PurchaseController.TrimOrNull(b.Get("chequeBank")) : null;
                var chequeClearDate = isCheque && JsValue.Truthy(b.Get("chequeClearDate")) ? b.Get("chequeClearDate") : null;
                var onlineReference = Equals(method, "ONLINE") ? PurchaseController.TrimOrNull(b.Get("onlineReference")) : null;

                if (customerId is null)
                    throw new InventoryValidationError("Customer is required");
                if (!Js.IsFinite(weight) || weight <= 0)
                    throw new InventoryValidationError("Weight must be greater than zero");
                if (!Js.IsFinite(rate) || rate <= 0)
                    throw new InventoryValidationError("Rate per KG must be greater than zero");
                var total = Rounding.Total(weight, rate);
                if (!Js.IsFinite(total) || total <= 0)
                    throw new InventoryValidationError("Total amount must be greater than zero");
                if (!Js.IsFinite(received) || received < 0)
                    throw new InventoryValidationError("Received amount is invalid");
                if (received > total)
                    throw new InventoryValidationError("Received amount cannot exceed total amount");

                var created = await r.Db.TransactionAsync(async db =>
                {
                    await InventoryService.EnsureCustomerAsync(db, customerId, mode);
                    await InventoryService.EnsureVehicleAsync(db, vehicleId, mode);
                    var available = await InventoryService.AvailableStockAsync(db, mode, saleDate);
                    if (weight > available)
                        throw new InventoryValidationError($"Insufficient stock. Available: {Js.ToFixed(available, 3)} KG");
                    var accounts = await SaleAccountsAsync(db);
                    var year = Dates.CurrentYear;
                    var saleNumber = await Numbers.GenerateAsync(db, $"INV-{year}", "B2CSale", "saleNumber");
                    var journalNumber = await Numbers.GenerateAsync(db, $"JV-SAL-{year}", "JournalEntry", "journalNumber");
                    var sale = await db.InsertAsync("B2CSale", new Dictionary<string, object?>
                    {
                        ["saleDate"] = saleDate, ["customerId"] = customerId, ["vehicleId"] = vehicleId, ["weightKg"] = Js.Dec(weight),
                        ["ratePerKg"] = Js.Dec(rate), ["totalAmount"] = Js.Dec(total), ["notes"] = notes, ["saleNumber"] = saleNumber,
                        ["mode"] = mode, ["createdById"] = user.Id
                    });
                    await PostSaleAsync(db, sale, accounts, journalNumber, saleDate, customerId, weight, rate, total, notes, mode, user.Id, null, null);
                    if (received > 0)
                    {
                        await CashBankService.CreateCustomerReceiptAsync(db, new CashBankService.PaymentInput
                        {
                            Date = saleDate, PartyId = customerId, Amount = received, PaymentMethod = method, AccountId = accountId,
                            Reference = "", Notes = notes, ChequeNumber = chequeNumber, ChequeBank = chequeBank,
                            ChequeClearDate = chequeClearDate, OnlineReference = onlineReference, Mode = mode, UserId = user.Id,
                            B2CSaleId = sale.Str("id")
                        });
                    }
                    await InventoryService.RecalculateFromAsync(db, mode, saleDate);
                    await SyncFbrInvoiceAsync(db, sale.Str("id"), saleDate, customerId, total, weight, rate, mode);
                    await Audit.LogAsync(db, user.Id, "CREATE", "B2CSale", sale.Str("id"), null, sale, mode);
                    return sale;
                });
                return Req.Json(created, 201);
            }
            catch (InventoryValidationError e)
            {
                return Req.Error(e.Message, 400);
            }
            catch (Exception e)
            {
                Console.Error.WriteLine("Sale creation error: " + e.Message);
                return Req.Error(Api.ErrorMessage(e, "Failed to create sale"), 500);
            }
        }));

        api.MapGet("/b2c-sale/{id}", Api.Handle(async (r, id) =>
        {
            try
            {
                await r.RequirePermissionAsync(Resources.B2CSale, "canView");
                var mode = BusinessModes.Resolve(r.Query("mode"));
                var sale = await r.Db.FirstAsync("""SELECT * FROM "B2CSale" WHERE id = @id AND mode = @mode AND "isArchived" = FALSE LIMIT 1""", new { id, mode });
                if (sale is null)
                    return Req.Error("Sale not found", 404);
                await r.Db.IncludeReverseOneAsync([sale], "payment", "Payment", "b2cSaleId");
                await r.Db.IncludeManyAsync([sale], "ledgerEntries", "LedgerEntry", "b2cSaleId");
                return Req.Json(sale);
            }
            catch (Exception e)
            {
                Console.Error.WriteLine("Fetch sale error: " + e.Message);
                return Req.Error(Api.PrismaMessage(e, "Failed to fetch sale"), 500);
            }
        }));

        api.MapPut("/b2c-sale/{id}", Api.Handle(async (r, id) =>
        {
            try
            {
                var user = await r.RequirePermissionAsync(Resources.B2CSale, "canEdit");
                if (!(user.Permissions.TryGetValue(Resources.B2CSale, out var perm) && perm.CanEdit))
                    return Req.Error("You do not have permission to edit sales", 403);
                var n = await r.BodyAsync();
                var requestMode = BusinessModes.Resolve(r.Query("mode"), n.Str("mode"));
                return Req.Json(await r.Db.TransactionAsync(db => UpdateAsync(db, id, n, requestMode, user.Id)));
            }
            catch (InventoryValidationError e)
            {
                return Req.Error(e.Message, 400);
            }
            catch (Exception e)
            {
                Console.Error.WriteLine("Sale update error: " + e.Message);
                return Req.Error(Api.ErrorMessage(e, "Failed to update sale"), 500);
            }
        }));

        api.MapDelete("/b2c-sale/{id}", Api.Handle(async (r, id) =>
        {
            try
            {
                var user = await r.RequirePermissionAsync(Resources.B2CSale, "canDelete");
                var mode = BusinessModes.Resolve(r.Query("mode"));
                var archived = await r.Db.TransactionAsync(async db =>
                {
                    var sale = await db.FirstAsync("""SELECT * FROM "B2CSale" WHERE id = @id AND mode = @mode AND "isArchived" = FALSE LIMIT 1""", new { id, mode })
                               ?? throw new InventoryValidationError("Sale not found");
                    await ArchiveService.ArchiveB2CSaleAsync(db, id);
                    var invoice = await db.FirstAsync(
                        """SELECT id, status::text AS status FROM "Invoice" WHERE "invoiceNumber" LIKE @pattern AND "isArchived" = FALSE ORDER BY "createdAt" DESC LIMIT 1""",
                        new { pattern = "%" + Numbers.EscapeLike(sale.Str("id")[^Math.Min(8, sale.Str("id").Length)..]) });
                    if (invoice is not null && EditableInvoiceStatuses.Contains(invoice.Str("status")))
                        await db.UpdateByIdAsync("Invoice", invoice.Str("id"), new Dictionary<string, object?> { ["isArchived"] = true });
                    await Audit.LogAsync(db, user.Id, "ARCHIVE", "B2CSale", id, sale, null, sale.Str("mode"));
                    return sale;
                });
                return Req.Json(new { success = true, archivedSale = archived });
            }
            catch (InventoryValidationError e)
            {
                return Req.Error(e.Message, 400);
            }
            catch (Exception e)
            {
                Console.Error.WriteLine("Sale archiving error: " + e.Message);
                return Req.Error(Api.ErrorMessage(e, "Failed to archive sale"), 500);
            }
        }));
    }

    private static async Task IncludeDocumentAsync(Db db, List<Row> rows)
    {
        await db.IncludeOneAsync(rows, "customer", "Customer", "customerId");
        await db.IncludeOneAsync(rows, "vehicle", "Vehicle", "vehicleId");
        await db.IncludeReverseOneAsync(rows, "payment", "Payment", "b2cSaleId");
    }

    private sealed record SaleAccounts(Row Item, Row Ar, Row Revenue, Row Cogs, Row Stock);

    private static async Task<SaleAccounts> SaleAccountsAsync(Db db)
    {
        var item = await InventoryService.EnsureItemAsync(db);
        var ar = await InventoryService.AccountByCodeAsync(db, "1100");
        var revenue = await InventoryService.AccountByCodeAsync(db, "4000");
        var cogs = await InventoryService.AccountByCodeAsync(db, "5000");
        var stock = await InventoryService.InventoryAccountAsync(db);
        if (ar is null || revenue is null || cogs is null || stock is null)
            throw new InventoryValidationError("Required sales accounts (AR, Revenue, COGS, Poultry Stock) are not configured");
        return new SaleAccounts(item, ar, revenue, cogs, stock);
    }

    /// <summary>SALE inventory movement (cost filled by the recalculation), SALE ledger entry, journal Dr AR / Cr Revenue, GL lines.</summary>
    private static async Task PostSaleAsync(Db db, Row sale, SaleAccounts a, string journalNumber, DateTime date, string customerId,
        double weight, double rate, double total, string notes, string mode, string userId, DateTime? movementCreatedAt, DateTime? createdAt)
    {
        var description = notes.Length > 0 ? notes : sale.Str("saleNumber");
        await db.InsertAsync("InventoryTransaction", new Dictionary<string, object?>
        {
            ["itemId"] = a.Item.Str("id"), ["date"] = date, ["type"] = "SALE", ["quantity"] = Js.Dec(-weight), ["unitCost"] = 0m,
            ["totalCost"] = 0m, ["reference"] = journalNumber, ["notes"] = notes, ["mode"] = mode, ["b2cSaleId"] = sale.Str("id"),
            ["isArchived"] = false, ["createdAt"] = movementCreatedAt
        });
        await db.InsertAsync("LedgerEntry", new Dictionary<string, object?>
        {
            ["date"] = date, ["ledgerType"] = "B2C", ["transactionType"] = "SALE", ["customerId"] = customerId, ["reference"] = journalNumber,
            ["weightKg"] = Js.Dec(weight), ["ratePerKg"] = Js.Dec(rate), ["debit"] = 0m, ["credit"] = Js.Dec(total), ["notes"] = notes,
            ["createdById"] = userId, ["b2cSaleId"] = sale.Str("id"), ["mode"] = mode, ["createdAt"] = createdAt
        });
        var journal = await CashBankService.CreateJournalAsync(db, new Dictionary<string, object?>
        {
            ["journalNumber"] = journalNumber, ["journalType"] = "SALES", ["status"] = "APPROVED", ["date"] = date,
            ["reference"] = sale.Str("saleNumber"), ["description"] = description, ["totalDebit"] = Js.Dec(total), ["totalCredit"] = Js.Dec(total),
            ["createdById"] = userId, ["approvedById"] = userId, ["approvedAt"] = Dates.UtcNow, ["mode"] = mode, ["createdAt"] = createdAt
        },
        [
            new() { ["accountId"] = a.Ar.Str("id"), ["lineNumber"] = 1, ["description"] = description, ["debit"] = Js.Dec(total), ["credit"] = 0m, ["customerId"] = customerId },
            new() { ["accountId"] = a.Revenue.Str("id"), ["lineNumber"] = 2, ["description"] = description, ["debit"] = 0m, ["credit"] = Js.Dec(total), ["customerId"] = customerId }
        ]);
        await CashBankService.AddGlEntryAsync(db, a.Ar.Str("id"), date, journal.Str("id"), journalNumber, description, Js.Dec(total), 0m, mode, createdAt, customerId: customerId);
        await CashBankService.AddGlEntryAsync(db, a.Revenue.Str("id"), date, journal.Str("id"), journalNumber, description, 0m, Js.Dec(total), mode, createdAt, customerId: customerId);
    }

    /// <summary>Auto FBR invoice draft for GST-registered customers (helper `t`/`y` in the original routes).</summary>
    private static async Task SyncFbrInvoiceAsync(Db db, string saleId, DateTime saleDate, string customerId, double total, double weight, double rate, string mode)
    {
        var settings = await db.FirstAsync("""SELECT * FROM "SystemSettings" LIMIT 1""");
        var customer = await db.FirstAsync("""SELECT "gstStrn" FROM "Customer" WHERE id = @customerId""", new { customerId });
        var tail = saleId[^Math.Min(8, saleId.Length)..];
        var invoice = await db.FirstAsync(
            """SELECT *, status::text AS status FROM "Invoice" WHERE "invoiceNumber" LIKE @pattern ORDER BY "createdAt" DESC LIMIT 1""",
            new { pattern = "%" + Numbers.EscapeLike(tail) });
        var threshold = settings?.NumN("fbrInvoiceThreshold") is { } t && t != 0 ? t : 0;
        if (settings is null || !settings.Bool("autoFBRInvoice") || string.IsNullOrEmpty(customer?.StrN("gstStrn")) || !(total >= threshold))
        {
            if (invoice is not null && EditableInvoiceStatuses.Contains(invoice.Str("status")))
                await db.UpdateByIdAsync("Invoice", invoice.Str("id"), new Dictionary<string, object?> { ["isArchived"] = true });
            return;
        }
        var taxRate = await db.FirstAsync(
            """
            SELECT * FROM "TaxRate" WHERE "taxType" = 'GST' AND "isActive" = TRUE AND "effectiveFrom" <= @saleDate
              AND ("effectiveTo" IS NULL OR "effectiveTo" >= @saleDate)
            ORDER BY "effectiveFrom" DESC LIMIT 1
            """, new { saleDate });
        var rateFraction = taxRate is not null ? taxRate.Num("rate") / 100 : 0.17;
        var subtotal = total / (1 + rateFraction);
        var tax = subtotal * rateFraction;
        var line = new Dictionary<string, object?>
        {
            ["lineNumber"] = 1, ["description"] = $"Poultry Sale - {Js.Str(weight)}kg @ PKR {Js.Str(rate)}/kg", ["quantity"] = Js.Dec(weight),
            ["unitPrice"] = Js.Dec(rate), ["amount"] = Js.Dec(total)
        };
        if (invoice is not null)
        {
            if (EditableInvoiceStatuses.Contains(invoice.Str("status")))
            {
                await db.UpdateByIdAsync("Invoice", invoice.Str("id"), new Dictionary<string, object?>
                {
                    ["customerId"] = customerId, ["invoiceDate"] = saleDate, ["status"] = "PENDING_FBR", ["taxRateId"] = taxRate?.StrN("id"),
                    ["subtotal"] = Js.Dec(subtotal), ["taxAmount"] = Js.Dec(tax), ["totalAmount"] = Js.Dec(total), ["isArchived"] = false, ["mode"] = mode
                });
                await db.ExecAsync("""DELETE FROM "InvoiceLine" WHERE "invoiceId" = @id""", new { id = invoice.Str("id") });
                line["invoiceId"] = invoice.Str("id");
                await db.InsertAsync("InvoiceLine", line);
            }
            return;
        }
        var created = await db.InsertAsync("Invoice", new Dictionary<string, object?>
        {
            ["invoiceNumber"] = $"INV-{Dates.CurrentYear}-{tail}", ["customerId"] = customerId, ["invoiceDate"] = saleDate,
            ["status"] = "PENDING_FBR", ["taxRateId"] = taxRate?.StrN("id"), ["subtotal"] = Js.Dec(subtotal), ["taxAmount"] = Js.Dec(tax),
            ["totalAmount"] = Js.Dec(total), ["mode"] = mode
        });
        line["invoiceId"] = created.Str("id");
        await db.InsertAsync("InvoiceLine", line);
    }

    private static async Task<Row> UpdateAsync(Db db, string id, JsObject n, string requestMode, string userId)
    {
        var sale = await db.FirstAsync("""SELECT * FROM "B2CSale" WHERE id = @id AND mode = @requestMode AND "isArchived" = FALSE LIMIT 1""", new { id, requestMode })
                   ?? throw new InventoryValidationError("Sale not found in current mode");
        await db.IncludeReverseOneAsync([sale], "payment", "Payment", "b2cSaleId");
        await db.IncludeManyAsync([sale], "ledgerEntries", "LedgerEntry", "b2cSaleId");
        await db.IncludeManyAsync([sale], "inventoryTransactions", "InventoryTransaction", "b2cSaleId", "\"isArchived\" = FALSE", null, null, "id, \"createdAt\"");
        var payment = sale["payment"] as Row;
        var ledgerEntries = (List<Row>)sale["ledgerEntries"]!;
        var movements = (List<Row>)sale["inventoryTransactions"]!;

        var currentReceived = payment?.Num("amount") is { } amt && amt != 0 ? amt : 0;
        var customerId = n.Has("customerId") ? PurchaseController.TrimOrNull(n.Get("customerId")) : sale.StrN("customerId");
        var vehicleId = n.Has("vehicleId") ? PurchaseController.TrimOrNull(n.Get("vehicleId")) : sale.StrN("vehicleId");
        var weight = PurchaseController.IsBlank(n.Get("weightKg")) ? sale.Num("weightKg") : Js.Number(n.Get("weightKg"));
        var rate = PurchaseController.IsBlank(n.Get("ratePerKg")) ? sale.Num("ratePerKg") : Js.Number(n.Get("ratePerKg"));
        var total = Rounding.Changed(weight, rate, sale.Num("weightKg"), sale.Num("ratePerKg")) ? Rounding.Total(weight, rate) : sale.Num("totalAmount");
        var received = PurchaseController.IsBlank(n.Get("receivedAmount")) ? currentReceived : Js.Number(n.Get("receivedAmount"));
        var notes = n.Has("notes") ? PurchaseController.TrimOrNull(n.Get("notes")) ?? "" : sale.StrN("notes") ?? "";
        object method = n.Has("paymentMethod") ? (JsValue.Truthy(n.Get("paymentMethod")) ? n.Get("paymentMethod")! : "CASH") : (payment?.StrN("paymentMethod") is { Length: > 0 } pm ? pm : "CASH");
        var accountId = n.Has("depositAccountId") ? PurchaseController.TrimOrNull(n.Get("depositAccountId")) : payment?.StrN("accountId") is { Length: > 0 } pa ? pa : null;
        var isCheque = Equals(method, "CHEQUE");
        var chequeNumber = isCheque ? (n.Has("chequeNumber") ? PurchaseController.TrimOrNull(n.Get("chequeNumber")) : PurchaseController.NullIfEmpty(payment?.StrN("chequeNumber"))) : null;
        var chequeBank = isCheque ? (n.Has("chequeBank") ? PurchaseController.TrimOrNull(n.Get("chequeBank")) : PurchaseController.NullIfEmpty(payment?.StrN("chequeBank"))) : null;
        object? chequeClearDate = isCheque ? (n.Has("chequeClearDate") ? (JsValue.Truthy(n.Get("chequeClearDate")) ? n.Get("chequeClearDate") : null) : payment?.DateN("chequeClearDate")) : null;
        var onlineReference = Equals(method, "ONLINE") ? (n.Has("onlineReference") ? PurchaseController.TrimOrNull(n.Get("onlineReference")) : PurchaseController.NullIfEmpty(payment?.StrN("onlineReference"))) : null;

        if (string.IsNullOrEmpty(customerId))
            throw new InventoryValidationError("Customer is required");
        if (!Js.IsFinite(weight) || weight <= 0)
            throw new InventoryValidationError("Weight must be greater than zero");
        if (!Js.IsFinite(rate) || rate <= 0)
            throw new InventoryValidationError("Rate per KG must be greater than zero");
        if (!Js.IsFinite(total) || total <= 0)
            throw new InventoryValidationError("Total amount must be greater than zero");
        if (!Js.IsFinite(received) || received < 0)
            throw new InventoryValidationError("Received amount is invalid");
        if (received > total)
            throw new InventoryValidationError("Received amount cannot exceed total amount");

        var paymentId = payment?.StrN("id");
        var linkedManual = ledgerEntries.Where(l => !l.Bool("isArchived") && l.Str("transactionType") == "RECEIPT" && l.StrN("paymentId") is { Length: > 0 } && l.StrN("paymentId") != paymentId).ToList();
        var ownReceipts = ledgerEntries.Where(l => !l.Bool("isArchived") && l.Str("transactionType") == "RECEIPT" && (l.StrN("paymentId") == paymentId || string.IsNullOrEmpty(l.StrN("paymentId")))).ToList();
        if (sale.Str("customerId") != customerId && linkedManual.Count > 0)
            throw new InventoryValidationError("This sale already has linked manual receipts. Update or remove those receipts before changing the customer.");
        var linkedTotal = linkedManual.Aggregate(0d, (acc, l) => acc + l.Num("debit"));
        if (received + linkedTotal > total + 0.01)
            throw new InventoryValidationError($"The updated sale total cannot be lower than the linked receipts already recorded against this sale. Linked receipts total: PKR {Js.ToFixed(linkedTotal, 2)}");

        var mode = sale.Str("mode");
        var newDate = JsValue.Truthy(n.Get("saleDate")) ? InventoryService.ParseRequiredDate(n.Get("saleDate"), "Sale date") : sale.Date("saleDate");
        var oldDate = sale.Date("saleDate");
        var recalcFrom = newDate < oldDate ? newDate : oldDate;
        await InventoryService.EnsureCustomerAsync(db, customerId, mode);
        await InventoryService.EnsureVehicleAsync(db, vehicleId, mode);
        var available = Js.Round3(Math.Max(0, await InventoryService.AvailableStockAsync(db, mode, newDate, sale.Str("id"))));
        if (weight > available)
            throw new InventoryValidationError($"Insufficient stock. Available: {Js.ToFixed(available, 3)} KG");
        var accounts = await SaleAccountsAsync(db);

        var saleLedger = ledgerEntries.FirstOrDefault(l => l.Str("transactionType") == "SALE");
        var receiptLedger = ledgerEntries.FirstOrDefault(l => l.Str("transactionType") == "RECEIPT" && l.StrN("paymentId") == paymentId);
        var ownLedgerIds = ownReceipts.Select(l => l.Str("id")).ToList();
        var paymentIds = ownReceipts.Select(l => l.StrN("paymentId")).Append(paymentId).Where(x => !string.IsNullOrEmpty(x)).Distinct().Select(x => x!).ToArray();
        var references = ownReceipts.Select(l => l.StrN("reference")).Where(x => !string.IsNullOrEmpty(x)).Distinct().ToList();
        var movement = movements.FirstOrDefault();
        var createdAt = saleLedger?.DateN("createdAt") ?? movement?.DateN("createdAt") ?? Dates.UtcNow;

        if (payment?.StrN("journalEntryId") is { } paymentJournalId)
            await PurchaseController.DeleteJournalAsync(db, paymentJournalId);
        else if (payment?.StrN("reference") is { Length: > 0 } paymentReference)
            await PurchaseController.DeleteJournalByNumberAsync(db, paymentReference);
        foreach (var reference in references)
            if (reference != payment?.StrN("reference"))
                await PurchaseController.DeleteJournalByNumberAsync(db, reference);
        await PurchaseController.DeleteJournalByNumberAsync(db, saleLedger?.StrN("reference"));
        if (saleLedger is not null)
            ownLedgerIds.Insert(0, saleLedger.Str("id"));
        if (ownLedgerIds.Count > 0)
            await db.ExecAsync("""DELETE FROM "LedgerEntry" WHERE id = ANY(@ids)""", new { ids = ownLedgerIds.ToArray() });
        if (paymentIds.Length > 0)
            await db.ExecAsync("""DELETE FROM "Payment" WHERE id = ANY(@paymentIds)""", new { paymentIds });
        await db.ExecAsync(
            saleLedger?.StrN("reference") is { Length: > 0 }
                ? """DELETE FROM "InventoryTransaction" WHERE "b2cSaleId" = @id OR reference = @reference"""
                : """DELETE FROM "InventoryTransaction" WHERE "b2cSaleId" = @id""",
            new { id, reference = saleLedger?.StrN("reference") ?? "" });

        var updated = await db.UpdateByIdAsync("B2CSale", sale.Str("id"), new Dictionary<string, object?>
        {
            ["saleDate"] = newDate, ["customerId"] = customerId, ["vehicleId"] = vehicleId, ["weightKg"] = Js.Dec(weight),
            ["ratePerKg"] = Js.Dec(rate), ["totalAmount"] = Js.Dec(total), ["notes"] = notes
        }) ?? throw new RecordMissingException();
        var journalNumber = await Numbers.GenerateAsync(db, $"JV-SAL-{Dates.CurrentYear}", "JournalEntry", "journalNumber");
        await PostSaleAsync(db, updated, accounts, journalNumber, newDate, customerId, weight, rate, total, notes, mode, userId,
            movement?.DateN("createdAt") ?? saleLedger?.DateN("createdAt") ?? Dates.UtcNow, createdAt);
        if (received > 0)
        {
            await CashBankService.CreateCustomerReceiptAsync(db, new CashBankService.PaymentInput
            {
                Date = newDate, PartyId = customerId, Amount = received, PaymentMethod = method, AccountId = accountId, Reference = "",
                Notes = notes, ChequeNumber = chequeNumber, ChequeBank = chequeBank, ChequeClearDate = chequeClearDate,
                OnlineReference = onlineReference, Mode = mode, UserId = userId, B2CSaleId = updated.Str("id"),
                CreatedAt = receiptLedger?.DateN("createdAt") ?? createdAt,
                AllowInactiveAccountId = accountId is not null && accountId == payment?.StrN("accountId") ? payment!.StrN("accountId") : null
            });
        }
        await InventoryService.RecalculateFromAsync(db, mode, recalcFrom);
        await SyncFbrInvoiceAsync(db, updated.Str("id"), newDate, customerId, total, weight, rate, mode);
        await Audit.LogAsync(db, userId, "UPDATE", "B2CSale", updated.Str("id"), sale, updated, mode);
        return updated;
    }
}
