using Poultry.Api.Http;
using Poultry.Domain;
using Poultry.Infrastructure.Database;
using Poultry.Infrastructure.Erp;

/// <summary>app/api/bulk-{archive,restore,edit,import,export} and app/api/archive/{list,impact,restore}</summary>
internal static class ArchiveController
{
    private static readonly Dictionary<string, string> BulkTables = new()
    {
        ["purchases"] = "B2CPurchase", ["sales"] = "B2CSale", ["expenses"] = "Expense"
    };

    private static readonly Dictionary<string, string> EditTables = new()
    {
        ["vendors"] = "Vendor", ["customers"] = "Customer", ["vehicles"] = "Vehicle", ["employees"] = "Employee"
    };

    public static void Map(RouteGroupBuilder api)
    {
        api.MapPost("/bulk-archive", Api.Handle(r => BulkArchiveAsync(r, true)));
        api.MapPost("/bulk-restore", Api.Handle(r => BulkArchiveAsync(r, false)));

        api.MapPost("/bulk-edit", Api.Handle(async r =>
        {
            await r.RequireRoleAsync("ADMIN", "MANAGER"); // outside try in the original: unauthorized requests fail with a bare 500
            try
            {
                var b = await r.BodyAsync();
                var mode = BusinessModes.Resolve(b.Str("mode"));
                var ids = b.Get("ids");
                var type = b.Get("type");
                var field = b.Get("field");
                if (!JsValue.Truthy(ids) || !JsValue.Truthy(type) || !JsValue.Truthy(field) || !b.Has("value"))
                    return Req.Error("Missing parameters", 400);
                var fieldName = JsValue.ToStr(field);
                object? value = fieldName is "creditLimit" or "salaryAmount" ? Js.ParseFloat(JsValue.ToStr(b.Get("value"))) : Prisma.Value(b.Get("value"));
                long count = 0;
                if (type is string t && EditTables.TryGetValue(t, out var table))
                {
                    if (!await ColumnExistsAsync(r.Db, table, fieldName) || fieldName is "id")
                        throw new Exception("Unknown argument " + fieldName);
                    var idList = (ids as List<object?>)?.Select(JsValue.ToStr).ToArray() ?? throw new Exception("ids must be a list");
                    count = await r.Db.UpdateManyAsync(table, "id = ANY(@ids) AND mode = @mode", new { ids = idList, mode },
                        new Dictionary<string, object?> { [fieldName] = value });
                }
                return Req.Json(new { success = true, count });
            }
            catch (Exception e)
            {
                Console.Error.WriteLine("Bulk edit error: " + e.Message);
                return Req.Error("Bulk edit failed", 500);
            }
        }));

        api.MapPost("/bulk-import", Api.Handle(async r =>
        {
            var user = await r.RequireRoleAsync("ADMIN", "MANAGER");
            try
            {
                var form = await r.Http.Request.ReadFormAsync();
                var file = form.Files.GetFile("file");
                var type = form["type"].FirstOrDefault();
                var mode = BusinessModes.Resolve(form["mode"].FirstOrDefault());
                if (file is null)
                    return Req.Error("No file provided", 400);
                string text;
                using (var reader = new StreamReader(file.OpenReadStream()))
                    text = await reader.ReadToEndAsync();
                var lines = text.Split('\n').Where(l => l.Trim().Length > 0).ToList();
                var headers = lines[0].Split(',').Select(h => h.Trim()).ToList();
                var count = 0;
                for (var i = 1; i < lines.Count; i++)
                {
                    var cells = lines[i].Split(',').Select(c => c.Trim()).ToList();
                    var row = new Dictionary<string, string>();
                    for (var h = 0; h < headers.Count; h++)
                        row[headers[h]] = h < cells.Count && cells[h].Length > 0 ? cells[h] : "";
                    string Get(string k) => row.TryGetValue(k, out var v) ? v : "";
                    if (type == "vendors")
                    {
                        await r.Db.InsertAsync("Vendor", new Dictionary<string, object?>
                        {
                            ["personName"] = Get("name") is { Length: > 0 } n ? n : (row.TryGetValue("personName", out var pn) ? pn : null),
                            ["companyName"] = Get("companyName") is { Length: > 0 } c ? c : null,
                            ["phones"] = Get("phone") is { Length: > 0 } p ? new[] { p } : Array.Empty<string>(),
                            ["city"] = Get("city") is { Length: > 0 } city ? city : null, ["createdById"] = user.Id, ["mode"] = mode
                        });
                    }
                    else if (type == "customers")
                    {
                        await r.Db.InsertAsync("Customer", new Dictionary<string, object?>
                        {
                            ["type"] = Get("type") switch { "SHOP" => "SHOP", "COMPANY" => "COMPANY", _ => "INDIVIDUAL" },
                            ["name"] = row.TryGetValue("name", out var name) ? name : null,
                            ["phones"] = Get("phone") is { Length: > 0 } p ? new[] { p } : Array.Empty<string>(),
                            ["city"] = Get("city") is { Length: > 0 } city ? city : null,
                            ["creditLimit"] = Get("creditLimit") is { Length: > 0 } cl ? Js.ParseFloat(cl) : null,
                            ["createdById"] = user.Id, ["mode"] = mode
                        });
                    }
                    count++;
                }
                return Req.Json(new { success = true, count });
            }
            catch (Exception e)
            {
                Console.Error.WriteLine("Bulk import error: " + e.Message);
                return Req.Error("Import failed", 500);
            }
        }));

        api.MapGet("/bulk-export", Api.Handle(async r =>
        {
            try
            {
                await r.RequireRoleAsync("ADMIN", "MANAGER");
                var mode = BusinessModes.Resolve(r.Query("mode"));
                var db = r.Db;
                var vendors = await db.QueryAsync("""SELECT "personName", "companyName", phones, city, area FROM "Vendor" WHERE "isActive" AND NOT "isArchived" AND mode = @mode""", new { mode });
                var customers = await db.QueryAsync("""SELECT name, type::text AS type, city, area, phones, "creditLimit" FROM "Customer" WHERE "isActive" AND NOT "isArchived" AND mode = @mode""", new { mode });
                var vehicles = await db.QueryAsync("""SELECT "vehicleNumber", "vehicleType", "capacityKg", "driverName" FROM "Vehicle" WHERE "isActive" AND NOT "isArchived" AND mode = @mode""", new { mode });
                var employees = await db.QueryAsync("""SELECT name, role, phone, "salaryType"::text AS "salaryType", "salaryAmount" FROM "Employee" WHERE "isActive" AND NOT "isArchived" AND mode = @mode""", new { mode });
                var purchases = await db.QueryAsync("""SELECT "purchaseDate", "vendorId", "vehicleId", "weightKg", "ratePerKg", "totalCost" FROM "B2CPurchase" WHERE "isArchived" = FALSE AND mode = @mode ORDER BY "purchaseDate" DESC LIMIT 1000""", new { mode });
                await db.IncludeOneAsync(purchases, "vendor", "Vendor", "vendorId", """ "personName" """);
                await db.IncludeOneAsync(purchases, "vehicle", "Vehicle", "vehicleId", """ "vehicleNumber" """);
                var sales = await db.QueryAsync("""SELECT "saleDate", "customerId", "vehicleId", "weightKg", "ratePerKg", "totalAmount" FROM "B2CSale" WHERE "isArchived" = FALSE AND mode = @mode ORDER BY "saleDate" DESC LIMIT 1000""", new { mode });
                await db.IncludeOneAsync(sales, "customer", "Customer", "customerId", "name");
                await db.IncludeOneAsync(sales, "vehicle", "Vehicle", "vehicleId", """ "vehicleNumber" """);
                var expenses = await db.QueryAsync("""SELECT "expenseDate", type, amount, "employeeId", "paymentMethod" FROM "Expense" WHERE "isArchived" = FALSE AND mode = @mode ORDER BY "expenseDate" DESC LIMIT 1000""", new { mode });
                await db.IncludeOneAsync(expenses, "employee", "Employee", "employeeId", "name");
                string Ymd(DateTime d) => Dates.FormatYmd(d)!;
                return Req.Json(new Dictionary<string, object?>
                {
                    ["vendors"] = vendors.Select(v => new Dictionary<string, object?>
                    {
                        ["Name"] = v.StrN("companyName") is { Length: > 0 } c ? c : v.Str("personName"), ["Phone"] = string.Join(", ", (string[])v["phones"]!),
                        ["City"] = v.StrN("city") ?? "", ["Area"] = v.StrN("area") ?? ""
                    }).ToList(),
                    ["customers"] = customers.Select(c => new Dictionary<string, object?>
                    {
                        ["Name"] = c["name"], ["Type"] = c["type"], ["City"] = c.StrN("city") is { Length: > 0 } city ? city : "",
                        ["Area"] = c.StrN("area") is { Length: > 0 } area ? area : "", ["Phone"] = string.Join(", ", (string[])c["phones"]!),
                        ["Credit Limit"] = c.NumN("creditLimit") is { } cl && cl != 0 ? cl : 0
                    }).ToList(),
                    ["vehicles"] = vehicles.Select(v => new Dictionary<string, object?>
                    {
                        ["Vehicle Number"] = v["vehicleNumber"], ["Type"] = v["vehicleType"], ["Capacity (KG)"] = v.Num("capacityKg"),
                        ["Driver"] = v.StrN("driverName") is { Length: > 0 } d ? d : ""
                    }).ToList(),
                    ["employees"] = employees.Select(e => new Dictionary<string, object?>
                    {
                        ["Name"] = e["name"], ["Role"] = e["role"], ["Phone"] = e["phone"], ["Salary Type"] = e["salaryType"], ["Salary Amount"] = e.Num("salaryAmount")
                    }).ToList(),
                    ["purchases"] = purchases.Select(p => new Dictionary<string, object?>
                    {
                        ["Date"] = Ymd(p.Date("purchaseDate")), ["Vendor"] = ((Row)p["vendor"]!)["personName"], ["Vehicle"] = (p["vehicle"] as Row)?.StrN("vehicleNumber") is { Length: > 0 } vn ? vn : "N/A",
                        ["Weight (KG)"] = p.Num("weightKg"), ["Rate/KG"] = p.Num("ratePerKg"), ["Total Cost"] = p.Num("totalCost")
                    }).ToList(),
                    ["sales"] = sales.Select(s => new Dictionary<string, object?>
                    {
                        ["Date"] = Ymd(s.Date("saleDate")), ["Customer"] = ((Row)s["customer"]!)["name"], ["Vehicle"] = (s["vehicle"] as Row)?.StrN("vehicleNumber") is { Length: > 0 } vn ? vn : "N/A",
                        ["Weight (KG)"] = s.Num("weightKg"), ["Rate/KG"] = s.Num("ratePerKg"), ["Total Amount"] = s.Num("totalAmount")
                    }).ToList(),
                    ["expenses"] = expenses.Select(x => new Dictionary<string, object?>
                    {
                        ["Date"] = Ymd(x.Date("expenseDate")), ["Type"] = x["type"], ["Amount"] = x.Num("amount"),
                        ["Employee"] = (x["employee"] as Row)?.StrN("name") is { Length: > 0 } n ? n : "", ["Payment Method"] = x["paymentMethod"]
                    }).ToList()
                });
            }
            catch (Exception e)
            {
                return Req.Error(Api.PrismaMessage(e, "Export failed"), 500);
            }
        }));

        MapArchive(api);
    }

