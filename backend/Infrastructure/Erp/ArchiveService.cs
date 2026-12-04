using Poultry.Infrastructure.Database;

namespace Poultry.Infrastructure.Erp;

/// <summary>ArchiveService (lib/accounting/archive-service.ts): cascading soft-archive and restore.</summary>
public static class ArchiveService
{
    private static Task Set(Db db, string table, string where, object args, bool archived) => db.SetArchivedAsync(table, where, args, archived);

    private static Task<List<string>> Ids(Db db, string sql, object args) =>
        db.QueryAsync(sql, args).ContinueWith(t => t.Result.Select(r => r.Str("id")).ToList());

    public static async Task RebuildJournalAccountBalancesAsync(Db db, string journalId)
    {
        var journal = await db.FirstAsync("""SELECT id, mode FROM "JournalEntry" WHERE id = @journalId""", new { journalId });
        if (journal is null)
            return;
        var accounts = (await db.QueryAsync("""SELECT "accountId" FROM "JournalLine" WHERE "journalId" = @journalId""", new { journalId }))
            .Select(r => r.StrN("accountId")).ToList();
        if (accounts.Count != 0)
            await GlBalance.RebuildAsync(db, accounts, journal.Str("mode"));
    }

    private static async Task JournalsForLineFilterAsync(Db db, string column, string value, bool archive)
    {
        var ids = await Ids(db,
            $"""
            SELECT j.id FROM "JournalEntry" j
            WHERE j."isArchived" = @state AND EXISTS (
                SELECT 1 FROM "JournalLine" l WHERE l."journalId" = j.id AND l."{column}" = @value AND l."isArchived" = @state)
            """, new { state = !archive, value });
        foreach (var id in ids)
        {
            if (archive) await ArchiveJournalAsync(db, id);
            else await RestoreJournalAsync(db, id);
        }
    }

    private static async Task ResidualGlAsync(Db db, string column, string value, string mode, bool archive)
    {
        var accounts = (await db.QueryAsync(
            $"""SELECT "accountId" FROM "GeneralLedgerEntry" WHERE "{column}" = @value AND "isArchived" = @state""",
            new { value, state = !archive })).Select(r => r.StrN("accountId")).ToList();
        await Set(db, "GeneralLedgerEntry", $"\"{column}\" = @value AND \"isArchived\" = @state", new { value, state = !archive }, archive);
        if (accounts.Count > 0)
            await GlBalance.RebuildAsync(db, accounts, mode);
    }

    private static Task TaxLedgerByReferenceAsync(Db db, string id, string? number, bool archive) =>
        number is null
            ? Set(db, "TaxLedger", "(CHARINDEX(@id, reference) > 0 OR (@id = '' AND reference IS NOT NULL))", new { id }, archive)
            : Set(db, "TaxLedger", "((CHARINDEX(@id, reference) > 0 OR (@id = '' AND reference IS NOT NULL)) OR (CHARINDEX(@number, reference) > 0 OR (@number = '' AND reference IS NOT NULL)))", new { id, number }, archive);

    private static async Task JournalsByDocumentAsync(Db db, string id, string number, bool archive)
    {
        var ids = await Ids(db,
            """
            SELECT id FROM "JournalEntry"
            WHERE ((CHARINDEX(@id, coalesce(reference, '')) > 0 OR (@id = '' AND coalesce(reference, '') IS NOT NULL)) OR (CHARINDEX(@number, coalesce(reference, '')) > 0 OR (@number = '' AND coalesce(reference, '') IS NOT NULL)) OR (CHARINDEX(@number, description) > 0 OR (@number = '' AND description IS NOT NULL)))
              AND "isArchived" = @state
            """, new { id, number, state = !archive });
        foreach (var journalId in ids)
        {
            if (archive) await ArchiveJournalAsync(db, journalId);
            else await RestoreJournalAsync(db, journalId);
        }
    }

