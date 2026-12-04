using System.Text.Json;
using System.Text.Json.Serialization;
using Poultry.Api.Http;
using Poultry.Domain;
using Poultry.Infrastructure.Database;
using Poultry.Infrastructure.Erp;

/// <summary>
/// Data for the React pages: one endpoint per Next.js server component (app/**/page.tsx and layouts) plus the
/// route guard of proxy.ts. Responses are { redirect } or { props }; Date values travel as {"$D": iso} so the
/// client receives real Date objects, exactly like props passed from a server component.
/// </summary>
internal static class PagesController
{
    private static readonly JsonSerializerOptions PageJson = CreatePageJson();

    private static JsonSerializerOptions CreatePageJson()
    {
        var options = new JsonSerializerOptions(JsonConventions.Options);
        options.Converters.Insert(0, new DateMarkerConverter());
        return options;
    }

    private sealed class DateMarkerConverter : JsonConverter<DateTime>
    {
        public override DateTime Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) => throw new NotSupportedException();

        public override void Write(Utf8JsonWriter writer, DateTime value, JsonSerializerOptions options)
        {
            writer.WriteStartObject();
            writer.WriteString("$D", Dates.Iso(value));
            writer.WriteEndObject();
        }
    }

    private static IResult Props(object props) => Results.Json(new Dictionary<string, object?> { ["props"] = props }, PageJson);
    private static IResult Redirect(string to) => Results.Json(new { redirect = to }, PageJson);

    private delegate Task<IResult> PageHandler(Req r, SessionUser session);

    /// <summary>Common prologue of the backend pages: session required, then the page's view permission.</summary>
    private static Delegate Page(string? resource, PageHandler handler) => Api.Handle(async r =>
    {
        var session = await r.SessionAsync();
        if (session is null)
            return Redirect("/login");
        if (resource is not null && !Access.Has(session, resource, "canView"))
            return Redirect("/no-access");
        return await handler(r, session);
    });

    private static int PageNumber(Req r) => (int)Js.NumberOr(r.Query("page"), 1);
    private static int PageSize(Req r) => (int)Js.NumberOr(r.Query("pageSize"), 50);

    private const string SettlementAccountColumns =
        """id, name, code, "accountSubType", "isActive", description, "bankAccountTitle", "bankAccountNumber", "bankIban", "bankSwiftCode", "bankPhoneNumber", "bankBranchCode", "bankBranchAddress" """;

    private static Task<List<Row>> SettlementAccountsAsync(Db db) =>
        db.QueryAsync($"""SELECT {SettlementAccountColumns} FROM "ChartOfAccounts" WHERE "accountSubType" IN ('CASH', 'BANK') ORDER BY "isActive" DESC, code ASC""");

    public static void Map(RouteGroupBuilder api)
    {
        var pages = api.MapGroup("/__pages");

        // proxy.ts
        pages.MapGet("/guard", Api.Handle(async r =>
        {
            var pathname = r.Query("path") ?? "/";
            var token = r.Cookie(AuthService.CookieName);
            if (pathname is "/offline" or "/forgot-password" or "/reset-password" || pathname.StartsWith("/icon_", StringComparison.Ordinal))
                return Req.Json(new { });
            if (pathname.StartsWith("/signup", StringComparison.Ordinal))
                return Req.Json(token is not null ? new { redirect = "/dashboard" } : new { redirect = (string?)null });
            if (pathname.StartsWith("/login", StringComparison.Ordinal))
                return Req.Json(token is not null && await r.SessionAsync() is not null ? new { redirect = "/dashboard" } : new { redirect = (string?)null });
            if (token is null)
            {
                var hasAdmin = await r.Db.ScalarAsync<bool>("""SELECT EXISTS (SELECT 1 FROM "User" WHERE "isFirstAdmin" = TRUE)""");
                return Req.Json(new { redirect = hasAdmin ? "/login?callbackUrl=" + Uri.EscapeDataString(pathname) : "/signup" });
            }
            return Req.Json(new { redirect = (string?)null });
        }));

        // app/(backend)/layout.tsx
        pages.MapGet("/layout", Api.Handle(async r =>
        {
            var session = await r.SessionAsync();
            if (session is null)
                return Redirect("/login");
            var settings = await SystemSettings.PublicAsync(r.Db);
            return Props(new Dictionary<string, object?> { ["session"] = session, ["settings"] = settings });
        }));

        // app/layout.tsx (metadata title)
        pages.MapGet("/root", Api.Handle(async r => Props(new { settings = await SystemSettings.PublicAsync(r.Db) })));

        pages.MapGet("/dashboard", Page(Resources.Dashboard, (r, s) => Task.FromResult(Props(new { sessionName = s.Name }))));

        pages.MapGet("/sales", Page(Resources.B2CSale, SalesAsync));
        pages.MapGet("/purchases", Page(Resources.B2CPurchase, PurchasesAsync));
        pages.MapGet("/expenses", Page(Resources.Expenses, ExpensesAsync));
        pages.MapGet("/customers", Page(Resources.Customers, CustomersAsync));
        pages.MapGet("/vendors", Page(Resources.Vendors, VendorsAsync));
        pages.MapGet("/vehicles", Page(Resources.Vehicles, VehiclesAsync));
        pages.MapGet("/employees", Page(Resources.Employees, EmployeesAsync));
        pages.MapGet("/ledger", Page(Resources.Ledger, LedgerPageAsync));
        pages.MapGet("/cash-bank-ledger", Page(Resources.CashBankLedger, CashBankLedgerAsync));
        pages.MapGet("/trial-balance", Page(Resources.TrialBalance, TrialBalanceAsync));
        pages.MapGet("/profit", Page(Resources.Profit, ProfitAsync));
        pages.MapGet("/settings", Page(null, SettingsAsync));
        pages.MapGet("/activity-logs", Page(null, ActivityLogsAsync));
        pages.MapGet("/restore-center", Page(null, async (r, s) =>
        {
            if (!s.IsFirstAdmin)
                return Redirect("/no-access");
            await r.RequirePermissionAsync(Resources.ActivityLog, "canView");
            return Props(new { });
        }));
        pages.MapGet("/no-access", Page(null, (r, s) => Task.FromResult(Props(new { }))));
    }

    // ---------- list pages ----------

    private static async Task<IResult> SalesAsync(Req r, SessionUser session)
    {
        var mode = BusinessModes.Resolve(r.Query("mode"));
        int page = PageNumber(r), size = PageSize(r);
        var (where, args) = SaleWhere(r, mode);
        var db = r.Db;
        var customers = await db.QueryAsync("""SELECT id, name, type FROM "Customer" WHERE "isActive" = TRUE AND "isArchived" = FALSE AND mode = @mode""", new { mode });
        var vehicles = await db.QueryAsync("""SELECT id, "vehicleNumber" FROM "Vehicle" WHERE "isActive" = TRUE AND "isArchived" = FALSE AND mode = @mode""", new { mode });
        args["skip"] = (long)((page - 1) * size);
        args["take"] = (long)size;
        var sales = await db.QueryAsync($"""SELECT s.* FROM "B2CSale" s WHERE {where} ORDER BY s."saleDate" DESC, s."createdAt" DESC OFFSET @skip LIMIT @take""", args);
        await db.IncludeOneAsync(sales, "customer", "Customer", "customerId", "name");
        await db.IncludeOneAsync(sales, "vehicle", "Vehicle", "vehicleId", """ "vehicleNumber" """);
        await db.IncludeReverseOneAsync(sales, "payment", "Payment", "b2cSaleId",
            """amount, "paymentMethod", "accountId", "chequeNumber", "chequeBank", "chequeClearDate", "onlineReference" """);
        var total = await db.ScalarAsync<long>($"""SELECT count(*) FROM "B2CSale" s WHERE {where}""", args);
        var accounts = await SettlementAccountsAsync(db);
        var sums = await db.FirstAsync($"""SELECT SUM(s."weightKg") AS w, SUM(s."totalAmount") AS v FROM "B2CSale" s WHERE {where}""", args);
        var weight = sums?.NumN("w") ?? 0;
        var value = sums?.NumN("v") ?? 0;
        var rows = sales.Select(s =>
        {
            var p = s["payment"] as Row;
            var row = s.Without("payment");
            row["weightKg"] = s.Num("weightKg");
            row["ratePerKg"] = s.Num("ratePerKg");
            row["totalAmount"] = s.Num("totalAmount");
            row["receivedAmount"] = p is not null ? Math.Abs(p.Num("amount")) : 0;
            row["paymentMethod"] = OrNull(p?["paymentMethod"]);
            row["depositAccountId"] = OrNull(p?["accountId"]);
            row["chequeNumber"] = OrNull(p?["chequeNumber"]);
            row["chequeBank"] = OrNull(p?["chequeBank"]);
            row["chequeClearDate"] = p?["chequeClearDate"];
            row["onlineReference"] = OrNull(p?["onlineReference"]);
            return row;
        }).ToList();
        return Props(new Dictionary<string, object?>
        {
            ["customers"] = customers, ["vehicles"] = vehicles, ["sales"] = rows, ["total"] = total, ["page"] = page, ["pageSize"] = size,
            ["session"] = session, ["accounts"] = accounts,
            ["summary"] = new Dictionary<string, object?>
            {
                ["totalWeight"] = weight, ["totalValue"] = value, ["averageRate"] = weight > 0 ? value / weight : null, ["recordCount"] = total
            }
        });
    }

    private static object? OrNull(object? value) => value is null || value is "" ? null : value;

    private static (string Where, Dictionary<string, object?> Args) SaleWhere(Req r, string mode)
    {
        var where = new List<string> { "s.\"isArchived\" = FALSE", "s.mode = @mode" };
        var args = new Dictionary<string, object?> { ["mode"] = mode };
        if (r.Query("customerId") is { Length: > 0 } c) { where.Add("s.\"customerId\" = @customerId"); args["customerId"] = c; }
        if (r.Query("vehicleId") is { Length: > 0 } v) { where.Add("s.\"vehicleId\" = @vehicleId"); args["vehicleId"] = v; }
        if (r.Query("search") is { Length: > 0 } q)
        {
            where.Add("s.\"customerId\" IN (SELECT c.id FROM \"Customer\" c WHERE c.name ILIKE @search AND c.id IS NOT NULL)");
            args["search"] = "%" + Numbers.EscapeLike(q) + "%";
        }
        AddRange(where, args, "s.\"saleDate\"", r);
        return (string.Join(" AND ", where), args);
    }

    private static void AddRange(List<string> where, Dictionary<string, object?> args, string column, Req r)
    {
        var range = Dates.RangeFilter(r.Query("date"), r.Query("fromDate"), r.Query("toDate"));
        if (range?.Gte is { } gte) { where.Add($"{column} >= @gte"); args["gte"] = gte; }
        if (range?.Lte is { } lte) { where.Add($"{column} <= @lte"); args["lte"] = lte; }
    }

    private static async Task<IResult> PurchasesAsync(Req r, SessionUser session)
    {
        var mode = BusinessModes.Resolve(r.Query("mode"));
        int page = PageNumber(r), size = PageSize(r);
        var where = new List<string> { "p.\"isArchived\" = FALSE", "p.mode = @mode" };
        var args = new Dictionary<string, object?> { ["mode"] = mode };
        if (r.Query("vendorId") is { Length: > 0 } v) { where.Add("p.\"vendorId\" = @vendorId"); args["vendorId"] = v; }
        if (r.Query("vehicleId") is { Length: > 0 } h) { where.Add("p.\"vehicleId\" = @vehicleId"); args["vehicleId"] = h; }
        if (r.Query("search") is { Length: > 0 } q)
        {
            where.Add("p.\"vendorId\" IN (SELECT x.id FROM \"Vendor\" x WHERE (x.\"personName\" ILIKE @search OR x.\"companyName\" ILIKE @search) AND x.id IS NOT NULL)");
            args["search"] = "%" + Numbers.EscapeLike(q) + "%";
        }
        AddRange(where, args, "p.\"purchaseDate\"", r);
        var clause = string.Join(" AND ", where);
        var db = r.Db;
        var vendors = await db.QueryAsync("""SELECT id, "personName", "companyName" FROM "Vendor" WHERE "isActive" = TRUE AND "isArchived" = FALSE AND mode = @mode""", new { mode });
        var vehicles = await db.QueryAsync("""SELECT id, "vehicleNumber" FROM "Vehicle" WHERE "isActive" = TRUE AND "isArchived" = FALSE AND mode = @mode""", new { mode });
        args["skip"] = (long)((page - 1) * size);
        args["take"] = (long)size;
        var purchases = await db.QueryAsync($"""SELECT p.* FROM "B2CPurchase" p WHERE {clause} ORDER BY p."purchaseDate" DESC, p."createdAt" DESC OFFSET @skip LIMIT @take""", args);
        await db.IncludeOneAsync(purchases, "vendor", "Vendor", "vendorId", """ "personName" """);
        await db.IncludeOneAsync(purchases, "vehicle", "Vehicle", "vehicleId", """ "vehicleNumber" """);
        await db.IncludeReverseOneAsync(purchases, "payment", "Payment", "b2cPurchaseId",
            """amount, "paymentMethod", "accountId", "chequeNumber", "chequeBank", "chequeClearDate", "onlineReference" """);
        var total = await db.ScalarAsync<long>($"""SELECT count(*) FROM "B2CPurchase" p WHERE {clause}""", args);
        var accounts = await SettlementAccountsAsync(db);
        var sums = await db.FirstAsync($"""SELECT SUM(p."weightKg") AS w, SUM(p."totalCost") AS v FROM "B2CPurchase" p WHERE {clause}""", args);
        var weight = sums?.NumN("w") ?? 0;
        var value = sums?.NumN("v") ?? 0;
        var rows = purchases.Select(x =>
        {
            var p = x["payment"] as Row;
            var row = x.Without("payment");
            row["weightKg"] = x.Num("weightKg");
            row["ratePerKg"] = x.Num("ratePerKg");
            row["totalCost"] = x.Num("totalCost");
            row["paidAmount"] = p is not null ? Math.Abs(p.Num("amount")) : 0;
            row["paymentMethod"] = OrNull(p?["paymentMethod"]);
            row["paymentAccountId"] = OrNull(p?["accountId"]);
            row["chequeNumber"] = OrNull(p?["chequeNumber"]);
            row["chequeBank"] = OrNull(p?["chequeBank"]);
            row["chequeClearDate"] = p?["chequeClearDate"];
            row["onlineReference"] = OrNull(p?["onlineReference"]);
            return row;
        }).ToList();
        return Props(new Dictionary<string, object?>
        {
            ["vendors"] = vendors, ["vehicles"] = vehicles, ["purchases"] = rows, ["total"] = total, ["page"] = page, ["pageSize"] = size,
            ["session"] = session, ["accounts"] = accounts,
            ["summary"] = new Dictionary<string, object?>
            {
                ["totalWeight"] = weight, ["totalValue"] = value, ["averageRate"] = weight > 0 ? value / weight : null, ["recordCount"] = total
            }
        });
    }

    private static async Task<IResult> ExpensesAsync(Req r, SessionUser session)
    {
        var mode = BusinessModes.Resolve(r.Query("mode"));
        int page = PageNumber(r), size = PageSize(r);
        var where = new List<string> { "x.\"isArchived\" = FALSE", "x.mode = @mode" };
        var args = new Dictionary<string, object?> { ["mode"] = mode };
        if (r.Query("type") is { Length: > 0 } t) { where.Add("x.type = @type"); args["type"] = t; }
        if (r.Query("vehicleId") is { Length: > 0 } v) { where.Add("EXISTS (SELECT 1 FROM \"ExpenseVehicle\" ev WHERE ev.\"expenseId\" = x.id AND ev.\"vehicleId\" = @vehicleId)"); args["vehicleId"] = v; }
        if (r.Query("employeeId") is { Length: > 0 } e) { where.Add("x.\"employeeId\" = @employeeId"); args["employeeId"] = e; }
        if (r.Query("paymentMethod") is { Length: > 0 } pm) { where.Add("x.\"paymentMethod\"::text = @paymentMethod"); args["paymentMethod"] = pm; }
        AddRange(where, args, "x.\"expenseDate\"", r);
        var clause = string.Join(" AND ", where);
        var db = r.Db;
        args["skip"] = (long)((page - 1) * size);
        args["take"] = (long)size;
        var expenses = await db.QueryAsync($"""SELECT x.* FROM "Expense" x WHERE {clause} ORDER BY x."expenseDate" DESC, x."createdAt" DESC OFFSET @skip LIMIT @take""", args);
        await db.IncludeManyAsync(expenses, "vehicles", "ExpenseVehicle", "expenseId");
        await db.IncludeOneAsync(expenses.SelectMany(x => (List<Row>)x["vehicles"]!).ToList(), "vehicle", "Vehicle", "vehicleId", """ "vehicleNumber" """);
        await db.IncludeOneAsync(expenses, "employee", "Employee", "employeeId", "name");
        await db.IncludeReverseOneAsync(expenses, "payment", "Payment", "expenseId",
            """ "accountId", "paymentMethod", "chequeNumber", "chequeBank", "chequeClearDate", "onlineReference" """);
        var total = await db.ScalarAsync<long>($"""SELECT count(*) FROM "Expense" x WHERE {clause}""", args);
        var vehicles = await db.QueryAsync("""SELECT id, "vehicleNumber" FROM "Vehicle" WHERE "isActive" = TRUE AND "isArchived" = FALSE AND mode = @mode""", new { mode });
        var employees = await db.QueryAsync("""SELECT id, name FROM "Employee" WHERE "isActive" = TRUE AND "isArchived" = FALSE AND mode = @mode""", new { mode });
        var accounts = await SettlementAccountsAsync(db);
        var categories = await db.QueryAsync("""SELECT name FROM "ExpenseCategory" ORDER BY name ASC""");
        var rows = expenses.Select(x =>
        {
            var p = x["payment"] as Row;
            var row = x.Without("payment");
            row["amount"] = x.Num("amount");
            row["accountId"] = OrNull(p?["accountId"]);
            row["paymentMethod"] = OrNull(p?["paymentMethod"]) ?? x["paymentMethod"];
            row["chequeNumber"] = OrNull(p?["chequeNumber"]) ?? x["chequeNumber"];
            row["chequeBank"] = OrNull(p?["chequeBank"]) ?? x["chequeBank"];
            row["chequeClearDate"] = p?["chequeClearDate"] ?? x["chequeClearDate"];
            row["onlineRef"] = OrNull(p?["onlineReference"]) ?? x["onlineRef"];
            return row;
        }).ToList();
        return Props(new Dictionary<string, object?>
        {
            ["expenses"] = rows, ["total"] = total, ["page"] = page, ["pageSize"] = size, ["vehicles"] = vehicles, ["employees"] = employees,
            ["accounts"] = accounts,
            ["expenseCategories"] = categories.Select(c => new Dictionary<string, object?> { ["value"] = c.Str("name"), ["label"] = Text.FromUpperSnake(c.Str("name")) }).ToList(),
            ["session"] = session
        });
    }

    private static async Task<List<Row>> PartiesWithOpeningAsync(Db db, string table, string partyColumn, string where, Dictionary<string, object?> args, bool vendor)
    {
        var rows = await db.QueryAsync($"""SELECT t.* FROM "{table}" t WHERE {where} ORDER BY t."createdAt" DESC OFFSET @skip LIMIT @take""", args);
        if (vendor)
            await db.IncludeOneAsync(rows, "createdBy", "User", "createdById", "name");
        foreach (var row in rows)
        {
            var latest = await db.QueryAsync(
                $"""SELECT date, debit, credit FROM "LedgerEntry" WHERE "{partyColumn}" = @id AND "transactionType" = 'OPENING_BALANCE' AND "isArchived" = FALSE ORDER BY date DESC, "createdAt" DESC LIMIT 1""",
                new { id = row.Str("id") });
            row["ledgerEntries"] = latest;
        }
        return rows;
    }

    private static async Task<IResult> CustomersAsync(Req r, SessionUser session)
    {
        var mode = BusinessModes.Resolve(r.Query("mode"));
        int page = PageNumber(r), size = PageSize(r);
        var where = new List<string> { "t.\"isActive\" = TRUE", "t.\"isArchived\" = FALSE", "t.mode = @mode" };
        var args = new Dictionary<string, object?> { ["mode"] = mode, ["skip"] = (long)((page - 1) * size), ["take"] = (long)size };
        if (r.Query("type") is { Length: > 0 } type) { where.Add("t.type::text = @type"); args["type"] = type; }
        if (r.Query("city") is { Length: > 0 } city) { where.Add("t.city ILIKE @city"); args["city"] = "%" + Numbers.EscapeLike(city) + "%"; }
        if (r.Query("search") is { Length: > 0 } q) { where.Add("t.name ILIKE @search"); args["search"] = "%" + Numbers.EscapeLike(q) + "%"; }
        var clause = string.Join(" AND ", where);
        var rows = await PartiesWithOpeningAsync(r.Db, "Customer", "customerId", clause, args, vendor: false);
        var total = await r.Db.ScalarAsync<long>($"""SELECT count(*) FROM "Customer" t WHERE {clause}""", args);
        var cities = await r.Db.QueryAsync("""SELECT DISTINCT ON (city) city FROM "Customer" WHERE "isActive" = TRUE AND "isArchived" = FALSE AND mode = @mode AND city IS NOT NULL""", new { mode });
        return Props(new Dictionary<string, object?>
        {
            ["customers"] = rows.Select(c =>
            {
                var latest = ((List<Row>)c["ledgerEntries"]!).FirstOrDefault();
                var row = c.Clone();
                row["createdAt"] = Dates.Iso(c.Date("createdAt"));
                row["updatedAt"] = Dates.Iso(c.Date("updatedAt"));
                row["creditLimit"] = c.NumN("creditLimit");
                row["openingBalance"] = PartyOpeningBalance.CustomerValue(latest);
                row["openingBalanceDate"] = latest is null ? null : Dates.Iso(latest.Date("date"));
                row["ledgerEntries"] = ((List<Row>)c["ledgerEntries"]!).Select(l => new Dictionary<string, object?>
                {
                    ["date"] = Dates.Iso(l.Date("date")), ["debit"] = l.Num("debit"), ["credit"] = l.Num("credit")
                }).ToList();
                return row;
            }).ToList(),
            ["total"] = total, ["page"] = page, ["pageSize"] = size,
            ["cities"] = cities.Select(c => c.StrN("city")).Where(c => !string.IsNullOrEmpty(c)).ToList(), ["session"] = session
        });
    }

    private static async Task<IResult> VendorsAsync(Req r, SessionUser session)
    {
        var mode = BusinessModes.Resolve(r.Query("mode"));
        int page = PageNumber(r), size = PageSize(r);
        var where = new List<string> { "t.\"isActive\" = TRUE", "t.\"isArchived\" = FALSE", "t.mode = @mode" };
        var args = new Dictionary<string, object?> { ["mode"] = mode, ["skip"] = (long)((page - 1) * size), ["take"] = (long)size };
        if (r.Query("city") is { Length: > 0 } city) { where.Add("t.city ILIKE @city"); args["city"] = "%" + Numbers.EscapeLike(city) + "%"; }
        if (r.Query("search") is { Length: > 0 } q) { where.Add("(t.\"personName\" ILIKE @search OR t.\"companyName\" ILIKE @search)"); args["search"] = "%" + Numbers.EscapeLike(q) + "%"; }
        var clause = string.Join(" AND ", where);
        var rows = await PartiesWithOpeningAsync(r.Db, "Vendor", "vendorId", clause, args, vendor: true);
        var total = await r.Db.ScalarAsync<long>($"""SELECT count(*) FROM "Vendor" t WHERE {clause}""", args);
        var cities = await r.Db.QueryAsync("""SELECT DISTINCT ON (city) city FROM "Vendor" WHERE "isActive" = TRUE AND "isArchived" = FALSE AND mode = @mode AND city IS NOT NULL""", new { mode });
        return Props(new Dictionary<string, object?>
        {
            ["vendors"] = rows.Select(c =>
            {
                var latest = ((List<Row>)c["ledgerEntries"]!).FirstOrDefault();
                var row = c.Clone();
                row["createdAt"] = Dates.Iso(c.Date("createdAt"));
                row["updatedAt"] = Dates.Iso(c.Date("updatedAt"));
                row["openingBalance"] = PartyOpeningBalance.VendorValue(latest);
                row["openingBalanceDate"] = latest is null ? null : Dates.Iso(latest.Date("date"));
                row["ledgerEntries"] = ((List<Row>)c["ledgerEntries"]!).Select(l => new Dictionary<string, object?>
                {
                    ["date"] = Dates.Iso(l.Date("date")), ["debit"] = l.Num("debit"), ["credit"] = l.Num("credit")
                }).ToList();
                return row;
            }).ToList(),
            ["total"] = total, ["page"] = page, ["pageSize"] = size,
            ["cities"] = cities.Select(c => c.StrN("city")).Where(c => !string.IsNullOrEmpty(c)).ToList(), ["session"] = session
        });
    }

    private static async Task<IResult> VehiclesAsync(Req r, SessionUser session)
    {
        var mode = BusinessModes.Resolve(r.Query("mode"));
        int page = PageNumber(r), size = PageSize(r);
        var where = new List<string> { "\"isActive\" = TRUE", "\"isArchived\" = FALSE", "mode = @mode" };
        var args = new Dictionary<string, object?> { ["mode"] = mode, ["skip"] = (long)((page - 1) * size), ["take"] = (long)size };
        if (r.Query("type") is { Length: > 0 } type) { where.Add("\"vehicleType\" = @type"); args["type"] = type; }
        if (r.Query("search") is { Length: > 0 } q) { where.Add("(\"vehicleNumber\" ILIKE @search OR \"driverName\" ILIKE @search)"); args["search"] = "%" + Numbers.EscapeLike(q) + "%"; }
        var clause = string.Join(" AND ", where);
        var vehicles = await r.Db.QueryAsync($"""SELECT * FROM "Vehicle" WHERE {clause} ORDER BY "createdAt" DESC OFFSET @skip LIMIT @take""", args);
        var total = await r.Db.ScalarAsync<long>($"""SELECT count(*) FROM "Vehicle" WHERE {clause}""", args);
        return Props(new Dictionary<string, object?>
        {
            ["vehicles"] = vehicles.Select(v => v.Clone().With("capacityKg", v.Num("capacityKg"))).ToList(), ["total"] = total,
            ["page"] = page, ["pageSize"] = size, ["session"] = session
        });
    }

    private static async Task<IResult> EmployeesAsync(Req r, SessionUser session)
    {
        var mode = BusinessModes.Resolve(r.Query("mode"));
        int page = PageNumber(r), size = PageSize(r);
        var where = new List<string> { "\"isActive\" = TRUE", "\"isArchived\" = FALSE", "mode = @mode" };
        var args = new Dictionary<string, object?> { ["mode"] = mode, ["skip"] = (long)((page - 1) * size), ["take"] = (long)size };
        if (r.Query("salaryType") is { Length: > 0 } st) { where.Add("\"salaryType\"::text = @salaryType"); args["salaryType"] = st; }
        if (r.Query("search") is { Length: > 0 } q) { where.Add("name ILIKE @search"); args["search"] = "%" + Numbers.EscapeLike(q) + "%"; }
        var clause = string.Join(" AND ", where);
        var employees = await r.Db.QueryAsync($"""SELECT * FROM "Employee" WHERE {clause} ORDER BY "createdAt" DESC OFFSET @skip LIMIT @take""", args);
        await r.Db.IncludeOneAsync(employees, "vehicle", "Vehicle", "vehicleId", """ "vehicleNumber" """);
        var total = await r.Db.ScalarAsync<long>($"""SELECT count(*) FROM "Employee" WHERE {clause}""", args);
        var vehicles = await r.Db.QueryAsync("""SELECT id, "vehicleNumber" FROM "Vehicle" WHERE "isActive" = TRUE AND "isArchived" = FALSE AND mode = @mode""", new { mode });
        return Props(new Dictionary<string, object?>
        {
            ["employees"] = employees.Select(e => e.Clone().With("salaryAmount", e.Num("salaryAmount"))).ToList(), ["total"] = total,
            ["page"] = page, ["pageSize"] = size, ["vehicles"] = vehicles, ["session"] = session
        });
    }

    // ---------- ledger ----------

    private static async Task<Dictionary<string, object?>> LedgerDepsAsync(Db db, string mode) => new()
    {
        ["vendors"] = await db.QueryAsync("""SELECT id, "personName", "companyName" FROM "Vendor" WHERE "isActive" = TRUE AND "isArchived" = FALSE AND mode = @mode ORDER BY "personName" ASC""", new { mode }),
        ["customers"] = await db.QueryAsync("""SELECT id, name FROM "Customer" WHERE "isActive" = TRUE AND "isArchived" = FALSE AND mode = @mode ORDER BY name ASC""", new { mode }),
        ["accounts"] = await SettlementAccountsAsync(db),
        ["vehicles"] = await db.QueryAsync("""SELECT id, "vehicleNumber" FROM "Vehicle" WHERE "isActive" = TRUE AND "isArchived" = FALSE AND mode = @mode ORDER BY "vehicleNumber" ASC""", new { mode }),
        ["employees"] = await db.QueryAsync("""SELECT id, name FROM "Employee" WHERE "isActive" = TRUE AND "isArchived" = FALSE AND mode = @mode ORDER BY name ASC""", new { mode })
    };

    private static async Task<IResult> LedgerPageAsync(Req r, SessionUser session)
    {
        var mode = BusinessModes.Resolve(r.Query("mode"));
        int page = PageNumber(r), size = PageSize(r);
        var skip = (page - 1) * size;
        var db = r.Db;
        string? Q(string k) => r.Query(k) is { Length: > 0 } v ? v : null;
        var hasFilter = Q("customerId") is not null || Q("vendorId") is not null || Q("expenseType") is not null || Q("vehicleId") is not null;
        var month = Dates.CurrentMonthRange();
        var props = new Dictionary<string, object?>();
        if (!hasFilter)
        {
            var deps = await LedgerDepsAsync(db, mode);
            props["mode"] = mode;
            props["ledger"] = new List<object>();
            props["total"] = 0;
            props["openingBalance"] = 0;
            props["page"] = page;
            props["pageSize"] = size;
            foreach (var (k, v) in deps) props[k] = v;
            props["hasEntityFilter"] = false;
            props["session"] = session;
            props["vehicleId"] = Q("vehicleId") ?? "";
            return Props(props);
        }
        var where = new List<string> { "le.\"ledgerType\" = 'B2C'", "le.mode = @mode", "le.\"isArchived\" = FALSE", PartyBalance.LedgerFilter.Replace("\"transactionType\"", "le.\"transactionType\"").Replace("\"paymentId\"", "le.\"paymentId\"").Replace("\"b2cSaleId\"", "le.\"b2cSaleId\"").Replace("\"b2cPurchaseId\"", "le.\"b2cPurchaseId\"").Replace("\"expenseId\"", "le.\"expenseId\"") };
        var args = new Dictionary<string, object?> { ["mode"] = mode };
        if (Q("customerId") is { } cid) { where.Add("le.\"customerId\" = @customerId"); args["customerId"] = cid; }
        if (Q("vendorId") is { } vid) { where.Add("le.\"vendorId\" = @vendorId"); args["vendorId"] = vid; }
        if (Q("expenseType") is { } et)
        {
            where.Add("le.\"transactionType\" = 'EXPENSE'");
            if (et != "all") { where.Add("le.\"expenseId\" IN (SELECT x.id FROM \"Expense\" x WHERE x.type = @expenseType AND x.id IS NOT NULL)"); args["expenseType"] = et; }
        }
        if (Q("vehicleId") is { } vh)
        {
            where.Add("""(le."b2cPurchaseId" IN (SELECT p.id FROM "B2CPurchase" p WHERE p."vehicleId" = @vehicleId) OR le."b2cSaleId" IN (SELECT s.id FROM "B2CSale" s WHERE s."vehicleId" = @vehicleId) OR le."expenseId" IN (SELECT ev."expenseId" FROM "ExpenseVehicle" ev WHERE ev."vehicleId" = @vehicleId))""");
            args["vehicleId"] = vh;
        }
        var fromDate = Q("fromDate") ?? (Q("date") is not null ? null : month.FromDate);
        var toDate = Q("toDate") ?? (Q("date") is not null ? null : month.ToDate);
        var range = Dates.RangeFilter(Q("date"), fromDate, toDate);
        var baseWhere = new List<string>(where);
        if (range?.Gte is { } gte) { where.Add("le.date >= @gte"); args["gte"] = gte; }
        if (range?.Lte is { } lte) { where.Add("le.date <= @lte"); args["lte"] = lte; }
        var clause = string.Join(" AND ", where);
        const string order = "le.date ASC, le.\"createdAt\" ASC, le.id ASC";
        args["skip"] = (long)skip;
        args["take"] = (long)size;
        var entries = await db.QueryAsync($"""SELECT le.* FROM "LedgerEntry" le WHERE {clause} ORDER BY {order} OFFSET @skip LIMIT @take""", args);
        var total = await db.ScalarAsync<long>($"""SELECT count(*) FROM "LedgerEntry" le WHERE {clause}""", args);
        double before = 0;
        if (skip > 0)
            before = (await db.QueryAsync($"""SELECT debit, credit FROM "LedgerEntry" le WHERE {clause} ORDER BY {order} LIMIT @skip""", args))
                .Aggregate(0d, (acc, x) => acc + x.Num("debit") - x.Num("credit"));
        double prior = 0;
        if (range?.Gte is not null)
        {
            var sums = await db.FirstAsync($"""SELECT SUM(le.debit) AS d, SUM(le.credit) AS c FROM "LedgerEntry" le WHERE {string.Join(" AND ", baseWhere)} AND le.date < @gte""", args);
            prior = (sums?.NumN("d") ?? 0) - (sums?.NumN("c") ?? 0);
        }
        await db.IncludeOneAsync(entries, "vendor", "Vendor", "vendorId", """id, "personName", "companyName" """);
        await db.IncludeOneAsync(entries, "customer", "Customer", "customerId", "id, name");
        await db.IncludeOneAsync(entries, "expense", "Expense", "expenseId");
        await db.IncludeOneAsync(entries, "b2cPurchase", "B2CPurchase", "b2cPurchaseId");
        await db.IncludeOneAsync(entries, "b2cSale", "B2CSale", "b2cSaleId");
        await db.IncludeOneAsync(entries, "payment", "Payment", "paymentId", """ "paymentNumber" """);
        var expenses = entries.Select(e => e["expense"] as Row).OfType<Row>().ToList();
        await db.IncludeManyAsync(expenses, "vehicles", "ExpenseVehicle", "expenseId");
        await db.IncludeOneAsync(expenses.SelectMany(x => (List<Row>)x["vehicles"]!).ToList(), "vehicle", "Vehicle", "vehicleId", """ "vehicleNumber" """);
        await db.IncludeOneAsync(expenses, "employee", "Employee", "employeeId", "name");
        await db.IncludeReverseOneAsync(expenses, "payment", "Payment", "expenseId");
        var purchases = entries.Select(e => e["b2cPurchase"] as Row).OfType<Row>().ToList();
        await db.IncludeReverseOneAsync(purchases, "payment", "Payment", "b2cPurchaseId");
        await db.IncludeOneAsync(purchases, "vehicle", "Vehicle", "vehicleId", """ "vehicleNumber" """);
        var sales = entries.Select(e => e["b2cSale"] as Row).OfType<Row>().ToList();
        await db.IncludeReverseOneAsync(sales, "payment", "Payment", "b2cSaleId");
        await db.IncludeOneAsync(sales, "vehicle", "Vehicle", "vehicleId", """ "vehicleNumber" """);
        var deps2 = await LedgerDepsAsync(db, mode);
        var company = await SystemSettings.PublicAsync(db);

        var ledger = entries.Select(a =>
        {
            Dictionary<string, object?>? purchase = null;
            if (a["b2cPurchase"] is Row p)
            {
                var pay = p["payment"] as Row;
                purchase = new()
                {
                    ["id"] = p["id"], ["purchaseNumber"] = p["purchaseNumber"], ["purchaseDate"] = p["purchaseDate"], ["vendorId"] = p["vendorId"],
                    ["vehicleId"] = p["vehicleId"], ["vehicle"] = p["vehicle"], ["weightKg"] = p.Num("weightKg"), ["ratePerKg"] = p.Num("ratePerKg"),
                    ["totalCost"] = p.Num("totalCost"), ["notes"] = p["notes"], ["paidAmount"] = pay?.Num("amount") ?? 0,
                    ["paymentMethod"] = pay?["paymentMethod"], ["paymentAccountId"] = pay?["accountId"], ["chequeNumber"] = pay?["chequeNumber"],
                    ["chequeBank"] = pay?["chequeBank"], ["chequeClearDate"] = pay?["chequeClearDate"], ["onlineReference"] = pay?["onlineReference"],
                    ["mode"] = p["mode"]
                };
            }
            Dictionary<string, object?>? sale = null;
            if (a["b2cSale"] is Row s)
            {
                var pay = s["payment"] as Row;
                sale = new()
                {
                    ["id"] = s["id"], ["saleNumber"] = s["saleNumber"], ["saleDate"] = s["saleDate"], ["customerId"] = s["customerId"],
                    ["vehicleId"] = s["vehicleId"], ["vehicle"] = s["vehicle"], ["weightKg"] = s.Num("weightKg"), ["ratePerKg"] = s.Num("ratePerKg"),
                    ["totalAmount"] = s.Num("totalAmount"), ["notes"] = s["notes"], ["receivedAmount"] = pay?.Num("amount") ?? 0,
                    ["paymentMethod"] = pay?["paymentMethod"], ["depositAccountId"] = pay?["accountId"], ["chequeNumber"] = pay?["chequeNumber"],
                    ["chequeBank"] = pay?["chequeBank"], ["chequeClearDate"] = pay?["chequeClearDate"], ["onlineReference"] = pay?["onlineReference"],
                    ["mode"] = s["mode"]
                };
            }
            Dictionary<string, object?>? expense = null;
            if (a["expense"] is Row x)
            {
                var pay = x["payment"] as Row;
                expense = new()
                {
                    ["id"] = x["id"], ["expenseNumber"] = x["expenseNumber"], ["expenseDate"] = Dates.Iso(x.Date("expenseDate")), ["type"] = x["type"],
                    ["amount"] = x.Num("amount"), ["employeeId"] = x["employeeId"], ["paymentMethod"] = x["paymentMethod"],
                    ["chequeNumber"] = x["chequeNumber"], ["chequeBank"] = x["chequeBank"], ["chequeClearDate"] = x["chequeClearDate"] is DateTime cd ? Dates.Iso(cd) : null,
                    ["onlineRef"] = x["onlineRef"], ["notes"] = x["notes"], ["employee"] = x["employee"],
                    ["vehicles"] = ((List<Row>)x["vehicles"]!).Select(v => new Dictionary<string, object?>
                    {
                        ["id"] = v["id"], ["vehicleId"] = v["vehicleId"],
                        ["vehicle"] = v["vehicle"] is Row vr ? new Dictionary<string, object?> { ["vehicleNumber"] = vr["vehicleNumber"] } : null
                    }).ToList(),
                    ["accountId"] = pay?["accountId"], ["mode"] = x["mode"],
                    ["payment"] = pay is null ? null : new Dictionary<string, object?>
                    {
                        ["id"] = pay["id"], ["paymentNumber"] = pay["paymentNumber"], ["amount"] = Math.Abs(pay.Num("amount")),
                        ["paymentMethod"] = pay["paymentMethod"], ["accountId"] = pay["accountId"]
                    }
                };
            }
            var payment = a["payment"] as Row;
            var type = a.Str("transactionType");
            var invoice = type is "PAYMENT" or "RECEIPT"
                ? FirstTruthy(payment?.StrN("paymentNumber"), a.StrN("reference")) ?? "-"
                : FirstTruthy((a["b2cPurchase"] as Row)?.StrN("purchaseNumber"), (a["b2cSale"] as Row)?.StrN("saleNumber"),
                    (a["expense"] as Row)?.StrN("expenseNumber"), a.StrN("reference")) ?? "-";
            return new Dictionary<string, object?>
            {
                ["id"] = a["id"], ["date"] = Dates.Iso(a.Date("date")), ["ledgerType"] = a["ledgerType"], ["transactionType"] = type,
                ["vendorId"] = a["vendorId"], ["customerId"] = a["customerId"], ["reference"] = a["reference"],
                ["weightKg"] = a.NumN("weightKg"), ["ratePerKg"] = a.NumN("ratePerKg"), ["debit"] = a.Num("debit"), ["credit"] = a.Num("credit"),
                ["paymentMethod"] = a["paymentMethod"], ["chequeNumber"] = a["chequeNumber"], ["chequeBank"] = a["chequeBank"],
                ["chequeClearDate"] = a["chequeClearDate"] is DateTime ccd ? Dates.Iso(ccd) : null, ["onlineRef"] = a["onlineRef"],
                ["notes"] = a["notes"], ["createdAt"] = Dates.Iso(a.Date("createdAt")), ["createdById"] = a["createdById"],
                ["b2cPurchaseId"] = a["b2cPurchaseId"], ["b2cSaleId"] = a["b2cSaleId"], ["expenseId"] = a["expenseId"], ["accountId"] = a["accountId"],
                ["paymentId"] = a["paymentId"], ["mode"] = a["mode"], ["vendor"] = a["vendor"], ["customer"] = a["customer"],
                ["b2cPurchase"] = purchase, ["b2cSale"] = sale, ["expense"] = expense,
                ["paymentNumber"] = FirstTruthy(payment?.StrN("paymentNumber")), ["invoiceNumber"] = invoice
            };
        }).ToList();
        props["mode"] = mode;
        props["ledger"] = ledger;
        props["total"] = total;
        props["openingBalance"] = prior + before;
        props["page"] = page;
        props["pageSize"] = size;
        foreach (var (k, v) in deps2) props[k] = v;
        props["hasEntityFilter"] = true;
        props["companyInfo"] = company;
        props["session"] = session;
        props["defaultFromDate"] = fromDate ?? month.FromDate;
        props["defaultToDate"] = toDate ?? month.ToDate;
        props["vehicleId"] = Q("vehicleId") ?? "";
        return Props(props);
    }

    private static string? FirstTruthy(params string?[] values) => values.FirstOrDefault(v => !string.IsNullOrEmpty(v));

    // ---------- cash & bank ledger ----------

    private static async Task<IResult> CashBankLedgerAsync(Req r, SessionUser session)
    {
        var mode = BusinessModes.Resolve(r.Query("mode"));
        var db = r.Db;
        var page = Math.Max(1, (int)Js.NumberOr(r.Query("page"), 1));
        var size = Math.Max(1, (int)Js.NumberOr(r.Query("pageSize"), 50));
        var skip = (page - 1) * size;
        var filter = r.Query("transactionFilter") is "opening_balance" or "cash_bank_transfer" or "mode_transfer" or "owner_withdrawal" or "expense" or "vendor_payment" or "customer_receipt"
            ? r.Query("transactionFilter") : null;
        var accounts = await db.QueryAsync("""SELECT * FROM "ChartOfAccounts" WHERE "accountSubType" IN ('CASH', 'BANK') ORDER BY "isActive" DESC, code ASC""");
        var company = await SystemSettings.PublicAsync(db);
        if (accounts.Count == 0)
        {
            return Props(new Dictionary<string, object?>
            {
                ["mode"] = mode, ["accounts"] = new List<object>(), ["entries"] = new List<object>(), ["openingBalance"] = 0, ["total"] = 0,
                ["page"] = page, ["pageSize"] = size, ["selectedAccountId"] = "", ["selectedTransactionFilter"] = filter ?? "all",
                ["dialogDeps"] = null, ["companyInfo"] = company, ["session"] = session
            });
        }
        var accountId = accounts.Any(a => a.Str("id") == r.Query("accountId")) ? r.Query("accountId")! : accounts[0].Str("id");
        var startDate = r.Query("startDate");
        var endDate = r.Query("endDate");
        var range = Dates.RangeFilter(null, startDate, endDate);
        DateTime gte, lte;
        if (range is not null)
        {
            gte = range.Gte!.Value;
            lte = range.Lte!.Value;
        }
        else
        {
            // new Date(y, m, 1) / new Date(start + "T00:00:00") in the server timezone
            var local = Dates.ToLocal(DateTime.UtcNow);
            gte = !string.IsNullOrEmpty(startDate) ? Dates.ParseJsDate(startDate + "T00:00:00") ?? DateTime.MinValue
                : TimeZoneInfo.ConvertTimeToUtc(new DateTime(local.Year, local.Month, 1), Dates.Zone);
            lte = !string.IsNullOrEmpty(endDate) ? Dates.ParseJsDate(endDate + "T23:59:59") ?? DateTime.MaxValue : Dates.UtcNow;
        }
        var filterSql = filter switch
        {
            "opening_balance" => "AND g.reference LIKE 'JV-OPEN-%'",
            "cash_bank_transfer" => "AND g.reference LIKE 'JV-CBT-%'",
            "mode_transfer" => "AND g.reference LIKE 'MTR-%'",
            "owner_withdrawal" => "AND g.reference LIKE 'JV-OWN-%'",
            "expense" => """AND g."journalId" IN (SELECT j.id FROM "JournalEntry" j WHERE j."journalType" = 'CASH_DISBURSEMENT' AND EXISTS (SELECT 1 FROM "Payment" p WHERE p."journalEntryId" = j.id AND p."expenseId" IS NOT NULL))""",
            "vendor_payment" => """AND g."journalId" IN (SELECT j.id FROM "JournalEntry" j WHERE j."journalType" = 'CASH_DISBURSEMENT' AND EXISTS (SELECT 1 FROM "Payment" p WHERE p."journalEntryId" = j.id AND p."expenseId" IS NULL))""",
            "customer_receipt" => """AND g."journalId" IN (SELECT j.id FROM "JournalEntry" j WHERE j."journalType" = 'CASH_RECEIPT')""",
            _ => ""
        };
        var baseWhere = $"""g."accountId" = @accountId AND g."isArchived" = FALSE AND g.mode = @mode {filterSql}""";
        var args = new Dictionary<string, object?> { ["accountId"] = accountId, ["mode"] = mode, ["gte"] = gte, ["lte"] = lte, ["skip"] = (long)skip, ["take"] = (long)size };
        var where = baseWhere + " AND g.date >= @gte AND g.date <= @lte";
        const string order = "g.date ASC, g.\"createdAt\" ASC, g.id ASC";
        var entries = await db.QueryAsync($"""SELECT g.* FROM "GeneralLedgerEntry" g WHERE {where} ORDER BY {order} OFFSET @skip LIMIT @take""", args);
        var total = await db.ScalarAsync<long>($"""SELECT count(*) FROM "GeneralLedgerEntry" g WHERE {where}""", args);
        double before = 0;
        if (skip > 0)
            before = (await db.QueryAsync($"""SELECT debit, credit FROM "GeneralLedgerEntry" g WHERE {where} ORDER BY {order} LIMIT @skip""", args))
                .Aggregate(0d, (acc, x) => acc + x.Num("debit") - x.Num("credit"));
        var priorSums = await db.FirstAsync($"""SELECT SUM(g.debit) AS d, SUM(g.credit) AS c FROM "GeneralLedgerEntry" g WHERE {baseWhere} AND g.date < @gte""", args);
        var opening = (priorSums?.NumN("d") ?? 0) - (priorSums?.NumN("c") ?? 0) + before;
        await db.IncludeOneAsync(entries, "vendor", "Vendor", "vendorId");
        await db.IncludeOneAsync(entries, "customer", "Customer", "customerId");
        await db.IncludeOneAsync(entries, "employee", "Employee", "employeeId");
        await db.IncludeOneAsync(entries, "journal", "JournalEntry", "journalId");
        var journals = entries.Select(e => e["journal"] as Row).OfType<Row>().ToList();
        foreach (var j in journals)
            j["lines"] = await AccountOpeningBalance.JournalLinesAsync(db, j.Str("id"));
        await db.IncludeReverseOneAsync(journals, "payment", "Payment", "journalEntryId");
        var payments = journals.Select(j => j["payment"] as Row).OfType<Row>().ToList();
        await db.IncludeOneAsync(payments, "b2cPurchase", "B2CPurchase", "b2cPurchaseId");
        await db.IncludeOneAsync(payments, "b2cSale", "B2CSale", "b2cSaleId");
        await db.IncludeOneAsync(payments, "expense", "Expense", "expenseId");
        var journalIds = entries.Select(e => e.StrN("journalId") ?? "").ToArray();
        var transfers = await db.QueryAsync(
            """SELECT id, "transferNumber", "fromMode", "toMode", "fromJournalId", "toJournalId", "fromAccountId", "toAccountId" FROM "ModeTransfer" WHERE "isArchived" = FALSE AND ("fromJournalId" = ANY(@journalIds) OR "toJournalId" = ANY(@journalIds))""",
            new { journalIds });
        await db.IncludeOneAsync(transfers, "fromAccount", "ChartOfAccounts", "fromAccountId", """id, code, name, "accountSubType" """);
        await db.IncludeOneAsync(transfers, "toAccount", "ChartOfAccounts", "toAccountId", """id, code, name, "accountSubType" """);
        var byJournal = new Dictionary<string, (Row Transfer, string Side)>();
        foreach (var t in transfers)
        {
            byJournal[t.Str("fromJournalId")] = (t, "from");
            byJournal[t.Str("toJournalId")] = (t, "to");
        }
        var running = opening;
        var rows = entries.Select(a =>
        {
            var debit = a.Num("debit");
            var credit = a.Num("credit");
            running += debit - credit;
            var party = "-";
            if (a["vendor"] is Row v)
                party = v.Str("personName") + (v.StrN("companyName") is { Length: > 0 } cn ? $" ({cn})" : "");
            else if (a["customer"] is Row c)
                party = c.Str("name");
            else if (a["employee"] is Row emp)
                party = emp.Str("name");
            var journal = a["journal"] as Row;
            var payment = journal?["payment"] as Row;
            var paid = payment is not null ? Math.Abs(payment.Num("amount")) : 0;
            var lines = journal?["lines"] as List<Row>;
            var debitLine = lines?.FirstOrDefault(l => l.Dec("debit") > 0);
            var creditLine = lines?.FirstOrDefault(l => l.Dec("credit") > 0);
            (Row Transfer, string Side)? transfer = journal is not null && byJournal.TryGetValue(journal.Str("id"), out var tr) ? tr : null;
            string? type = null;
            var number = journal?.StrN("journalNumber");
            if (number?.StartsWith("JV-OPEN-", StringComparison.Ordinal) == true) { type = "OPENING_BALANCE"; party = "Owner Capital"; }
            else if (transfer is { } t)
            {
                type = "MODE_TRANSFER";
                party = t.Side == "from"
                    ? $"To {BusinessModes.DisplayLabel(t.Transfer.Str("toMode"))} • {((Row)t.Transfer["toAccount"]!).Str("name")}"
                    : $"From {BusinessModes.DisplayLabel(t.Transfer.Str("fromMode"))} • {((Row)t.Transfer["fromAccount"]!).Str("name")}";
            }
            else if (number?.StartsWith("JV-CBT-", StringComparison.Ordinal) == true)
            {
                type = "CASH_BANK_TRANSFER";
                var other = debitLine?.StrN("accountId") == a.StrN("accountId") ? creditLine?["account"] as Row : debitLine?["account"] as Row;
                if (other is not null) party = other.Str("name");
            }
            else if (number?.StartsWith("JV-OWN-", StringComparison.Ordinal) == true) { type = "OWNER_WITHDRAWAL"; party = "Owner Capital"; }
            else if (number?.StartsWith("JV-ADJ-", StringComparison.Ordinal) == true) type = "PARTY_ADJUSTMENT";
            else if (journal is not null)
            {
                type = journal.Str("journalType") switch
                {
                    "SALES" => "SALE", "CASH_RECEIPT" => "CUSTOMER_RECEIPT", "PURCHASE" => "PURCHASE",
                    "CASH_DISBURSEMENT" => payment?.StrN("expenseId") is { Length: > 0 } ? "EXPENSE" : "VENDOR_PAYMENT",
                    _ => null
                };
            }
            var purchase = payment?["b2cPurchase"] as Row;
            var sale = payment?["b2cSale"] as Row;
            var expense = payment?["expense"] as Row;
            var invoice = FirstTruthy(transfer?.Transfer.StrN("transferNumber"), purchase?.StrN("purchaseNumber"), sale?.StrN("saleNumber"),
                expense?.StrN("expenseNumber"), payment?.StrN("paymentNumber"), number, a.StrN("reference")) ?? "-";
            string? IsoOrNull(object? d) => d is DateTime dt ? Dates.Iso(dt) : null;
            return new Dictionary<string, object?>
            {
                ["id"] = a["id"], ["date"] = Dates.Iso(a.Date("date")), ["description"] = a["description"], ["reference"] = a["reference"],
                ["debit"] = debit, ["credit"] = credit, ["balance"] = running, ["partyName"] = party, ["transactionType"] = type,
                ["invoiceNumber"] = invoice, ["paymentNumber"] = FirstTruthy(payment?.StrN("paymentNumber")), ["journalId"] = FirstTruthy(journal?.StrN("id")),
                ["accountOpeningBalance"] = type == "OPENING_BALANCE" && journal is not null ? new { id = journal.Str("id"), mode = a.Str("mode") } : null,
                ["cashBankTransfer"] = type == "CASH_BANK_TRANSFER" && journal is not null ? new { id = journal.Str("id"), mode = a.Str("mode") } : null,
                ["modeTransfer"] = type == "MODE_TRANSFER" && transfer is { } mt ? new { id = mt.Transfer.Str("id"), mode = a.Str("mode") } : null,
                ["ownerWithdrawal"] = type == "OWNER_WITHDRAWAL" && journal is not null ? new { id = journal.Str("id"), mode = a.Str("mode") } : null,
                ["b2cPurchase"] = purchase is null ? null : new Dictionary<string, object?>
                {
                    ["id"] = purchase["id"], ["purchaseNumber"] = purchase["purchaseNumber"], ["purchaseDate"] = Dates.Iso(purchase.Date("purchaseDate")),
                    ["vendorId"] = purchase["vendorId"], ["vehicleId"] = purchase["vehicleId"], ["weightKg"] = purchase.Num("weightKg"),
                    ["ratePerKg"] = purchase.Num("ratePerKg"), ["totalCost"] = purchase.Num("totalCost"), ["notes"] = purchase["notes"],
                    ["paidAmount"] = paid, ["paymentMethod"] = payment!["paymentMethod"], ["paymentAccountId"] = payment["accountId"],
                    ["chequeNumber"] = payment["chequeNumber"], ["chequeBank"] = payment["chequeBank"], ["chequeClearDate"] = IsoOrNull(payment["chequeClearDate"]),
                    ["onlineReference"] = payment["onlineReference"], ["mode"] = purchase["mode"]
                },
                ["b2cSale"] = sale is null ? null : new Dictionary<string, object?>
                {
                    ["id"] = sale["id"], ["saleNumber"] = sale["saleNumber"], ["saleDate"] = Dates.Iso(sale.Date("saleDate")),
                    ["customerId"] = sale["customerId"], ["vehicleId"] = sale["vehicleId"], ["weightKg"] = sale.Num("weightKg"),
                    ["ratePerKg"] = sale.Num("ratePerKg"), ["totalAmount"] = sale.Num("totalAmount"), ["notes"] = sale["notes"],
                    ["receivedAmount"] = paid, ["paymentMethod"] = payment!["paymentMethod"], ["depositAccountId"] = payment["accountId"],
                    ["chequeNumber"] = payment["chequeNumber"], ["chequeBank"] = payment["chequeBank"], ["chequeClearDate"] = IsoOrNull(payment["chequeClearDate"]),
                    ["onlineReference"] = payment["onlineReference"], ["mode"] = sale["mode"]
                },
                ["expense"] = expense is null ? null : new Dictionary<string, object?>
                {
                    ["id"] = expense["id"], ["expenseNumber"] = expense["expenseNumber"], ["expenseDate"] = Dates.Iso(expense.Date("expenseDate")),
                    ["type"] = expense["type"], ["amount"] = expense.Num("amount"), ["employeeId"] = expense["employeeId"], ["notes"] = expense["notes"],
                    ["paymentMethod"] = payment!["paymentMethod"], ["accountId"] = payment["accountId"], ["chequeNumber"] = payment["chequeNumber"],
                    ["chequeBank"] = payment["chequeBank"], ["chequeClearDate"] = IsoOrNull(payment["chequeClearDate"]), ["onlineRef"] = payment["onlineReference"],
                    ["mode"] = expense["mode"]
                },
                ["payment"] = payment is null ? null : new Dictionary<string, object?>
                {
                    ["id"] = payment["id"], ["paymentNumber"] = payment["paymentNumber"],
                    ["type"] = payment.Str("type") is "VENDOR_PAYMENT" or "STANDALONE_VENDOR_PAYMENT" or "EXPENSE_PAYMENT" ? "VENDOR" : "CUSTOMER",
                    ["amount"] = paid, ["paymentMethod"] = payment["paymentMethod"], ["accountId"] = payment["accountId"],
                    ["chequeNumber"] = payment["chequeNumber"], ["chequeBank"] = payment["chequeBank"], ["chequeClearDate"] = IsoOrNull(payment["chequeClearDate"]),
                    ["onlineRef"] = payment["onlineReference"], ["reference"] = payment["reference"], ["notes"] = payment["notes"],
                    ["date"] = Dates.Iso(payment.Date("paymentDate")), ["personId"] = FirstTruthy(payment.StrN("vendorId"), payment.StrN("customerId")),
                    ["mode"] = payment["mode"]
                }
            };
        }).ToList();
        var accountList = accounts.Select(a => a.Pick("id", "name", "code", "accountSubType", "isActive", "description")).ToList();
        var modes = BusinessModes.ActiveValues.ToArray();
        return Props(new Dictionary<string, object?>
        {
            ["mode"] = mode, ["accounts"] = accountList, ["entries"] = rows, ["openingBalance"] = opening, ["total"] = total, ["page"] = page,
            ["pageSize"] = size, ["selectedAccountId"] = accountId, ["selectedTransactionFilter"] = filter ?? "all",
            ["dialogDeps"] = new Dictionary<string, object?>
            {
                ["customers"] = await db.QueryAsync("""SELECT id, name FROM "Customer" WHERE "isActive" = TRUE AND "isArchived" = FALSE AND mode = @mode ORDER BY name ASC""", new { mode }),
                ["vendors"] = await db.QueryAsync("""SELECT id, "personName", "companyName" FROM "Vendor" WHERE "isActive" = TRUE AND "isArchived" = FALSE AND mode = @mode ORDER BY "personName" ASC""", new { mode }),
                ["modeCustomers"] = await db.QueryAsync("""SELECT id, name, mode FROM "Customer" WHERE "isActive" = TRUE AND "isArchived" = FALSE AND mode = ANY(@modes) ORDER BY mode ASC, name ASC""", new { modes }),
                ["modeVendors"] = await db.QueryAsync("""SELECT id, "personName", "companyName", mode FROM "Vendor" WHERE "isActive" = TRUE AND "isArchived" = FALSE AND mode = ANY(@modes) ORDER BY mode ASC, "personName" ASC""", new { modes }),
                ["vehicles"] = await db.QueryAsync("""SELECT id, "vehicleNumber" FROM "Vehicle" WHERE "isActive" = TRUE AND "isArchived" = FALSE AND mode = @mode ORDER BY "vehicleNumber" ASC""", new { mode }),
                ["employees"] = await db.QueryAsync("""SELECT id, name FROM "Employee" WHERE "isActive" = TRUE AND "isArchived" = FALSE AND mode = @mode ORDER BY name ASC""", new { mode }),
                ["accounts"] = accountList
            },
            ["companyInfo"] = company, ["session"] = session
        });
    }

    // ---------- reports & settings ----------

    private static async Task<IResult> TrialBalanceAsync(Req r, SessionUser session)
    {
        var mode = BusinessModes.Resolve(r.Query("mode"));
        var local = Dates.ToLocal(DateTime.UtcNow);
        var date = r.Query("date") is { Length: > 0 } d ? d : $"{local.Year:D4}-{local.Month:D2}-{local.Day:D2}";
        var query = r.Query("q")?.Trim() ?? "";
        var showZero = r.Query("showZero") == "1";
        string[] types = ["ASSET", "LIABILITY", "EQUITY", "REVENUE", "EXPENSE"];
        string[] subTypes =
        [
            "CURRENT_ASSET", "FIXED_ASSET", "INVENTORY", "ACCOUNTS_RECEIVABLE", "CASH", "BANK", "CURRENT_LIABILITY", "LONG_TERM_LIABILITY",
            "ACCOUNTS_PAYABLE", "TAX_PAYABLE", "CAPITAL", "RETAINED_EARNINGS", "DRAWINGS", "SALES_REVENUE", "SERVICE_REVENUE", "OTHER_INCOME",
            "COST_OF_GOODS_SOLD", "OPERATING_EXPENSE", "ADMINISTRATIVE_EXPENSE", "FINANCIAL_EXPENSE"
        ];
        var accountType = r.Query("accountType") is { Length: > 0 } at && types.Contains(at) ? at : "";
        var accountSubType = r.Query("accountSubType") is { Length: > 0 } ast && subTypes.Contains(ast) ? ast : "";
        var index = await Reports.TrialBalanceIndexAsync(r.Db, date, mode);
        var company = await SystemSettings.PublicAsync(r.Db);
        var all = (List<Dictionary<string, object?>>)index["rows"]!;
        var availableTypes = all.Select(x => (string)x["accountType"]!).Distinct().OrderBy(x => x, StringComparer.Ordinal).ToList();
        var scoped = accountType.Length > 0 ? all.Where(x => (string)x["accountType"]! == accountType).ToList() : all;
        var availableSubTypes = scoped.Select(x => (string)x["accountSubType"]!).Distinct().OrderBy(x => x, StringComparer.Ordinal).ToList();
        var q = query.ToLowerInvariant();
        bool Zero(object? v) => Math.Abs((double)v!) < 0.005;
        var rows = all.Where(x =>
            (accountType.Length == 0 || (string)x["accountType"]! == accountType) &&
            (accountSubType.Length == 0 || (string)x["accountSubType"]! == accountSubType) &&
            (q.Length == 0 || ((string)x["code"]!).ToLowerInvariant().Contains(q) || ((string)x["name"]!).ToLowerInvariant().Contains(q)) &&
            (showZero || !Zero(x["totalDebit"]) || !Zero(x["totalCredit"]) || !Zero(x["debitBalance"]) || !Zero(x["creditBalance"]))).ToList();
        double Sum(string key) => rows.Aggregate(0d, (acc, x) => acc + (double)x[key]!);
        var totalDebit = Sum("debitBalance");
        var totalCredit = Sum("creditBalance");
        return Props(new Dictionary<string, object?>
        {
            ["companyInfo"] = company, ["mode"] = mode, ["date"] = date, ["query"] = query, ["showZero"] = showZero, ["accountType"] = accountType,
            ["accountSubType"] = accountSubType, ["availableTypes"] = availableTypes, ["availableSubTypes"] = availableSubTypes, ["rows"] = rows,
            ["filteredSummary"] = new Dictionary<string, object?>
            {
                ["movementTotalDebit"] = Sum("totalDebit"), ["movementTotalCredit"] = Sum("totalCredit"), ["totalDebit"] = totalDebit,
                ["totalCredit"] = totalCredit, ["difference"] = totalDebit - totalCredit, ["accountsShown"] = rows.Count
            },
            ["overallSummary"] = new Dictionary<string, object?>
            {
                ["movementTotalDebit"] = index["movementTotalDebit"], ["movementTotalCredit"] = index["movementTotalCredit"],
                ["totalDebit"] = index["totalDebit"], ["totalCredit"] = index["totalCredit"], ["difference"] = index["difference"],
                ["isBalanced"] = index["isBalanced"], ["accountsWithBalances"] = index["nonZeroAccountCount"]
            },
            ["openingBalanceSummary"] = index["openingBalanceSummary"], ["customerBreakdown"] = index["customerBreakdown"],
            ["vendorBreakdown"] = index["vendorBreakdown"], ["session"] = session
        });
    }

    private static async Task<IResult> ProfitAsync(Req r, SessionUser session)
    {
        var mode = BusinessModes.Resolve(r.Query("mode"));
        var report = await Reports.ProfitReportAsync(r.Db, r.Query("date"), r.Query("fromDate"), r.Query("toDate"), mode);
        var props = new Dictionary<string, object?>(report)
        {
            ["mode"] = mode, ["companyInfo"] = await SystemSettings.PublicAsync(r.Db), ["session"] = session,
            ["initialFilters"] = new Dictionary<string, object?> { ["date"] = r.Query("date"), ["fromDate"] = r.Query("fromDate"), ["toDate"] = r.Query("toDate") }
        };
        return Props(props);
    }

    private static async Task<IResult> SettingsAsync(Req r, SessionUser session)
    {
        var tabs = Access.AccessibleSettingsSections(session);
        if (tabs.Count == 0)
            return Redirect("/no-access");
        var tab = r.Query("tab");
        var active = Access.IsSettingsSection(tab) && tabs.Contains(tab!) ? tab! : tabs[0];
        List<Row> users = [];
        if (Access.Has(session, Resources.SettingsUsers, "canView"))
        {
            users = await r.Db.QueryAsync(
                $"""
                SELECT id, name, email, phone, role, "isFirstAdmin", "isActive", "lastLoginAt", "createdAt", "updatedAt"
                FROM "User" {(session.IsFirstAdmin ? "" : "WHERE \"isFirstAdmin\" = FALSE")} ORDER BY "createdAt" DESC
                """);
            await r.Db.IncludeManyAsync(users, "permissions", "UserPermission", "userId");
        }
        return Props(new Dictionary<string, object?>
        {
            ["users"] = users, ["currentUser"] = session, ["activeTab"] = active, ["accessibleTabs"] = tabs,
            ["googleDriveRedirectUri"] = Environment.GetEnvironmentVariable("GOOGLE_DRIVE_OAUTH_REDIRECT") is { Length: > 0 } u ? u : "http://localhost:4534/api/drive/callback"
        });
    }

    private static async Task<IResult> ActivityLogsAsync(Req r, SessionUser session)
    {
        await r.RequirePermissionAsync(Resources.ActivityLog, "canView");
        var users = await r.Db.QueryAsync("""SELECT id, name, email FROM "User" WHERE "isActive" = TRUE ORDER BY name ASC""");
        return Props(new { users });
    }
}