    private static async Task<bool> ColumnExistsAsync(Db db, string table, string column) =>
        await db.ScalarAsync<bool>(
            """SELECT EXISTS (SELECT 1 FROM information_schema.columns WHERE table_schema = 'dbo' AND table_name = @table AND column_name = @column)""",
            new { table, column });

    private static async Task<IResult> BulkArchiveAsync(Req r, bool archive)
    {
        try
        {
            var user = archive ? await r.RequireRoleAsync("ADMIN", "MANAGER") : await r.RequireRoleAsync("ADMIN");
            var b = await r.BodyAsync();
            var mode = BusinessModes.Resolve(b.Str("mode"));
            var entity = b.Get("entity");
            if (!JsValue.Truthy(entity) || !JsValue.Truthy(b.Get("ids")) || b.Get("ids") is not List<object?> ids)
                return Req.Error("Invalid request", 400);
            if (entity is not string e || !BulkTables.TryGetValue(e, out var table))
                return Req.Error("Invalid entity", 400);
            var idList = ids.Select(JsValue.ToStr).ToArray();
            await r.Db.SetArchivedAsync(table, "id = ANY(@ids) AND mode = @mode", new { ids = idList, mode }, archive);
            await Audit.LogAsync(r.Db, user.Id, archive ? "ARCHIVE" : "RESTORE", e, string.Join(",", ids.Select(JsValue.ToStr)), null,
                new Dictionary<string, object?> { ["count"] = ids.Count }, mode);
            return Req.Json(new { success = true });
        }
        catch
        {
            return Req.Error(archive ? "Archive failed" : "Restore failed", 500);
        }
    }