    private static async Task LinkedPaymentsAsync(Db db, string column, string id, string? directPaymentId, bool archive)
    {
        if (directPaymentId is not null)
        {
            if (archive) await ArchivePaymentAsync(db, directPaymentId);
            else await RestorePaymentAsync(db, directPaymentId);
        }
        var payments = await db.QueryAsync(
            $"""SELECT "paymentId" FROM "LedgerEntry" WHERE "{column}" = @id AND "paymentId" IS NOT NULL AND "isArchived" = @state""",
            new { id, state = !archive });
        foreach (var p in payments)
        {
            if (p.StrN("paymentId") is not { } paymentId)
                continue;
            if (archive) await ArchivePaymentAsync(db, paymentId);
            else await RestorePaymentAsync(db, paymentId);
        }
    }

    // ---------- documents ----------

    public static Task ArchiveB2CSaleAsync(Db db, string id) => SaleAsync(db, id, true);
    public static Task RestoreB2CSaleAsync(Db db, string id) => SaleAsync(db, id, false);

    private static async Task SaleAsync(Db db, string id, bool archive)
    {
        var sale = await db.FirstAsync("""SELECT * FROM "B2CSale" WHERE id = @id""", new { id });
        if (sale is null)
            return;
        await db.UpdateByIdAsync("B2CSale", id, new Dictionary<string, object?> { ["isArchived"] = archive });
        var paymentId = await db.ScalarAsync<string>("""SELECT id FROM "Payment" WHERE "b2cSaleId" = @id""", new { id });
        await LinkedPaymentsAsync(db, "b2cSaleId", id, paymentId, archive);
        await Set(db, "InventoryTransaction", "\"b2cSaleId\" = @id", new { id }, archive);
        await Set(db, "LedgerEntry", "\"b2cSaleId\" = @id", new { id }, archive);
        await TaxLedgerByReferenceAsync(db, id, sale.Str("saleNumber"), archive);
        await JournalsByDocumentAsync(db, id, sale.Str("saleNumber"), archive);
        await InventoryService.RecalculateFromAsync(db, sale.Str("mode"), sale.Date("saleDate"));
    }

    public static Task ArchiveB2CPurchaseAsync(Db db, string id) => PurchaseAsync(db, id, true);
    public static Task RestoreB2CPurchaseAsync(Db db, string id) => PurchaseAsync(db, id, false);

    private static async Task PurchaseAsync(Db db, string id, bool archive)
    {
        var purchase = await db.FirstAsync("""SELECT * FROM "B2CPurchase" WHERE id = @id""", new { id });
        if (purchase is null)
            return;
        await db.UpdateByIdAsync("B2CPurchase", id, new Dictionary<string, object?> { ["isArchived"] = archive });
        var paymentId = await db.ScalarAsync<string>("""SELECT id FROM "Payment" WHERE "b2cPurchaseId" = @id""", new { id });
        await LinkedPaymentsAsync(db, "b2cPurchaseId", id, paymentId, archive);
        await Set(db, "InventoryTransaction", "\"b2cPurchaseId\" = @id", new { id }, archive);
        await Set(db, "LedgerEntry", "\"b2cPurchaseId\" = @id", new { id }, archive);
        await TaxLedgerByReferenceAsync(db, id, purchase.Str("purchaseNumber"), archive);
        await JournalsByDocumentAsync(db, id, purchase.Str("purchaseNumber"), archive);
        await InventoryService.RecalculateFromAsync(db, purchase.Str("mode"), purchase.Date("purchaseDate"));
    }

    public static Task ArchiveExpenseAsync(Db db, string id) => ExpenseAsync(db, id, true);
    public static Task RestoreExpenseAsync(Db db, string id) => ExpenseAsync(db, id, false);

    private static async Task ExpenseAsync(Db db, string id, bool archive)
    {
        var expense = await db.FirstAsync("""SELECT * FROM "Expense" WHERE id = @id""", new { id });
        if (expense is null)
            return;
        await db.UpdateByIdAsync("Expense", id, new Dictionary<string, object?> { ["isArchived"] = archive });
        var paymentId = await db.ScalarAsync<string>("""SELECT id FROM "Payment" WHERE "expenseId" = @id""", new { id });
        await LinkedPaymentsAsync(db, "expenseId", id, paymentId, archive);
        await Set(db, "ExpenseVehicle", "\"expenseId\" = @id", new { id }, archive);
        await Set(db, "LedgerEntry", "\"expenseId\" = @id", new { id }, archive);
        await TaxLedgerByReferenceAsync(db, id, expense.Str("expenseNumber"), archive);
        await JournalsByDocumentAsync(db, id, expense.Str("expenseNumber"), archive);
    }

