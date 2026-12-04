using Poultry.Api.Http;
using Poultry.Domain;
using Poultry.Infrastructure.Database;
using Poultry.Infrastructure.Erp;

/// <summary>app/api/{customers,vendors,vehicles,employees,expense-categories} and party opening balances.</summary>
internal static class MasterDataController
{
    public static void Map(RouteGroupBuilder api)
    {
        // ----- customers -----
        api.MapPost("/customers", Api.Handle(async r =>
        {
            try
            {
                var user = await r.RequirePermissionAsync(Resources.Customers, "canCreate");
                var b = await r.BodyAsync();
                var mode = BusinessModes.Resolve(b.Str("mode"));
                var created = await r.Db.TransactionAsync(async db =>
                {
                    var row = await db.InsertAsync("Customer", new Dictionary<string, object?>
                    {
                        ["type"] = Prisma.Val(b, "type"), ["name"] = Prisma.Val(b, "name"), ["phones"] = PhonesVal(b),
                        ["city"] = Prisma.Val(b, "city"), ["area"] = Prisma.Val(b, "area"), ["gstStrn"] = Prisma.Val(b, "gstStrn"),
                        ["creditLimit"] = Prisma.DecimalOrNull(b.Get("creditLimit")), ["paymentTerms"] = Prisma.Val(b, "paymentTerms"),
                        ["mode"] = mode, ["createdById"] = user.Id
                    });
                    await Audit.LogAsync(db, user.Id, "CREATE", "Customer", row.Str("id"), null, row, mode);
                    return row;
                });
                return Req.Json(created, 201);
            }
            catch (Exception e)
            {
                return Req.Error(Api.PrismaMessage(e, "Failed to create customer"), 500);
            }
        }));

        api.MapPut("/customers/{id}", Api.Handle((r, id) => UpdatePartyAsync(r, id, "Customer", Resources.Customers, "Failed to update customer", b => new()
        {
            ["type"] = Prisma.Val(b, "type"), ["name"] = Prisma.Val(b, "name"), ["phones"] = PhonesVal(b), ["city"] = Prisma.Val(b, "city"),
            ["area"] = Prisma.Val(b, "area"), ["gstStrn"] = Prisma.Val(b, "gstStrn"),
            ["creditLimit"] = Prisma.DecimalOrNull(b.Get("creditLimit")), ["paymentTerms"] = Prisma.Val(b, "paymentTerms")
        })));

        api.MapDelete("/customers/{id}", Api.Handle((r, id) =>
            ArchiveAsync(r, id, "Customer", Resources.Customers, "archivedCustomer", "Failed to archive customer", ArchiveService.ArchiveCustomerAsync)));

        api.MapPut("/customers/{id}/opening-balance", Api.Handle((r, id) =>
            OpeningBalanceAsync(r, id, isCustomer: true)));

        // ----- vendors -----
        api.MapGet("/vendors", Api.Handle(async r =>
        {
            try
            {
                await r.RequirePermissionAsync(Resources.Vendors, "canView");
                var mode = BusinessModes.Resolve(r.Query("mode"));
                var rows = await r.Db.QueryAsync(
                    """SELECT * FROM "Vendor" WHERE "isActive" = TRUE AND "isArchived" = FALSE AND mode = @mode ORDER BY "createdAt" DESC""", new { mode });
                return Req.Json(rows);
            }
            catch
            {
                return Req.Error("Failed to fetch vendors", 500);
            }
        }));

        api.MapPost("/vendors", Api.Handle(async r =>
        {
            try
            {
                var user = await r.RequirePermissionAsync(Resources.Vendors, "canCreate");
                var b = await r.BodyAsync();
                var mode = BusinessModes.Resolve(b.Str("mode"));
                var created = await r.Db.TransactionAsync(async db =>
                {
                    var data = VendorData(b);
                    data["mode"] = mode;
                    data["createdById"] = user.Id;
                    var row = await db.InsertAsync("Vendor", data);
                    await Audit.LogAsync(db, user.Id, "CREATE", "Vendor", row.Str("id"), null, row, mode);
                    return row;
                });
                return Req.Json(created, 201);
            }
            catch (Exception e)
            {
                Console.Error.WriteLine("Failed to create vendor: " + e.Message);
                return Req.Error(Api.PrismaMessage(e, "Failed to create vendor"), 500);
            }
        }));

        api.MapPut("/vendors/{id}", Api.Handle((r, id) =>
            UpdatePartyAsync(r, id, "Vendor", Resources.Vendors, "Failed to update vendor", VendorData)));

        api.MapDelete("/vendors/{id}", Api.Handle((r, id) =>
            ArchiveAsync(r, id, "Vendor", Resources.Vendors, "archivedVendor", "Failed to archive vendor", ArchiveService.ArchiveVendorAsync)));

        api.MapPut("/vendors/{id}/opening-balance", Api.Handle((r, id) =>
            OpeningBalanceAsync(r, id, isCustomer: false)));

        // ----- vehicles -----
        api.MapGet("/vehicles", Api.Handle(async r =>
        {
            try
            {
                await r.RequirePermissionAsync(Resources.Vehicles, "canView");
                var mode = BusinessModes.Resolve(r.Query("mode"));
                return Req.Json(await r.Db.QueryAsync(
                    """SELECT * FROM "Vehicle" WHERE "isActive" = TRUE AND mode = @mode ORDER BY "createdAt" DESC""", new { mode }));
            }
            catch (Exception e)
            {
                Console.Error.WriteLine("GET /api/vehicles error: " + e.Message);
                return Req.Error(Api.PrismaMessage(e, "Failed to fetch vehicles"), 500);
            }
        }));

        api.MapPost("/vehicles", Api.Handle(async r =>
        {
            try
            {
                var user = await r.RequirePermissionAsync(Resources.Vehicles, "canCreate");
                var b = await r.BodyAsync();
                var mode = BusinessModes.Resolve(b.Str("mode"));
                var number = b.Str("vehicleNumber")?.Trim() ?? "";
                var type = b.Str("vehicleType")?.Trim() ?? "";
                var driver = b.Str("driverName")?.Trim() is { Length: > 0 } dn ? dn : null;
                var capacity = Js.NumberOr(b.Get("capacityKg"), 0);
                if (number.Length == 0 || type.Length == 0)
                    return Req.Error("Vehicle number and type are required", 400);
                if (await r.Db.ScalarAsync<bool>("""SELECT EXISTS (SELECT 1 FROM "Vehicle" WHERE "vehicleNumber" = @number AND mode = @mode)""", new { number, mode }))
                    return Req.Error("Vehicle number already exists in this mode", 400);
                var row = await r.Db.InsertAsync("Vehicle", new Dictionary<string, object?>
                {
                    ["vehicleNumber"] = number, ["vehicleType"] = type, ["capacityKg"] = Js.Dec(capacity),
                    ["driverName"] = driver, ["isActive"] = true, ["mode"] = mode
                });
                await Audit.LogAsync(r.Db, user.Id, "CREATE", "Vehicle", row.Str("id"), null, row, mode);
                return Req.Json(row, 201);
            }
            catch (Exception e)
            {
                Console.Error.WriteLine("POST /api/vehicles error: " + e.Message);
                return Req.Error(Api.PrismaMessage(e, "Failed to create vehicle"), 500);
            }
        }));

        api.MapPut("/vehicles/{id}", Api.Handle(async (r, id) =>
        {
            try
            {
                var user = await r.RequirePermissionAsync(Resources.Vehicles, "canEdit");
                var b = await r.BodyAsync();
                var mode = BusinessModes.Resolve(r.Query("mode"), b.Str("mode"));
                var number = b.Str("vehicleNumber")?.Trim() ?? "";
                var type = b.Str("vehicleType")?.Trim() ?? "";
                var driver = b.Str("driverName")?.Trim() is { Length: > 0 } dn ? dn : null;
                var capacity = Js.NumberOr(b.Get("capacityKg"), 0);
                if (number.Length == 0 || type.Length == 0)
                    return Req.Error("Vehicle number and type are required", 400);
                var existing = await r.Db.FirstAsync("""SELECT * FROM "Vehicle" WHERE id = @id AND mode = @mode""", new { id, mode });
                if (existing is null)
                    return Req.Error("Vehicle not found in current mode", 404);
                if (await r.Db.ScalarAsync<bool>("""SELECT EXISTS (SELECT 1 FROM "Vehicle" WHERE id <> @id AND "vehicleNumber" = @number AND mode = @mode)""", new { id, number, mode }))
                    return Req.Error("Vehicle number already exists in this mode", 400);
                var updated = await r.Db.UpdateByIdAsync("Vehicle", id, new Dictionary<string, object?>
                {
                    ["vehicleNumber"] = number, ["vehicleType"] = type, ["capacityKg"] = Js.Dec(capacity), ["driverName"] = driver
                }) ?? throw new RecordMissingException();
                await Audit.LogAsync(r.Db, user.Id, "UPDATE", "Vehicle", updated.Str("id"), existing, updated,
                    BusinessModes.Resolve(b.Str("mode"), existing.Str("mode")));
                return Req.Json(updated);
            }
            catch (Exception e)
            {
                return Req.Error(Api.PrismaMessage(e, "Failed to update vehicle"), 500);
            }
        }));

        api.MapDelete("/vehicles/{id}", Api.Handle((r, id) =>
            ArchiveAsync(r, id, "Vehicle", Resources.Vehicles, "archivedVehicle", "Failed to archive vehicle", ArchiveService.ArchiveVehicleAsync)));

        // ----- employees -----
        api.MapGet("/employees", Api.Handle(async r =>
        {
            try
            {
                await r.RequirePermissionAsync(Resources.Employees, "canView");
                var mode = BusinessModes.Resolve(r.Query("mode"));
                var rows = await r.Db.QueryAsync(
                    """
                    SELECT e.*, v."vehicleNumber" AS "__vehicleNumber", v.id AS "__vehicleId"
                    FROM "Employee" e LEFT JOIN "Vehicle" v ON v.id = e."vehicleId"
                    WHERE e."isActive" = TRUE AND e.mode = @mode ORDER BY e."createdAt" DESC
                    """, new { mode });
                return Req.Json(rows.Select(row =>
                {
                    var result = row.Without("__vehicleNumber", "__vehicleId");
                    result["vehicle"] = row["__vehicleId"] is null ? null : new Row { ["vehicleNumber"] = row["__vehicleNumber"] };
                    return result;
                }).ToList());
            }
            catch (Exception e)
            {
                Console.Error.WriteLine("GET /api/employees error: " + e.Message);
                return Req.Error(Api.PrismaMessage(e, "Failed to fetch employees"), 500);
            }
        }));

        api.MapPost("/employees", Api.Handle(async r =>
        {
            try
            {
                var user = await r.RequirePermissionAsync(Resources.Employees, "canCreate");
                var b = await r.BodyAsync();
                var mode = BusinessModes.Resolve(b.Str("mode"));
                if (!b.Truthy("name") || !b.Truthy("role") || !b.Truthy("salaryType") || !b.Truthy("salaryAmount"))
                    return Req.Error("Name, role, salary type and amount are required", 400);
                var row = await r.Db.InsertAsync("Employee", new Dictionary<string, object?>
                {
                    ["name"] = b.Get("name"), ["role"] = b.Get("role"), ["cnic"] = Prisma.OrNull(b.Get("cnic")),
                    ["phone"] = Prisma.OrNull(b.Get("phone")), ["salaryType"] = b.Get("salaryType"),
                    ["salaryAmount"] = Prisma.ToDecimal(b.Get("salaryAmount")), ["vehicleId"] = Prisma.OrNull(b.Get("vehicleId")),
                    ["isActive"] = true, ["mode"] = mode
                });
                await Audit.LogAsync(r.Db, user.Id, "CREATE", "Employee", row.Str("id"), null, row, mode);
                return Req.Json(row, 201);
            }
            catch (Exception e)
            {
                Console.Error.WriteLine("POST /api/employees error: " + e.Message);
                return Req.Error(Api.PrismaMessage(e, "Failed to create employee"), 500);
            }
        }));

        api.MapPut("/employees/{id}", Api.Handle(async (r, id) =>
        {
            try
            {
                var user = await r.RequirePermissionAsync(Resources.Employees, "canEdit");
                var b = await r.BodyAsync();
                var mode = BusinessModes.Resolve(r.Query("mode"), b.Str("mode"));
                var existing = await r.Db.FirstAsync("""SELECT * FROM "Employee" WHERE id = @id AND mode = @mode""", new { id, mode });
                if (existing is null)
                    return Req.Error("Employee not found in current mode", 404);
                var updated = await r.Db.UpdateByIdAsync("Employee", id, new Dictionary<string, object?>
                {
                    ["name"] = Prisma.Val(b, "name"), ["role"] = Prisma.Val(b, "role"), ["cnic"] = Prisma.OrNull(b.Get("cnic")),
                    ["phone"] = Prisma.Val(b, "phone"), ["salaryType"] = Prisma.Val(b, "salaryType"),
                    ["salaryAmount"] = Prisma.ToDecimal(b.Get("salaryAmount")), ["vehicleId"] = Prisma.OrNull(b.Get("vehicleId"))
                }) ?? throw new RecordMissingException();
                await Audit.LogAsync(r.Db, user.Id, "UPDATE", "Employee", updated.Str("id"), existing, updated,
                    BusinessModes.Resolve(b.Str("mode"), existing.Str("mode")));
                return Req.Json(updated);
            }
            catch (Exception e)
            {
                return Req.Error(Api.PrismaMessage(e, "Failed to update employee"), 500);
            }
        }));

        api.MapDelete("/employees/{id}", Api.Handle((r, id) =>
            ArchiveAsync(r, id, "Employee", Resources.Employees, "archivedEmployee", "Failed to archive employee", ArchiveService.ArchiveEmployeeAsync)));

        // ----- expense categories -----
        api.MapGet("/expense-categories", Api.Handle(async r =>
        {
            try
            {
                if (await r.SessionAsync() is null)
                    return Req.Error("Unauthorized", 401);
                await r.RequirePermissionAsync(Resources.Expenses, "canView");
                return Req.Json(await r.Db.QueryAsync("""SELECT * FROM "ExpenseCategory" ORDER BY name ASC"""));
            }
            catch (Exception e)
            {
                Console.Error.WriteLine("GET Expense Categories error: " + e.Message);
                return Req.Error(Api.PrismaMessage(e, "Failed to load expense categories"), 500);
            }
        }));

        api.MapPost("/expense-categories", Api.Handle(async r =>
        {
            try
            {
                await r.RequirePermissionAsync(Resources.Expenses, "canCreate");
                var b = await r.BodyAsync();
                var name = b.Get("name");
                if (!JsValue.Truthy(name) || ((name as string)?.Trim().Length ?? 1) == 0)
                    return Req.Error("Name is required", 400);
                var canonical = Text.ToUpperSnake((string)name!);
                var existing = await r.Db.FirstAsync("""SELECT * FROM "ExpenseCategory" WHERE name = @canonical""", new { canonical });
                if (existing is not null)
                    return Req.Json(existing);
                return Req.Json(await r.Db.InsertAsync("ExpenseCategory", new Dictionary<string, object?> { ["name"] = canonical }));
            }
            catch (Exception e)
            {
                Console.Error.WriteLine("POST Expense Category error: " + e.Message);
                return Req.Error(Api.PrismaMessage(e, "Failed to create expense category"), 500);
            }
        }));
    }