    private static string Label(Row r)
    {
        foreach (var key in new[] { "personName", "name", "saleNumber", "purchaseNumber", "expenseNumber", "paymentNumber", "journalNumber",
                     "vehicleNumber", "assetName", "assetNumber", "invoiceNumber", "billNumber" })
            if (r.StrN(key) is { Length: > 0 } v)
                return v;
        return "Item";
    }

    private sealed record ArchiveSource(string Table, bool UsesMode, string? Extra = null);

    private static readonly Dictionary<string, ArchiveSource> ArchiveSources = new()
    {
        ["vendor"] = new("Vendor", true), ["customer"] = new("Customer", true), ["b2cpurchase"] = new("B2CPurchase", true),
        ["b2csale"] = new("B2CSale", true), ["expense"] = new("Expense", true), ["employee"] = new("Employee", true),
        ["vehicle"] = new("Vehicle", true), ["invoice"] = new("Invoice", true), ["vendorbill"] = new("VendorBill", false),
        ["fixedasset"] = new("FixedAsset", false),
        ["payment"] = new("Payment", true,
            """AND t."b2cSaleId" IS NULL AND t."b2cPurchaseId" IS NULL AND t."expenseId" IS NULL AND NOT EXISTS (SELECT 1 FROM "LedgerEntry" l WHERE l."paymentId" = t.id AND (l."b2cSaleId" IS NOT NULL OR l."b2cPurchaseId" IS NOT NULL OR l."expenseId" IS NOT NULL))"""),
        ["journal"] = new("JournalEntry", true, """AND NOT EXISTS (SELECT 1 FROM "Payment" p WHERE p."journalEntryId" = t.id)""")
    };