    // ---------- parties ----------

    public static async Task ArchiveVendorAsync(Db db, string id)
    {
        var mode = await db.ScalarAsync<string>("""SELECT mode FROM "Vendor" WHERE id = @id""", new { id });
        if (mode is null)
            return;
        foreach (var p in await Ids(db, """SELECT id FROM "B2CPurchase" WHERE "vendorId" = @id AND "isArchived" = FALSE""", new { id }))
            await ArchiveB2CPurchaseAsync(db, p);
        foreach (var p in await Ids(db, """SELECT id FROM "Payment" WHERE "vendorId" = @id AND "isArchived" = FALSE""", new { id }))
            await ArchivePaymentAsync(db, p);
        await JournalsForLineFilterAsync(db, "vendorId", id, true);
        await Set(db, "LedgerEntry", "\"vendorId\" = @id", new { id }, true);
        await ResidualGlAsync(db, "vendorId", id, mode, true);
        await Set(db, "JournalLine", "\"vendorId\" = @id", new { id }, true);
        foreach (var b in await Ids(db, """SELECT id FROM "VendorBill" WHERE "vendorId" = @id AND "isArchived" = FALSE""", new { id }))
            await VendorBillAsync(db, b, true);
        await db.UpdateByIdAsync("Vendor", id, new Dictionary<string, object?> { ["isArchived"] = true });
    }

    public static async Task<Row> RestoreVendorAsync(Db db, string id)
    {
        var vendor = await db.UpdateByIdAsync("Vendor", id, new Dictionary<string, object?> { ["isArchived"] = false })
                     ?? throw new RecordMissingException();
        foreach (var p in await Ids(db, """SELECT id FROM "B2CPurchase" WHERE "vendorId" = @id AND "isArchived" = TRUE""", new { id }))
            await RestoreB2CPurchaseAsync(db, p);
        foreach (var p in await Ids(db, """SELECT id FROM "Payment" WHERE "vendorId" = @id AND "isArchived" = TRUE""", new { id }))
            await RestorePaymentAsync(db, p);
        await JournalsForLineFilterAsync(db, "vendorId", id, false);
        await Set(db, "LedgerEntry", "\"vendorId\" = @id", new { id }, false);
        await ResidualGlAsync(db, "vendorId", id, vendor.Str("mode"), false);
        await Set(db, "JournalLine", "\"vendorId\" = @id", new { id }, false);
        foreach (var b in await Ids(db, """SELECT id FROM "VendorBill" WHERE "vendorId" = @id AND "isArchived" = TRUE""", new { id }))
            await VendorBillAsync(db, b, false);
        return vendor;
    }

    public static async Task ArchiveCustomerAsync(Db db, string id)
    {
        var mode = await db.ScalarAsync<string>("""SELECT mode FROM "Customer" WHERE id = @id""", new { id });
        if (mode is null)
            return;
        foreach (var s in await Ids(db, """SELECT id FROM "B2CSale" WHERE "customerId" = @id AND "isArchived" = FALSE""", new { id }))
            await ArchiveB2CSaleAsync(db, s);
        foreach (var p in await Ids(db, """SELECT id FROM "Payment" WHERE "customerId" = @id AND "isArchived" = FALSE""", new { id }))
            await ArchivePaymentAsync(db, p);
        await JournalsForLineFilterAsync(db, "customerId", id, true);
        await Set(db, "LedgerEntry", "\"customerId\" = @id", new { id }, true);
        await ResidualGlAsync(db, "customerId", id, mode, true);
        await Set(db, "JournalLine", "\"customerId\" = @id", new { id }, true);
        foreach (var inv in await Ids(db, """SELECT id FROM "Invoice" WHERE "customerId" = @id AND "isArchived" = FALSE""", new { id }))
            await InvoiceAsync(db, inv, true);
        await db.UpdateByIdAsync("Customer", id, new Dictionary<string, object?> { ["isArchived"] = true });
    }