    private static object? PhonesVal(JsObject b) => Prisma.Val(b, "phones");

    private static Dictionary<string, object?> VendorData(JsObject b) => new()
    {
        ["personName"] = Prisma.Val(b, "personName"), ["companyName"] = Prisma.Val(b, "companyName"), ["phones"] = PhonesVal(b),
        ["city"] = Prisma.Val(b, "city"), ["area"] = Prisma.Val(b, "area"), ["address"] = Prisma.Val(b, "address"),
        ["cnic"] = Prisma.Val(b, "cnic"), ["ntn"] = Prisma.Val(b, "ntn"), ["gstStrn"] = Prisma.Val(b, "gstStrn"),
        ["bankName"] = Prisma.Val(b, "bankName"), ["accountNumber"] = Prisma.Val(b, "accountNumber"),
        ["accountTitle"] = Prisma.Val(b, "accountTitle")
    };

    private static async Task<IResult> UpdatePartyAsync(Req r, string id, string table, string resource, string fallback,
        Func<JsObject, Dictionary<string, object?>> data)
    {
        try
        {
            var user = await r.RequirePermissionAsync(resource, "canEdit");
            var b = await r.BodyAsync();
            var mode = BusinessModes.Resolve(r.Query("mode"), b.Str("mode"));
            var existing = await r.Db.FirstAsync($"""SELECT * FROM "{table}" WHERE id = @id AND mode = @mode""", new { id, mode });
            if (existing is null)
                return Req.Error($"{table} not found in current mode", 404);
            var updated = await r.Db.TransactionAsync(async db =>
                await db.UpdateByIdAsync(table, id, data(b)) ?? throw new RecordMissingException());
            await Audit.LogAsync(r.Db, user.Id, "UPDATE", table, updated.Str("id"), existing, updated,
                BusinessModes.Resolve(b.Str("mode"), existing.Str("mode")));
            return Req.Json(updated);
        }
        catch (Exception e)
        {
            return Req.Error(Api.PrismaMessage(e, fallback), 500);
        }
    }