    private static string ArchiveWhere(ArchiveSource s) => "t.\"isArchived\" = TRUE" + (s.UsesMode ? " AND t.mode = @mode" : "") + " " + (s.Extra ?? "");

    private static void MapArchive(RouteGroupBuilder api)
    {
        api.MapGet("/archive/list", Api.Handle(async r =>
        {
            try
            {
                var user = await r.SessionAsync();
                if (user is null)
                    return Req.Error("Unauthorized", 401);
                if (!user.IsFirstAdmin)
                    return Req.Error("Forbidden: Primary Admin access only", 403);
                await r.RequirePermissionAsync(Resources.ActivityLog, "canView");
                var mode = BusinessModes.Resolve(r.Query("mode"));
                var entity = (r.Query("entity") is { Length: > 0 } en ? en : "all").ToLowerInvariant();
                var page = (long)Js.ParseInt(r.Query("page") is { Length: > 0 } p ? p : "1");
                var limit = (long)Js.ParseInt(r.Query("limit") is { Length: > 0 } l ? l : "50");
                var skip = (page - 1) * limit;
                if (entity != "all" && !ArchiveSources.ContainsKey(entity))
                    return Req.Error("Invalid entity filter", 400);
                async Task<List<Row>> List(string key, long s, long take)
                {
                    var src = ArchiveSources[key];
                    var rows = await r.Db.QueryAsync($"""SELECT t.* FROM "{src.Table}" t WHERE {ArchiveWhere(src)} ORDER BY t."updatedAt" DESC OFFSET @s LIMIT @take""", new { mode, s, take });
                    return rows.Select(x => x.Clone().With("entityType", key).With("label", Label(x)).With("timestamp", x["updatedAt"])).ToList();
                }
                Task<long> Count(string key)
                {
                    var src = ArchiveSources[key];
                    return r.Db.ScalarAsync<long>($"""SELECT count(*) FROM "{src.Table}" t WHERE {ArchiveWhere(src)}""", new { mode });
                }
                List<Row> items;
                long total;
                if (entity == "all")
                {
                    total = 0;
                    var all = new List<Row>();
                    foreach (var key in ArchiveSources.Keys)
                    {
                        total += await Count(key);
                        all.AddRange(await List(key, 0, page * limit));
                    }
                    items = all.OrderByDescending(x => (DateTime)x["timestamp"]!).Skip((int)skip).Take((int)limit).ToList();
                }
                else
                {
                    items = await List(entity, skip, limit);
                    total = await Count(entity);
                }
                return Req.Json(new Dictionary<string, object?>
                {
                    ["items"] = items,
                    ["pagination"] = new Dictionary<string, object?>
                    {
                        ["total"] = total, ["page"] = page, ["limit"] = limit, ["pages"] = Math.Max(1, (long)Math.Ceiling(total / (double)limit))
                    }
                });
            }
            catch (Exception e)
            {
                Console.Error.WriteLine("Archive list error: " + e.Message);
                return Req.Error(e.Message, 500);
            }
        }));

        api.MapGet("/archive/impact", Api.Handle(async r =>
        {
            try
            {
                if (await r.SessionAsync() is null)
                    return Req.Error("Unauthorized", 401);
                var type = r.Query("type");
                var id = r.Query("id");
                var mode = BusinessModes.Resolve(r.Query("mode"));
                if (string.IsNullOrEmpty(type) || string.IsNullOrEmpty(id))
                    return Req.Error("Type and ID are required", 400);
                var kind = type.ToLowerInvariant() switch
                {
                    "b2cpurchase" or "b2c-purchase" => "b2c-purchase",
                    "b2csale" or "b2c-sale" => "b2c-sale",
                    "vendorbill" or "vendor-bill" => "vendor-bill",
                    "fixedasset" or "fixed-asset" => "fixed-asset",
                    var other => other
                };
                var db = r.Db;
                Task<long> C(string sql) => db.ScalarAsync<long>(sql, new { id, mode });
                var now = Dates.UtcNow;
                var impact = new Dictionary<string, object?>();
                switch (kind)
                {
                    case "customer":
                        impact["sales"] = await C("""SELECT count(*) FROM "B2CSale" WHERE "customerId" = @id AND mode = @mode AND NOT "isArchived" """);
                        impact["payments"] = await C("""SELECT count(*) FROM "Payment" WHERE "customerId" = @id AND mode = @mode AND NOT "isArchived" """);
                        impact["ledgerEntries"] = await C("""SELECT count(*) FROM "LedgerEntry" WHERE "customerId" = @id AND mode = @mode AND NOT "isArchived" """);
                        impact["glEntries"] = await C("""SELECT count(*) FROM "GeneralLedgerEntry" WHERE "customerId" = @id AND mode = @mode AND NOT "isArchived" """);
                        impact["invoices"] = await C("""SELECT count(*) FROM "Invoice" WHERE "customerId" = @id AND mode = @mode AND NOT "isArchived" """);
                        break;
                    case "vendor":
                        impact["purchases"] = await C("""SELECT count(*) FROM "B2CPurchase" WHERE "vendorId" = @id AND mode = @mode AND NOT "isArchived" """);
                        impact["payments"] = await C("""SELECT count(*) FROM "Payment" WHERE "vendorId" = @id AND mode = @mode AND NOT "isArchived" """);
                        impact["ledgerEntries"] = await C("""SELECT count(*) FROM "LedgerEntry" WHERE "vendorId" = @id AND mode = @mode AND NOT "isArchived" """);
                        impact["glEntries"] = await C("""SELECT count(*) FROM "GeneralLedgerEntry" WHERE "vendorId" = @id AND mode = @mode AND NOT "isArchived" """);
                        impact["bills"] = await C("""SELECT count(*) FROM "VendorBill" WHERE "vendorId" = @id AND NOT "isArchived" """);
                        break;
                    case "employee":
                        impact["expenses"] = await C("""SELECT count(*) FROM "Expense" WHERE "employeeId" = @id AND mode = @mode AND NOT "isArchived" """);
                        impact["glEntries"] = await C("""SELECT count(*) FROM "GeneralLedgerEntry" WHERE "employeeId" = @id AND mode = @mode AND NOT "isArchived" """);
                        break;
                    case "vehicle":
                        impact["purchases"] = await C("""SELECT count(*) FROM "B2CPurchase" WHERE "vehicleId" = @id AND mode = @mode AND NOT "isArchived" """);
                        impact["sales"] = await C("""SELECT count(*) FROM "B2CSale" WHERE "vehicleId" = @id AND mode = @mode AND NOT "isArchived" """);
                        impact["expenseLinks"] = await C("""SELECT count(*) FROM "ExpenseVehicle" v JOIN "Expense" x ON x.id = v."expenseId" WHERE v."vehicleId" = @id AND x.mode = @mode AND NOT x."isArchived" """);
                        break;
                    case "b2c-sale":
                    case "b2c-purchase":
                    {
                        var sale = kind == "b2c-sale";
                        var link = sale ? "b2cSaleId" : "b2cPurchaseId";
                        impact["payments"] = await C($"""SELECT count(DISTINCT "paymentId") FROM "LedgerEntry" WHERE "{link}" = @id AND "paymentId" IS NOT NULL AND mode = @mode AND NOT "isArchived" """);
                        impact["inventoryTransactions"] = await C($"""SELECT count(*) FROM "InventoryTransaction" WHERE "{link}" = @id AND NOT "isArchived" """);
                        impact["ledgerEntries"] = await C($"""SELECT count(*) FROM "LedgerEntry" WHERE "{link}" = @id AND mode = @mode AND NOT "isArchived" """);
                        impact["taxLedger"] = await C("""SELECT count(*) FROM "TaxLedger" WHERE strpos(reference, @id) > 0 AND NOT "isArchived" """);
                        var doc = await db.FirstAsync(sale
                            ? """SELECT "saleDate" AS date, "weightKg" FROM "B2CSale" WHERE id = @id"""
                            : """SELECT "purchaseDate" AS date, "weightKg" FROM "B2CPurchase" WHERE id = @id""", new { id });
                        if (doc is not null)
                        {
                            var stock = await InventoryService.AvailableStockAsync(db, mode, now);
                            var counted = doc.Date("date") <= now;
                            var resulting = sale ? stock + (counted ? doc.Num("weightKg") : 0) : stock - (counted ? doc.Num("weightKg") : 0);
                            impact["resultingStock"] = resulting;
                            if (!sale && resulting < 0)
                                impact["criticalWarning"] = $"Archiving this purchase will result in negative stock ({Js.Str(resulting)} KG). Some active sales may exist without enough procurement history.";
                        }
                        break;
                    }
                    case "expense":
                        impact["payments"] = await C("""SELECT count(*) FROM "Payment" WHERE "expenseId" = @id AND mode = @mode AND NOT "isArchived" """);
                        impact["ledgerEntries"] = await C("""SELECT count(*) FROM "LedgerEntry" WHERE "expenseId" = @id AND mode = @mode AND NOT "isArchived" """);
                        impact["taxLedger"] = await C("""SELECT count(*) FROM "TaxLedger" WHERE strpos(reference, @id) > 0 AND NOT "isArchived" """);
                        break;
                    case "invoice":
                        impact["lines"] = await C("""SELECT count(*) FROM "InvoiceLine" WHERE "invoiceId" = @id AND NOT "isArchived" """);
                        impact["payments"] = await C("""SELECT count(*) FROM "InvoicePayment" WHERE "invoiceId" = @id AND NOT "isArchived" """);
                        impact["taxLedger"] = await C("""SELECT count(*) FROM "TaxLedger" WHERE strpos(reference, @id) > 0 AND NOT "isArchived" """);
                        break;
                    case "vendor-bill":
                        impact["lines"] = await C("""SELECT count(*) FROM "VendorBillLine" WHERE "billId" = @id AND NOT "isArchived" """);
                        impact["payments"] = await C("""SELECT count(*) FROM "VendorBillPayment" WHERE "billId" = @id AND NOT "isArchived" """);
                        impact["taxLedger"] = await C("""SELECT count(*) FROM "TaxLedger" WHERE strpos(reference, @id) > 0 AND NOT "isArchived" """);
                        break;
                    case "fixed-asset":
                        impact["depreciationSchedule"] = await C("""SELECT count(*) FROM "DepreciationSchedule" WHERE "assetId" = @id AND NOT "isArchived" """);
                        break;
                    default:
                        return Req.Error("Invalid type", 400);
                }
                return Req.Json(new { type = kind, id, impact });
            }
            catch (Exception e)
            {
                Console.Error.WriteLine("Archive impact error: " + e.Message);
                return Req.Error("Internal server error", 500);
            }
        }));

        api.MapPost("/archive/restore", Api.Handle(async r =>
        {
            try
            {
                var user = await r.SessionAsync();
                if (user is null)
                    return Req.Error("Unauthorized", 401);
                if (!user.IsFirstAdmin)
                    return Req.Error("Forbidden: Primary Admin access only", 403);
                await r.RequirePermissionAsync(Resources.ActivityLog, "canEdit");
                var b = await r.BodyAsync();
                var entityType = b.Get("entityType");
                var id = b.Get("id");
                var mode = BusinessModes.Resolve(b.Str("mode"), r.Query("mode") is { Length: > 0 } q ? q : null);
                if (!JsValue.Truthy(entityType) || !JsValue.Truthy(id))
                    return Req.Error("Entity type and ID are required", 400);
                var type = JsValue.ToStr(entityType);
                var key = JsValue.ToStr(id);
                await r.Db.TransactionAsync(async db =>
                {
                    var auditMode = await EntityModeAsync(db, type, key, mode);
                    switch (type.ToLowerInvariant())
                    {
                        case "vendor": await ArchiveService.RestoreVendorAsync(db, key); break;
                        case "customer": await ArchiveService.RestoreCustomerAsync(db, key); break;
                        case "b2cpurchase": await ArchiveService.RestoreB2CPurchaseAsync(db, key); break;
                        case "b2csale": await ArchiveService.RestoreB2CSaleAsync(db, key); break;
                        case "expense": await ArchiveService.RestoreExpenseAsync(db, key); break;
                        case "employee": await ArchiveService.RestoreEmployeeAsync(db, key); break;
                        case "vehicle": await ArchiveService.RestoreVehicleAsync(db, key); break;
                        case "invoice": await ArchiveService.RestoreInvoiceAsync(db, key); break;
                        case "vendorbill": await ArchiveService.RestoreVendorBillAsync(db, key); break;
                        case "fixedasset": await ArchiveService.RestoreFixedAssetAsync(db, key); break;
                        case "payment":
                            await EnsureStandalonePaymentAsync(db, key);
                            await ArchiveService.RestorePaymentAsync(db, key);
                            break;
                        case "journal": await ArchiveService.RestoreJournalAsync(db, key); break;
                        default: throw new Exception($"Unsupported entity type: {type}");
                    }
                    await Audit.LogAsync(db, user.Id, "RESTORE", EntityLabels.CanonicalName(type), key, null,
                        new Dictionary<string, object?> { ["restored"] = true }, auditMode);
                });
                return Req.Json(new { success = true, message = $"{EntityLabels.Label(type)} restored successfully" });
            }
            catch (Exception e)
            {
                Console.Error.WriteLine("Restoration error: " + e.Message);
                if (e.Message == "Unauthorized")
                    return Req.Error(e.Message, 401);
                if (e.Message == "Forbidden")
                    return Req.Error(e.Message, 403);
                if (e.Message == "Payment not found" || e.Message.Contains("Restore the parent record instead"))
                    return Req.Error(e.Message, 400);
                return Req.Error(e.Message, 500);
            }
        }));
    }