    public static async Task<Row> RestoreCustomerAsync(Db db, string id)
    {
        var customer = await db.UpdateByIdAsync("Customer", id, new Dictionary<string, object?> { ["isArchived"] = false })
                       ?? throw new RecordMissingException();
        foreach (var s in await Ids(db, """SELECT id FROM "B2CSale" WHERE "customerId" = @id AND "isArchived" = TRUE""", new { id }))
            await RestoreB2CSaleAsync(db, s);
        foreach (var p in await Ids(db, """SELECT id FROM "Payment" WHERE "customerId" = @id AND "isArchived" = TRUE""", new { id }))
            await RestorePaymentAsync(db, p);
        await JournalsForLineFilterAsync(db, "customerId", id, false);
        await Set(db, "LedgerEntry", "\"customerId\" = @id", new { id }, false);
        await ResidualGlAsync(db, "customerId", id, customer.Str("mode"), false);
        await Set(db, "JournalLine", "\"customerId\" = @id", new { id }, false);
        foreach (var inv in await Ids(db, """SELECT id FROM "Invoice" WHERE "customerId" = @id AND "isArchived" = TRUE""", new { id }))
            await InvoiceAsync(db, inv, false);
        return customer;
    }

    public static async Task ArchiveEmployeeAsync(Db db, string id)
    {
        var mode = await db.ScalarAsync<string>("""SELECT mode FROM "Employee" WHERE id = @id""", new { id });
        if (mode is null)
            return;
        foreach (var e in await Ids(db, """SELECT id FROM "Expense" WHERE "employeeId" = @id AND "isArchived" = FALSE""", new { id }))
            await ArchiveExpenseAsync(db, e);
        await JournalsForLineFilterAsync(db, "employeeId", id, true);
        await ResidualGlAsync(db, "employeeId", id, mode, true);
        await Set(db, "JournalLine", "\"employeeId\" = @id", new { id }, true);
        await db.UpdateByIdAsync("Employee", id, new Dictionary<string, object?> { ["isArchived"] = true });
    }

    public static async Task<Row> RestoreEmployeeAsync(Db db, string id)
    {
        var employee = await db.UpdateByIdAsync("Employee", id, new Dictionary<string, object?> { ["isArchived"] = false })
                       ?? throw new RecordMissingException();
        foreach (var e in await Ids(db, """SELECT id FROM "Expense" WHERE "employeeId" = @id AND "isArchived" = TRUE""", new { id }))
            await RestoreExpenseAsync(db, e);
        await JournalsForLineFilterAsync(db, "employeeId", id, false);
        await ResidualGlAsync(db, "employeeId", id, employee.Str("mode"), false);
        await Set(db, "JournalLine", "\"employeeId\" = @id", new { id }, false);
        return employee;
    }

    public static async Task ArchiveVehicleAsync(Db db, string id)
    {
        var mode = await db.ScalarAsync<string>("""SELECT mode FROM "Vehicle" WHERE id = @id""", new { id });
        if (mode is null)
            return;
        foreach (var p in await Ids(db, """SELECT id FROM "B2CPurchase" WHERE "vehicleId" = @id AND "isArchived" = FALSE""", new { id }))
            await ArchiveB2CPurchaseAsync(db, p);
        foreach (var s in await Ids(db, """SELECT id FROM "B2CSale" WHERE "vehicleId" = @id AND "isArchived" = FALSE""", new { id }))
            await ArchiveB2CSaleAsync(db, s);
        await Set(db, "ExpenseVehicle", "\"vehicleId\" = @id AND EXISTS (SELECT 1 FROM \"Expense\" x WHERE x.id = \"ExpenseVehicle\".\"expenseId\" AND x.mode = @mode)", new { id, mode }, true);
        await db.UpdateByIdAsync("Vehicle", id, new Dictionary<string, object?> { ["isArchived"] = true });
    }