    private static async Task<IResult> ArchiveAsync(Req r, string id, string table, string resource, string resultKey,
        string fallback, Func<Db, string, Task> archive)
    {
        try
        {
            var user = await r.RequirePermissionAsync(resource, "canDelete");
            var mode = BusinessModes.Resolve(r.Query("mode"));
            var archived = await r.Db.TransactionAsync(async db =>
            {
                var existing = await db.FirstAsync($"""SELECT * FROM "{table}" WHERE id = @id AND mode = @mode""", new { id, mode })
                               ?? throw new Exception($"{table} not found");
                await archive(db, id);
                await Audit.LogAsync(db, user.Id, "ARCHIVE", table, id, existing, null, mode);
                return existing;
            });
            return Req.Json(new Dictionary<string, object?> { ["success"] = true, [resultKey] = archived });
        }
        catch (Exception e)
        {
            Console.Error.WriteLine($"{table} archiving error: " + e.Message);
            return Req.Error(string.IsNullOrEmpty(e.Message) ? fallback : e.Message, 500);
        }
    }

    private static async Task<IResult> OpeningBalanceAsync(Req r, string id, bool isCustomer)
    {
        try
        {
            var user = await r.RequireRoleAsync("ADMIN");
            var b = await r.BodyAsync();
            var mode = BusinessModes.Resolve(r.Query("mode"), b.Str("mode"));
            var raw = b.Get("amount");
            var amount = raw is null || raw is "" ? 0 : Js.Number(raw);
            if (double.IsNaN(amount))
                return Req.Error("Opening balance amount must be a valid number", 400);
            if (amount != 0 && !b.Truthy("date"))
                return Req.Error("Opening balance date is required", 400);
            var table = isCustomer ? "Customer" : "Vendor";
            var field = isCustomer ? "customerId" : "vendorId";
            var party = await r.Db.FirstAsync($"""SELECT id FROM "{table}" WHERE id = @id AND mode = @mode""", new { id, mode });
            if (party is null)
                return Req.Error($"{table} not found in current mode", 404);
            var latest = await r.Db.FirstAsync(
                $"""SELECT date, debit, credit FROM "LedgerEntry" WHERE "{field}" = @id AND "transactionType" = 'OPENING_BALANCE' AND "isArchived" = FALSE ORDER BY date DESC, "createdAt" DESC LIMIT 1""",
                new { id });
            var effectiveDate = b.Truthy("date") ? b.Get("date") : Dates.UtcNow;
            var result = await r.Db.TransactionAsync(async db =>
            {
                var res = isCustomer
                    ? await PartyOpeningBalance.SetCustomerAsync(db, id, amount, effectiveDate, user.Id, mode)
                    : await PartyOpeningBalance.SetVendorAsync(db, id, amount, effectiveDate, user.Id, mode);
                await Audit.LogAsync(db, user.Id, "UPDATE", isCustomer ? "CustomerOpeningBalance" : "VendorOpeningBalance", id,
                    new Dictionary<string, object?>
                    {
                        ["openingBalance"] = isCustomer ? PartyOpeningBalance.CustomerValue(latest) : PartyOpeningBalance.VendorValue(latest),
                        ["openingBalanceDate"] = latest?.Date("date")
                    }, res, mode);
                return res;
            });
            return Req.Json(result);
        }
        catch (Exception e)
        {
            if (e.Message == "Unauthorized")
                return Req.Error(e.Message, 401);
            if (e.Message == "Forbidden")
                return Req.Error(e.Message, 403);
            Console.Error.WriteLine((isCustomer ? "Customer" : "Vendor") + " opening balance update error: " + e.Message);
            return Req.Error(Api.PrismaMessage(e, isCustomer ? "Failed to update customer opening balance" : "Failed to update vendor opening balance"), 500);
        }
    }
}