    private static async Task EnsureStandalonePaymentAsync(Db db, string id)
    {
        var payment = await db.FirstAsync("""SELECT "b2cSaleId", "b2cPurchaseId", "expenseId" FROM "Payment" WHERE id = @id""", new { id })
                      ?? throw new Exception("Payment not found");
        var linked = await db.FirstAsync(
            """SELECT "b2cSaleId", "b2cPurchaseId", "expenseId" FROM "LedgerEntry" WHERE "paymentId" = @id AND ("b2cSaleId" IS NOT NULL OR "b2cPurchaseId" IS NOT NULL OR "expenseId" IS NOT NULL) LIMIT 1""",
            new { id });
        if (payment.StrN("b2cSaleId") is not null || payment.StrN("b2cPurchaseId") is not null || payment.StrN("expenseId") is not null ||
            linked?.StrN("b2cSaleId") is not null || linked?.StrN("b2cPurchaseId") is not null || linked?.StrN("expenseId") is not null)
            throw new Exception("This payment is linked to a purchase, sale, or expense. Restore the parent record instead.");
    }

    private static async Task<string> EntityModeAsync(Db db, string type, string id, string fallback)
    {
        var table = type.ToLowerInvariant() switch
        {
            "vendor" => "Vendor", "customer" => "Customer", "b2cpurchase" => "B2CPurchase", "b2csale" => "B2CSale", "expense" => "Expense",
            "employee" => "Employee", "vehicle" => "Vehicle", "invoice" => "Invoice", "payment" => "Payment", "journal" => "JournalEntry",
            _ => null
        };
        if (table is not null)
            return await db.ScalarAsync<string>($"""SELECT mode FROM "{table}" WHERE id = @id""", new { id }) is { Length: > 0 } m ? m : fallback;
        if (type.ToLowerInvariant() == "vendorbill")
            return await db.ScalarAsync<string>("""SELECT v.mode FROM "VendorBill" b JOIN "Vendor" v ON v.id = b."vendorId" WHERE b.id = @id""", new { id }) is { Length: > 0 } vm ? vm : fallback;
        return fallback;
    }
}