    public static async Task<Row> RestoreVehicleAsync(Db db, string id)
    {
        var vehicle = await db.UpdateByIdAsync("Vehicle", id, new Dictionary<string, object?> { ["isArchived"] = false })
                      ?? throw new RecordMissingException();
        foreach (var p in await Ids(db, """SELECT id FROM "B2CPurchase" WHERE "vehicleId" = @id AND "isArchived" = TRUE""", new { id }))
            await RestoreB2CPurchaseAsync(db, p);
        foreach (var s in await Ids(db, """SELECT id FROM "B2CSale" WHERE "vehicleId" = @id AND "isArchived" = TRUE""", new { id }))
            await RestoreB2CSaleAsync(db, s);
        await Set(db, "ExpenseVehicle", "\"vehicleId\" = @id AND EXISTS (SELECT 1 FROM \"Expense\" x WHERE x.id = \"ExpenseVehicle\".\"expenseId\" AND x.mode = @mode)",
            new { id, mode = vehicle.Str("mode") }, false);
        return vehicle;
    }

    // ---------- legacy documents (tables kept from the schema) ----------

    public static Task ArchiveInvoiceAsync(Db db, string id) => InvoiceAsync(db, id, true);
    public static Task RestoreInvoiceAsync(Db db, string id) => InvoiceAsync(db, id, false);

    private static async Task InvoiceAsync(Db db, string id, bool archive)
    {
        if (archive)
        {
            await Set(db, "InvoiceLine", "\"invoiceId\" = @id", new { id }, true);
            await Set(db, "InvoicePayment", "\"invoiceId\" = @id", new { id }, true);
            await Set(db, "LedgerEntry", "(CHARINDEX(@id, reference) > 0 OR (@id = '' AND reference IS NOT NULL))", new { id }, true);
            await Set(db, "TaxLedger", "(CHARINDEX(@id, reference) > 0 OR (@id = '' AND reference IS NOT NULL))", new { id }, true);
            await RequireUpdateAsync(db, "Invoice", id, true);
        }
        else
        {
            await RequireUpdateAsync(db, "Invoice", id, false);
            await Set(db, "InvoiceLine", "\"invoiceId\" = @id", new { id }, false);
            await Set(db, "InvoicePayment", "\"invoiceId\" = @id", new { id }, false);
            await Set(db, "LedgerEntry", "(CHARINDEX(@id, reference) > 0 OR (@id = '' AND reference IS NOT NULL))", new { id }, false);
            await Set(db, "TaxLedger", "(CHARINDEX(@id, reference) > 0 OR (@id = '' AND reference IS NOT NULL))", new { id }, false);
        }
    }

    public static Task ArchiveVendorBillAsync(Db db, string id) => VendorBillAsync(db, id, true);
    public static Task RestoreVendorBillAsync(Db db, string id) => VendorBillAsync(db, id, false);

    private static async Task VendorBillAsync(Db db, string id, bool archive)
    {
        if (!archive)
            await RequireUpdateAsync(db, "VendorBill", id, false);
        await Set(db, "VendorBillLine", "\"billId\" = @id", new { id }, archive);
        await Set(db, "VendorBillPayment", "\"billId\" = @id", new { id }, archive);
        await Set(db, "TaxLedger", "(CHARINDEX(@id, reference) > 0 OR (@id = '' AND reference IS NOT NULL))", new { id }, archive);
        if (archive)
            await RequireUpdateAsync(db, "VendorBill", id, true);
    }

    public static async Task ArchiveFixedAssetAsync(Db db, string id)
    {
        await Set(db, "DepreciationSchedule", "\"assetId\" = @id", new { id }, true);
        await RequireUpdateAsync(db, "FixedAsset", id, true);
    }

    public static async Task RestoreFixedAssetAsync(Db db, string id)
    {
        await RequireUpdateAsync(db, "FixedAsset", id, false);
        await Set(db, "DepreciationSchedule", "\"assetId\" = @id", new { id }, false);
    }

    private static async Task RequireUpdateAsync(Db db, string table, string id, bool archived)
    {
        if (await db.UpdateByIdAsync(table, id, new Dictionary<string, object?> { ["isArchived"] = archived }) is null)
            throw new RecordMissingException();
    }

    // ---------- payments & journals ----------

    public static async Task ArchivePaymentAsync(Db db, string id)
    {
        var payment = await db.FirstAsync("""SELECT * FROM "Payment" WHERE id = @id""", new { id });
        if (payment is null || payment.Bool("isArchived"))
            return;
        await db.UpdateByIdAsync("Payment", id, new Dictionary<string, object?> { ["isArchived"] = true });
        await Set(db, "LedgerEntry", "\"paymentId\" = @id", new { id }, true);
        if (payment.StrN("journalEntryId") is { } journalId)
            await ArchiveJournalAsync(db, journalId);
        else if (payment.StrN("reference") is { Length: > 0 } reference)
        {
            var journal = await db.ScalarAsync<string>("""SELECT id FROM "JournalEntry" WHERE "journalNumber" = @reference LIMIT 1""", new { reference });
            if (journal is not null)
                await ArchiveJournalAsync(db, journal);
        }
    }

    public static async Task RestorePaymentAsync(Db db, string id)
    {
        var payment = await db.FirstAsync("""SELECT * FROM "Payment" WHERE id = @id""", new { id });
        if (payment is null || !payment.Bool("isArchived"))
            return;
        await db.UpdateByIdAsync("Payment", id, new Dictionary<string, object?> { ["isArchived"] = false });
        await Set(db, "LedgerEntry", "\"paymentId\" = @id", new { id }, false);
        if (payment.StrN("journalEntryId") is { } journalId)
            await RestoreJournalAsync(db, journalId);
        else if (payment.StrN("reference") is { Length: > 0 } reference)
        {
            var journal = await db.ScalarAsync<string>("""SELECT id FROM "JournalEntry" WHERE "journalNumber" = @reference AND "isArchived" = TRUE LIMIT 1""", new { reference });
            if (journal is not null)
                await RestoreJournalAsync(db, journal);
        }
    }

    public static Task ArchiveJournalAsync(Db db, string id) => JournalAsync(db, id, true);
    public static Task RestoreJournalAsync(Db db, string id) => JournalAsync(db, id, false);

    private static async Task JournalAsync(Db db, string id, bool archive)
    {
        var journal = await db.FirstAsync("""SELECT * FROM "JournalEntry" WHERE id = @id""", new { id });
        if (journal is null || journal.Bool("isArchived") == archive)
            return;
        var transfer = await db.FirstAsync(
            archive
                ? """SELECT id, "fromJournalId", "toJournalId" FROM "ModeTransfer" WHERE "isArchived" = FALSE AND ("fromJournalId" = @id OR "toJournalId" = @id) LIMIT 1"""
                : """SELECT id, "fromJournalId", "toJournalId", "isArchived" FROM "ModeTransfer" WHERE ("fromJournalId" = @id OR "toJournalId" = @id) LIMIT 1""",
            new { id });
        await db.UpdateByIdAsync("JournalEntry", id, new Dictionary<string, object?> { ["isArchived"] = archive });
        await Set(db, "JournalLine", "\"journalId\" = @id", new { id }, archive);
        await Set(db, "GeneralLedgerEntry", "\"journalId\" = @id", new { id }, archive);
        await Set(db, "LedgerEntry", "reference = @n", new { n = journal.Str("journalNumber") }, archive);
        var payment = await db.FirstAsync("""SELECT id, "isArchived" FROM "Payment" WHERE "journalEntryId" = @id""", new { id });
        if (payment is not null && payment.Bool("isArchived") != archive)
            await db.UpdateByIdAsync("Payment", payment.Str("id"), new Dictionary<string, object?> { ["isArchived"] = archive });
        if (transfer is not null)
        {
            await db.UpdateByIdAsync("ModeTransfer", transfer.Str("id"), new Dictionary<string, object?> { ["isArchived"] = archive });
            var other = transfer.Str("fromJournalId") == id ? transfer.StrN("toJournalId") : transfer.StrN("fromJournalId");
            if (other is { Length: > 0 } && other != id)
            {
                var state = await db.FirstAsync("""SELECT "isArchived" FROM "JournalEntry" WHERE id = @other""", new { other });
                if (state is not null && state.Bool("isArchived") != archive)
                    await JournalAsync(db, other, archive);
            }
        }
        await RebuildJournalAccountBalancesAsync(db, id);
    }
}

/// <summary>Prisma "Record to update not found" (P2025).</summary>
public sealed class RecordMissingException() : Exception("Record not found");
