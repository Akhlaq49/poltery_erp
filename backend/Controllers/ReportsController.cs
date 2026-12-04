using System.Globalization;
using Poultry.Api.Http;
using Poultry.Domain;
using Poultry.Infrastructure.Database;
using Poultry.Infrastructure.Erp;

/// <summary>app/api/{dashboard/stats,profit,journal,fiscal-period,invoice,search,search/invoice,stock/check,quick-actions/deps,debug/gl-check}</summary>
internal static class ReportsController
{
    private const string SettlementAccountColumns =
        """id, name, code, "accountSubType", "isActive", description, "bankAccountTitle", "bankAccountNumber", "bankIban", "bankSwiftCode", "bankPhoneNumber", "bankBranchCode", "bankBranchAddress" """;

    public static void Map(RouteGroupBuilder api)
    {
        api.MapGet("/dashboard/stats", Api.Handle(async r =>
        {
            try
            {
                await r.RequirePermissionAsync(Resources.Dashboard, "canView");
                var mode = BusinessModes.Resolve(r.Query("mode"));
                var today = Dates.ToLocal(DateTime.UtcNow);
                var start = TimeZoneInfo.ConvertTimeToUtc(DateTime.SpecifyKind(today.Date, DateTimeKind.Unspecified), Dates.Zone);
                var end = TimeZoneInfo.ConvertTimeToUtc(DateTime.SpecifyKind(today.Date.AddDays(1).AddMilliseconds(-1), DateTimeKind.Unspecified), Dates.Zone);
                var db = r.Db;
                var ar = await db.ScalarAsync<string>("""SELECT id FROM "ChartOfAccounts" WHERE code = '1100' AND "isActive" = TRUE LIMIT 1""");
                var ap = await db.ScalarAsync<string>("""SELECT id FROM "ChartOfAccounts" WHERE code = '2100' AND "isActive" = TRUE LIMIT 1""");
                var lifetimeSales = await SumAsync(db, "B2CSale", "totalAmount", mode);
                var lifetimePurchases = await SumAsync(db, "B2CPurchase", "totalCost", mode);
                var lifetimeExpenses = await SumAsync(db, "Expense", "amount", mode);
                var arBalance = ar is not null ? await Reports.AccountBalanceAsync(db, ar, null, mode) : 0;
                var apBalance = ap is not null ? await Reports.AccountBalanceAsync(db, ap, null, mode) : 0;
                var lifetime = await Reports.ProfitAndLossAsync(db, Dates.Utc(1970, 1, 1), end, mode);
                var todayPl = await Reports.ProfitAndLossAsync(db, start, end, mode);
                var liquid = await LiquidFunds.SnapshotAsync(db, mode, end, includeInactive: true);
                var stock = await InventoryService.AvailableStockAsync(db, mode, end);
                var byMode = new Dictionary<string, object?>();
                foreach (var m in BusinessModes.ActiveValues)
                {
                    var pl = await Reports.ProfitAndLossAsync(db, start, end, m);
                    byMode[m] = new Dictionary<string, object?>
                    {
                        ["sales"] = await SumAsync(db, "B2CSale", "totalAmount", m, "saleDate", start, end),
                        ["purchases"] = await SumAsync(db, "B2CPurchase", "totalCost", m, "purchaseDate", start, end),
                        ["expenses"] = await SumAsync(db, "Expense", "amount", m, "expenseDate", start, end),
                        ["revenue"] = pl["totalRevenue"], ["costOfSales"] = pl["costOfSales"], ["operatingExpenses"] = pl["operatingExpenses"],
                        ["netProfit"] = pl["netProfit"]
                    };
                }
                var current = byMode.TryGetValue(mode, out var c) ? (Dictionary<string, object?>)c! : new Dictionary<string, object?>
                {
                    ["sales"] = 0d, ["purchases"] = 0d, ["expenses"] = 0d
                };
                return Req.Json(new Dictionary<string, object?>
                {
                    ["arBalance"] = arBalance, ["apBalance"] = apBalance, ["totalReceivables"] = Math.Max(arBalance, 0),
                    ["totalAdvancesFromCustomers"] = Math.Max(-arBalance, 0), ["totalPayables"] = Math.Max(apBalance, 0),
                    ["totalAdvancesToVendors"] = Math.Max(-apBalance, 0), ["lifetimeSales"] = lifetimeSales, ["lifetimePurchases"] = lifetimePurchases,
                    ["lifetimeExpenses"] = lifetimeExpenses, ["lifetimeRevenue"] = lifetime["totalRevenue"], ["lifetimeCostOfSales"] = lifetime["costOfSales"],
                    ["lifetimeOperatingExpenses"] = lifetime["operatingExpenses"], ["lifetimeNetProfit"] = lifetime["netProfit"],
                    ["todaySales"] = current["sales"], ["todayPurchases"] = current["purchases"], ["todayExpenses"] = current["expenses"],
                    ["todayRevenue"] = todayPl["totalRevenue"], ["todayCostOfSales"] = todayPl["costOfSales"],
                    ["todayOperatingExpenses"] = todayPl["operatingExpenses"], ["todayNetProfit"] = todayPl["netProfit"], ["todayByMode"] = byMode,
                    ["cashBalance"] = liquid.CashBalance, ["bankBalance"] = liquid.BankBalance, ["liquidBalance"] = liquid.LiquidBalance,
                    ["liquidAccounts"] = liquid.Accounts, ["currentStock"] = stock
                });
            }
            catch (Exception e)
            {
                Console.Error.WriteLine("Dashboard stats error: " + e.Message);
                return Req.Error(Api.PrismaMessage(e, "Failed to fetch dashboard stats"), 500);
            }
        }));

        api.MapGet("/profit", Api.Handle(async r =>
        {
            try
            {
                await r.RequirePermissionAsync(Resources.Profit, "canView");
                return Req.Json(await Reports.ProfitReportAsync(r.Db, r.Query("date"), r.Query("fromDate"), r.Query("toDate"), r.Query("mode")));
            }
            catch (Exception e)
            {
                Console.Error.WriteLine("GET /api/profit error: " + e.Message);
                return Req.Error(Api.PrismaMessage(e, "Failed to fetch profit report"), 500);
            }
        }));

        MapJournals(api);
        MapSearch(api);

        api.MapGet("/stock/check", Api.Handle(async r =>
        {
            try
            {
                await r.RequirePermissionAsync(Resources.B2CSale, "canView");
                var mode = BusinessModes.Resolve(r.Query("mode"));
                var date = r.Query("date");
                var exclude = r.Query("excludeSaleId") is { Length: > 0 } x ? x : null;
                var day = !string.IsNullOrEmpty(date) ? Dates.ParseLocalDate(date) : Dates.UtcNow;
                return Req.Json(new { availableStock = await r.Db.TransactionAsync(db => InventoryService.AvailableStockAsync(db, mode, day, exclude)) });
            }
            catch (Exception e)
            {
                return Req.Error(Api.PrismaMessage(e, "Failed to check stock"), 500);
            }
        }));

        api.MapGet("/quick-actions/deps", Api.Handle(async r =>
        {
            try
            {
                if (await r.SessionAsync() is null)
                    return Req.Error("Unauthorized", 401);
                var mode = BusinessModes.Resolve(r.Query("mode"));
                var modes = BusinessModes.ActiveValues.ToArray();
                var db = r.Db;
                return Req.Json(new Dictionary<string, object?>
                {
                    ["customers"] = await db.QueryAsync("""SELECT id, name FROM "Customer" WHERE "isActive" AND NOT "isArchived" AND mode = @mode ORDER BY name ASC""", new { mode }),
                    ["vendors"] = await db.QueryAsync("""SELECT id, "personName", "companyName" FROM "Vendor" WHERE "isActive" AND NOT "isArchived" AND mode = @mode ORDER BY "personName" ASC""", new { mode }),
                    ["modeCustomers"] = await db.QueryAsync("""SELECT id, name, mode FROM "Customer" WHERE "isActive" AND NOT "isArchived" AND mode = ANY(@modes) ORDER BY mode ASC, name ASC""", new { modes }),
                    ["modeVendors"] = await db.QueryAsync("""SELECT id, "personName", "companyName", mode FROM "Vendor" WHERE "isActive" AND NOT "isArchived" AND mode = ANY(@modes) ORDER BY mode ASC, "personName" ASC""", new { modes }),
                    ["vehicles"] = await db.QueryAsync("""SELECT id, "vehicleNumber" FROM "Vehicle" WHERE "isActive" AND NOT "isArchived" AND mode = @mode ORDER BY "vehicleNumber" ASC""", new { mode }),
                    ["employees"] = await db.QueryAsync("""SELECT id, name FROM "Employee" WHERE "isActive" AND NOT "isArchived" AND mode = @mode ORDER BY name ASC""", new { mode }),
                    ["accounts"] = await db.QueryAsync($"""SELECT {SettlementAccountColumns} FROM "ChartOfAccounts" WHERE "accountSubType" IN ('CASH', 'BANK') ORDER BY "isActive" DESC, code ASC""")
                });
            }
            catch (Exception e)
            {
                Console.Error.WriteLine("Quick Actions Deps Error: " + e.Message);
                return Req.Error("Failed to fetch dependencies", 500);
            }
        }));

        api.MapGet("/debug/gl-check", Api.Handle(async r =>
        {
            try
            {
                await r.RequireRoleAsync("ADMIN");
                var gl = await r.Db.ScalarAsync<long>("""SELECT count(*) FROM "GeneralLedgerEntry" """);
                var counts = new Dictionary<string, object?>
                {
                    ["glEntries"] = gl, ["journals"] = await r.Db.ScalarAsync<long>("""SELECT count(*) FROM "JournalEntry" """),
                    ["b2cSales"] = await r.Db.ScalarAsync<long>("""SELECT count(*) FROM "B2CSale" """),
                    ["b2cPurchases"] = await r.Db.ScalarAsync<long>("""SELECT count(*) FROM "B2CPurchase" """),
                    ["expenses"] = await r.Db.ScalarAsync<long>("""SELECT count(*) FROM "Expense" """)
                };
                var recent = await r.Db.QueryAsync(
                    """SELECT e.date, a.code, a.name, e.debit, e.credit, e.balance FROM "GeneralLedgerEntry" e JOIN "ChartOfAccounts" a ON a.id = e."accountId" ORDER BY e.date DESC LIMIT 10""");
                return Req.Json(new Dictionary<string, object?>
                {
                    ["counts"] = counts,
                    ["recentGLEntries"] = recent.Select(e => new Dictionary<string, object?>
                    {
                        ["date"] = e["date"], ["account"] = $"{e.Str("code")} - {e.Str("name")}", ["debit"] = e.Num("debit"),
                        ["credit"] = e.Num("credit"), ["balance"] = e.Num("balance")
                    }).ToList(),
                    ["message"] = gl == 0
                        ? "No GL entries found. Create some transactions (B2C Sales, Purchases, Expenses) to see data in reports."
                        : $"Found {gl} GL entries. Reports should show data."
                });
            }
            catch (Exception e)
            {
                Console.Error.WriteLine("Debug error: " + e.Message);
                return Req.Error("Failed to fetch debug info", 500);
            }
        }));
    }

    private static async Task<double> SumAsync(Db db, string table, string column, string mode, string? dateColumn = null, DateTime? from = null, DateTime? to = null)
    {
        var sum = await db.ScalarAsync<decimal?>(
            $"""SELECT SUM("{column}") FROM "{table}" WHERE "isArchived" = FALSE AND mode = @mode {(dateColumn is not null ? $"AND \"{dateColumn}\" >= @from AND \"{dateColumn}\" <= @to" : "")}""",
            new { mode, from, to });
        return sum is { } s ? (double)s : 0;
    }

    private static void MapJournals(RouteGroupBuilder api)
    {
        api.MapPost("/journal", Api.Handle(async r =>
        {
            try
            {
                var user = await r.RequireRoleAsync("ADMIN");
                var b = await r.BodyAsync();
                var mode = BusinessModes.Resolve(b.Str("mode"));
                var lines = b.Arr("lines");
                if (lines is null || lines.Count < 2)
                    return Req.Error("At least 2 lines required", 400);
                var parsed = lines.Select(l => l as JsObject ?? new JsObject()).ToList();
                var totalDebit = parsed.Aggregate(0d, (acc, l) => acc + Js.Number(l.Get("debit")));
                var totalCredit = parsed.Aggregate(0d, (acc, l) => acc + Js.Number(l.Get("credit")));
                if (!(Math.Abs(totalDebit - totalCredit) < 0.01))
                    return Req.Error("Journal is not balanced", 400);
                var type = b.Str("journalType");
                string[] types = ["GENERAL", "SALES", "PURCHASE", "CASH_RECEIPT", "CASH_DISBURSEMENT", "ADJUSTMENT", "REVERSAL", "DEPRECIATION", "INVENTORY"];
                if (type is null || !types.Contains(type))
                    return Req.Error("Journal type is invalid", 400);
                var accountIds = parsed.Select(l => l.Get("accountId") is string s ? s.Trim() : "").Where(s => s.Length > 0).Distinct().ToArray();
                if (accountIds.Length != parsed.Count)
                    return Req.Error("Each journal line must have a valid account", 400);
                if (await r.Db.ScalarAsync<long>("""SELECT count(*) FROM "ChartOfAccounts" WHERE id = ANY(@accountIds) AND "isActive" = TRUE""", new { accountIds }) != accountIds.Length)
                    return Req.Error("One or more journal accounts are invalid or inactive", 400);
                var autoPost = b.Truthy("autoPost");
                var number = await Numbers.JournalAsync(r.Db, type);
                var journal = await CashBankService.CreateJournalAsync(r.Db, new Dictionary<string, object?>
                {
                    ["journalNumber"] = number, ["journalType"] = type, ["status"] = autoPost ? "APPROVED" : "DRAFT",
                    ["date"] = Dates.ParseLocalDate(b.Get("date")), ["description"] = b.Get("description"), ["totalDebit"] = totalDebit,
                    ["totalCredit"] = totalCredit, ["createdById"] = user.Id, ["approvedById"] = autoPost ? user.Id : null,
                    ["approvedAt"] = autoPost ? Dates.UtcNow : null, ["mode"] = mode
                }, parsed.Select((l, i) => new Dictionary<string, object?>
                {
                    ["accountId"] = l.Get("accountId"), ["lineNumber"] = i + 1, ["description"] = l.Get("description"),
                    ["debit"] = Prisma.ToDecimal(l.Get("debit")), ["credit"] = Prisma.ToDecimal(l.Get("credit"))
                }).ToList());
                await r.Db.IncludeManyAsync([journal], "lines", "JournalLine", "journalId");
                await r.Db.IncludeOneAsync((List<Row>)journal["lines"]!, "account", "ChartOfAccounts", "accountId");
                if (autoPost)
                    await PostJournalAsync(r.Db, journal.Str("id"), user.Id);
                return Req.Json(journal);
            }
            catch (Exception e)
            {
                return Req.Error(e.Message, 500);
            }
        }));

        api.MapGet("/journal", Api.Handle(async r =>
        {
            try
            {
                await r.RequireRoleAsync("ADMIN");
                var mode = BusinessModes.Resolve(r.Query("mode"));
                var page = Js.ParseInt(r.Query("page") is { Length: > 0 } p ? p : "1");
                var size = Js.ParseInt(r.Query("pageSize") is { Length: > 0 } s ? s : "50");
                var where = "mode = @mode" + (r.Query("status") is { Length: > 0 } ? " AND status::text = @status" : "") +
                            (r.Query("type") is { Length: > 0 } ? " AND \"journalType\"::text = @type" : "");
                var args = new { mode, status = r.Query("status") ?? "", type = r.Query("type") ?? "", skip = (long)((page - 1) * size), take = (long)size };
                var journals = await r.Db.QueryAsync($"""SELECT * FROM "JournalEntry" WHERE {where} ORDER BY date DESC OFFSET @skip LIMIT @take""", args);
                await r.Db.IncludeManyAsync(journals, "lines", "JournalLine", "journalId");
                await r.Db.IncludeOneAsync(journals.SelectMany(j => (List<Row>)j["lines"]!).ToList(), "account", "ChartOfAccounts", "accountId");
                var total = await r.Db.ScalarAsync<long>($"""SELECT count(*) FROM "JournalEntry" WHERE {where}""", args);
                return Req.Json(new Dictionary<string, object?>
                {
                    ["journals"] = journals.Select(j =>
                    {
                        var row = j.Clone();
                        row["totalDebit"] = j.Num("totalDebit");
                        row["totalCredit"] = j.Num("totalCredit");
                        row["lines"] = ((List<Row>)j["lines"]!).Select(l => l.Clone().With("debit", l.Num("debit")).With("credit", l.Num("credit"))).ToList();
                        return row;
                    }).ToList(),
                    ["total"] = total, ["page"] = page, ["pageSize"] = size
                });
            }
            catch (Exception e)
            {
                return Req.Error(e.Message, 500);
            }
        }));

        api.MapPost("/fiscal-period", Api.Handle(async r =>
        {
            try
            {
                await r.RequireRoleAsync("ADMIN");
                var b = await r.BodyAsync();
                var status = b.Get("action") switch { "close" => "SOFT_CLOSED", "hard-close" => "HARD_CLOSED", "reopen" => "OPEN", _ => null };
                if (status is null)
                    return Req.Error("Invalid action", 400);
                var period = await r.Db.UpdateByIdAsync("FiscalPeriod", JsValue.ToStr(b.Get("periodId")), new Dictionary<string, object?> { ["status"] = status })
                             ?? throw new RecordMissingException();
                return Req.Json(period);
            }
            catch (Exception e)
            {
                return Req.Error(e.Message, 500);
            }
        }));

        api.MapGet("/fiscal-period", Api.Handle(async r =>
        {
            try
            {
                await r.RequireRoleAsync("ADMIN");
                var yearId = r.Query("fiscalYearId");
                var periods = await r.Db.QueryAsync(
                    $"""SELECT * FROM "FiscalPeriod" {(string.IsNullOrEmpty(yearId) ? "" : "WHERE \"fiscalYearId\" = @yearId")} ORDER BY "periodNumber" ASC""", new { yearId = yearId ?? "" });
                await r.Db.IncludeOneAsync(periods, "fiscalYear", "FiscalYear", "fiscalYearId");
                return Req.Json(periods);
            }
            catch (Exception e)
            {
                return Req.Error(e.Message, 500);
            }
        }));

        api.MapPost("/invoice", Api.Handle(async r =>
        {
            try
            {
                await r.RequireRoleAsync("ADMIN");
                var b = await r.BodyAsync();
                var mode = BusinessModes.Resolve(b.Str("mode"));
                var lines = (b.Arr("lines") ?? throw new JsTypeError("Cannot read properties of undefined (reading 'reduce')")).Select(l => l as JsObject ?? new JsObject()).ToList();
                var subtotal = lines.Aggregate(0d, (acc, l) => acc + Js.Number(l.Get("amount")));
                double tax = 0;
                var taxRateId = b.Get("taxRateId") as string;
                if (JsValue.Truthy(taxRateId))
                {
                    var rate = await r.Db.FirstAsync("""SELECT rate FROM "TaxRate" WHERE id = @taxRateId""", new { taxRateId });
                    if (rate is not null)
                        tax = subtotal * rate.Num("rate") / 100;
                }
                var number = await Numbers.GenerateAsync(r.Db, $"INV-{Dates.CurrentYear}", "Invoice", "invoiceNumber");
                var invoice = await r.Db.InsertAsync("Invoice", new Dictionary<string, object?>
                {
                    ["invoiceNumber"] = number, ["customerId"] = b.Get("customerId"), ["invoiceDate"] = Dates.ParseJsDate(JsValue.ToStr(b.Get("invoiceDate"))),
                    ["dueDate"] = b.Truthy("dueDate") ? Dates.ParseJsDate(JsValue.ToStr(b.Get("dueDate"))) : Undefined.Value, ["status"] = "DRAFT",
                    ["subtotal"] = subtotal, ["taxRateId"] = Prisma.Val(b, "taxRateId"), ["taxAmount"] = tax, ["totalAmount"] = subtotal + tax,
                    ["notes"] = Prisma.Val(b, "notes"), ["mode"] = mode
                });
                var lineNo = 1;
                foreach (var l in lines)
                    await r.Db.InsertAsync("InvoiceLine", new Dictionary<string, object?>
                    {
                        ["invoiceId"] = invoice.Str("id"), ["lineNumber"] = lineNo++, ["description"] = l.Get("description"),
                        ["quantity"] = Prisma.ToDecimal(l.Get("quantity")), ["unitPrice"] = Prisma.ToDecimal(l.Get("unitPrice")), ["amount"] = Prisma.ToDecimal(l.Get("amount"))
                    });
                await r.Db.IncludeManyAsync([invoice], "lines", "InvoiceLine", "invoiceId");
                await r.Db.IncludeOneAsync([invoice], "customer", "Customer", "customerId");
                return Req.Json(invoice);
            }
            catch (Exception e)
            {
                return Req.Error(e.Message, 500);
            }
        }));

        api.MapGet("/invoice", Api.Handle(async r =>
        {
            try
            {
                await r.RequireRoleAsync("ADMIN");
                var mode = BusinessModes.Resolve(r.Query("mode"));
                var page = Js.ParseInt(r.Query("page") is { Length: > 0 } p ? p : "1");
                var size = Js.ParseInt(r.Query("pageSize") is { Length: > 0 } s ? s : "50");
                var where = "mode = @mode" + (r.Query("status") is { Length: > 0 } ? " AND status::text = @status" : "") +
                            (r.Query("customerId") is { Length: > 0 } ? " AND \"customerId\" = @customerId" : "");
                var args = new { mode, status = r.Query("status") ?? "", customerId = r.Query("customerId") ?? "", skip = (long)((page - 1) * size), take = (long)size };
                var invoices = await r.Db.QueryAsync($"""SELECT * FROM "Invoice" WHERE {where} ORDER BY "invoiceDate" DESC OFFSET @skip LIMIT @take""", args);
                await r.Db.IncludeOneAsync(invoices, "customer", "Customer", "customerId");
                await r.Db.IncludeManyAsync(invoices, "lines", "InvoiceLine", "invoiceId");
                await r.Db.IncludeManyAsync(invoices, "payments", "InvoicePayment", "invoiceId");
                var total = await r.Db.ScalarAsync<long>($"""SELECT count(*) FROM "Invoice" WHERE {where}""", args);
                return Req.Json(new Dictionary<string, object?>
                {
                    ["invoices"] = invoices.Select(i =>
                    {
                        var row = i.Clone().With("subtotal", i.Num("subtotal")).With("taxAmount", i.Num("taxAmount")).With("totalAmount", i.Num("totalAmount"));
                        row["lines"] = ((List<Row>)i["lines"]!).Select(l => l.Clone().With("quantity", l.Num("quantity")).With("unitPrice", l.Num("unitPrice")).With("amount", l.Num("amount"))).ToList();
                        row["payments"] = ((List<Row>)i["payments"]!).Select(p => p.Clone().With("amount", p.Num("amount"))).ToList();
                        return row;
                    }).ToList(),
                    ["total"] = total, ["page"] = page, ["pageSize"] = size
                });
            }
            catch (Exception e)
            {
                return Req.Error(e.Message, 500);
            }
        }));
    }

    /// <summary>JournalService.postJournal(journalId, userId): APPROVED -> POSTED with GL rows.</summary>
    private static async Task PostJournalAsync(Db db, string journalId, string userId)
    {
        await db.TransactionAsync(async tx =>
        {
            var journal = await tx.FirstAsync("""SELECT *, status::text AS status FROM "JournalEntry" WHERE id = @journalId""", new { journalId })
                          ?? throw new Exception("Journal not found");
            if (journal.Str("status") != "APPROVED")
                throw new Exception("Only approved journals can be posted");
            var lines = await tx.QueryAsync("""SELECT * FROM "JournalLine" WHERE "journalId" = @journalId""", new { journalId });
            var debit = lines.Aggregate(0d, (acc, l) => acc + l.Num("debit"));
            var credit = lines.Aggregate(0d, (acc, l) => acc + l.Num("credit"));
            if (!(Math.Abs(debit - credit) < 0.01))
                throw new Exception("Journal is not balanced");
            await tx.ExecAsync("""DELETE FROM "GeneralLedgerEntry" WHERE "journalId" = @journalId""", new { journalId });
            foreach (var l in lines)
            {
                await tx.InsertAsync("GeneralLedgerEntry", new Dictionary<string, object?>
                {
                    ["accountId"] = l.Str("accountId"), ["date"] = journal.Date("date"), ["journalId"] = journalId,
                    ["reference"] = journal.Str("journalNumber"), ["description"] = l.StrN("description") is { Length: > 0 } d ? d : journal.Str("description"),
                    ["debit"] = l.Dec("debit"), ["credit"] = l.Dec("credit"), ["balance"] = l.Dec("debit") - l.Dec("credit"),
                    ["vendorId"] = l.StrN("vendorId"), ["customerId"] = l.StrN("customerId"), ["employeeId"] = l.StrN("employeeId"),
                    ["mode"] = journal.Str("mode"), ["createdAt"] = journal.Date("createdAt")
                });
            }
            await GlBalance.RebuildAsync(tx, lines.Select(l => l.StrN("accountId")), journal.Str("mode"));
            await tx.UpdateByIdAsync("JournalEntry", journalId, new Dictionary<string, object?>
            {
                ["status"] = "POSTED", ["postedById"] = userId, ["postedAt"] = Dates.UtcNow
            });
        });
    }

    // ----- search -----

    private static string VendorLabel(Row? v)
    {
        var name = v?.StrN("personName") is { Length: > 0 } p ? p : "Unknown Vendor";
        return v?.StrN("companyName") is { Length: > 0 } c ? $"{name} ({c})" : name;
    }

    /// <summary>Number#toLocaleString() on the en-US server.</summary>
    private static string LocaleNumber(double v) => v.ToString("#,##0.###", CultureInfo.GetCultureInfo("en-US"));

    /// <summary>Date#toLocaleDateString() on the en-US server in the server timezone.</summary>
    private static string LocaleDate(DateTime d)
    {
        var l = Dates.ToLocal(d);
        return $"{l.Month}/{l.Day}/{l.Year}";
    }

    private static double SignedLineAmount(Row line)
    {
        var debit = line.Num("debit");
        var credit = line.Num("credit");
        var type = ((Row)line["account"]!).Str("accountType");
        return type is "ASSET" or "EXPENSE" ? (debit > 0 ? debit : -credit) : (credit > 0 ? credit : -debit);
    }

    private static void MapSearch(RouteGroupBuilder api)
    {
        api.MapGet("/search", Api.Handle(async r =>
        {
            try
            {
                await r.RequireAuthAsync();
                var q = (r.Query("q") ?? "").ToLowerInvariant();
                var mode = BusinessModes.Resolve(r.Query("mode"));
                if (q.Length < 2)
                    return Req.Json(Array.Empty<object>());
                var like = "%" + Numbers.EscapeLike(q) + "%";
                var db = r.Db;
                var vendors = await db.QueryAsync("""SELECT id, "personName", "companyName" FROM "Vendor" WHERE (("personName" ILIKE @like OR "companyName" ILIKE @like) AND "isActive" = @t AND "isArchived" = @f AND mode = @mode) ORDER BY id ASC LIMIT @take OFFSET @skip""", new { like, mode, t = true, f = false, take = 5L, skip = 0L });
                var customers = await db.QueryAsync("""SELECT id, name, type, city FROM "Customer" WHERE (name ILIKE @like AND "isActive" = @t AND "isArchived" = @f AND mode = @mode) ORDER BY id ASC LIMIT @take OFFSET @skip""", new { like, mode, t = true, f = false, take = 5L, skip = 0L });
                var purchases = await db.QueryAsync(
                    """SELECT p.id, p."purchaseDate", p."totalCost", (SELECT v."personName" FROM "Vendor" v WHERE v.id = p."vendorId") AS "personName" FROM "B2CPurchase" p WHERE p."vendorId" IN (SELECT v.id FROM "Vendor" v WHERE (v."personName" ILIKE @like OR v."companyName" ILIKE @like) AND v.id IS NOT NULL) AND p."isArchived" = FALSE AND p.mode = @mode ORDER BY p."purchaseDate" DESC LIMIT 3""", new { like, mode });
                var sales = await db.QueryAsync(
                    """SELECT s.id, s."saleDate", s."totalAmount", (SELECT c.name FROM "Customer" c WHERE c.id = s."customerId") AS name FROM "B2CSale" s WHERE s."customerId" IN (SELECT c.id FROM "Customer" c WHERE c.name ILIKE @like AND c.id IS NOT NULL) AND s."isArchived" = FALSE AND s.mode = @mode ORDER BY s."saleDate" DESC LIMIT 3""", new { like, mode });
                var expenses = await db.QueryAsync(
                    """SELECT x.id, x."expenseDate", x.type, x.amount FROM "Expense" x WHERE (x.notes ILIKE @like OR x."employeeId" IN (SELECT e.id FROM "Employee" e WHERE e.name ILIKE @like AND e.id IS NOT NULL)) AND x."isArchived" = FALSE AND x.mode = @mode ORDER BY x."expenseDate" DESC LIMIT 3""", new { like, mode });
                var results = new List<Dictionary<string, object?>>();
                results.AddRange(vendors.Select(v => Result(v.Str("id"), v.StrN("companyName") is { Length: > 0 } c ? c : v.Str("personName"), "Vendor", "Vendors", "/vendors")));
                results.AddRange(customers.Select(c => Result(c.Str("id"), c.Str("name"), $"{c.Str("type")} - {(c.StrN("city") is { Length: > 0 } city ? city : "N/A")}", "Customers", "/customers")));
                results.AddRange(purchases.Select(p => Result(p.Str("id"), $"Purchase - {p.Str("personName")}", $"₨{LocaleNumber(p.Num("totalCost"))} - {LocaleDate(p.Date("purchaseDate"))}", "Purchases", "/purchases")));
                results.AddRange(sales.Select(s => Result(s.Str("id"), $"Sale - {s.Str("name")}", $"₨{LocaleNumber(s.Num("totalAmount"))} - {LocaleDate(s.Date("saleDate"))}", "Sales", "/sales")));
                results.AddRange(expenses.Select(x => Result(x.Str("id"), $"{x.Str("type")} Expense", $"₨{LocaleNumber(x.Num("amount"))} - {LocaleDate(x.Date("expenseDate"))}", "Expenses", "/expenses")));
                return Req.Json(results);
            }
            catch
            {
                return Req.Error("Search failed", 500);
            }
        }));

        api.MapGet("/search/invoice", Api.Handle(async r =>
        {
            try
            {
                var user = await r.SessionAsync();
                if (user is null)
                    return Req.Error("Unauthorized", 401);
                var q = r.Query("q") ?? "";
                var mode = BusinessModes.Resolve(r.Query("mode"));
                var type = r.Query("type") is { Length: > 0 } t ? t : "all";
                var types = type == "all" ? ["all"] : type.Split(',');
                bool Wants(string x) => types.Contains("all") || types.Contains(x);
                if (q.Length < 2)
                    return Req.Json(Array.Empty<object>());
                var like = "%" + Numbers.EscapeLike(q) + "%";
                var canLedger = Access.Has(user, Resources.Ledger, "canView") || Access.Has(user, Resources.Ledger, "canEdit");
                var canCashBank = Access.Has(user, Resources.CashBankLedger, "canView") || Access.Has(user, Resources.CashBankLedger, "canEdit");
                var results = await SearchDocumentsAsync(r.Db, like, mode, Wants, canLedger, canCashBank);
                // Array#sort is stable in JS; OrderByDescending is stable too.
                return Req.Json(results.OrderByDescending(x => (DateTime)x["date"]!).ToList());
            }
            catch (Exception e)
            {
                Console.Error.WriteLine("Search API Error: " + e);
                return Req.Error("Internal Server Error", 500);
            }
        }));
    }

    private static Dictionary<string, object?> Result(string id, string title, string subtitle, string type, string url) => new()
    {
        ["id"] = id, ["title"] = title, ["subtitle"] = subtitle, ["type"] = type, ["url"] = url
    };

    private static Dictionary<string, object?> Merge(Row source, params (string Key, object? Value)[] extra)
    {
        var raw = new Dictionary<string, object?>(source);
        foreach (var (k, v) in extra)
            if (v is not Undefined)
                raw[k] = v;
            else
                raw.Remove(k);
        return raw;
    }

    private static async Task<List<Dictionary<string, object?>>> SearchDocumentsAsync(Db db, string like, string mode, Func<string, bool> wants, bool canLedger, bool canCashBank)
    {
        var t = new List<Dictionary<string, object?>>();
        object? U(object? v) => v ?? Undefined.Value;
        if (wants("purchase"))
        {
            var rows = await db.QueryAsync("""SELECT * FROM "B2CPurchase" WHERE "purchaseNumber" ILIKE @like AND NOT "isArchived" AND mode = @mode ORDER BY "purchaseDate" DESC LIMIT 5""", new { like, mode });
            await db.IncludeOneAsync(rows, "vendor", "Vendor", "vendorId", """ "personName", "companyName" """);
            await db.IncludeReverseOneAsync(rows, "payment", "Payment", "b2cPurchaseId");
            foreach (var a in rows)
            {
                var p = a["payment"] as Row;
                t.Add(new Dictionary<string, object?>
                {
                    ["id"] = a.Str("id"), ["type"] = "purchase", ["number"] = a.Str("purchaseNumber"), ["date"] = a.Date("purchaseDate"),
                    ["party"] = VendorLabel(a["vendor"] as Row), ["amount"] = a.Num("totalCost"),
                    ["raw"] = Merge(a, ("paidAmount", p?.NumN("amount") is { } amt && amt != 0 ? Math.Abs(amt) : Undefined.Value),
                        ("paymentMethod", U(p?["paymentMethod"])), ("paymentAccountId", U(p?["accountId"])), ("chequeNumber", U(p?["chequeNumber"])),
                        ("chequeBank", U(p?["chequeBank"])), ("chequeClearDate", U(p?["chequeClearDate"])), ("onlineReference", U(p?["onlineReference"])))
                });
            }
        }
        if (wants("sale"))
        {
            var rows = await db.QueryAsync("""SELECT * FROM "B2CSale" WHERE "saleNumber" ILIKE @like AND NOT "isArchived" AND mode = @mode ORDER BY "saleDate" DESC LIMIT 5""", new { like, mode });
            await db.IncludeOneAsync(rows, "customer", "Customer", "customerId", "name");
            await db.IncludeReverseOneAsync(rows, "payment", "Payment", "b2cSaleId");
            foreach (var a in rows)
            {
                var p = a["payment"] as Row;
                t.Add(new Dictionary<string, object?>
                {
                    ["id"] = a.Str("id"), ["type"] = "sale", ["number"] = a.Str("saleNumber"), ["date"] = a.Date("saleDate"),
                    ["party"] = ((Row)a["customer"]!).Str("name"), ["amount"] = a.Num("totalAmount"),
                    ["raw"] = Merge(a, ("receivedAmount", p?.NumN("amount") is { } amt && amt != 0 ? Math.Abs(amt) : Undefined.Value),
                        ("paymentMethod", U(p?["paymentMethod"])), ("depositAccountId", U(p?["accountId"])), ("chequeNumber", U(p?["chequeNumber"])),
                        ("chequeBank", U(p?["chequeBank"])), ("chequeClearDate", U(p?["chequeClearDate"])), ("onlineReference", U(p?["onlineReference"])))
                });
            }
        }
        if (wants("expense"))
        {
            var rows = await db.QueryAsync("""SELECT * FROM "Expense" WHERE "expenseNumber" ILIKE @like AND NOT "isArchived" AND mode = @mode ORDER BY "expenseDate" DESC LIMIT 5""", new { like, mode });
            await db.IncludeManyAsync(rows, "vehicles", "ExpenseVehicle", "expenseId", columns: "\"vehicleId\"");
            await db.IncludeReverseOneAsync(rows, "payment", "Payment", "expenseId");
            foreach (var a in rows)
            {
                var p = a["payment"] as Row;
                t.Add(new Dictionary<string, object?>
                {
                    ["id"] = a.Str("id"), ["type"] = "expense", ["number"] = a.Str("expenseNumber"), ["date"] = a.Date("expenseDate"),
                    ["party"] = a.Str("type"), ["amount"] = a.Num("amount"), ["raw"] = Merge(a, ("accountId", p?.StrN("accountId") is { Length: > 0 } acc ? acc : ""))
                });
            }
        }
        if (!wants("payment"))
            return t;
        if (canLedger)
        {
            var payments = await db.QueryAsync("""SELECT * FROM "Payment" WHERE "paymentNumber" ILIKE @like AND mode = @mode AND NOT "isArchived" ORDER BY "paymentDate" DESC LIMIT 8""", new { like, mode });
            await db.IncludeOneAsync(payments, "vendor", "Vendor", "vendorId", """ "personName", "companyName" """);
            await db.IncludeOneAsync(payments, "customer", "Customer", "customerId", "name");
            await db.IncludeOneAsync(payments, "b2cPurchase", "B2CPurchase", "b2cPurchaseId");
            await db.IncludeOneAsync(payments, "b2cSale", "B2CSale", "b2cSaleId");
            await db.IncludeOneAsync(payments, "expense", "Expense", "expenseId");
            await db.IncludeOneAsync(payments.Select(p => p["b2cPurchase"] as Row).OfType<Row>().ToList(), "vendor", "Vendor", "vendorId", """ "personName", "companyName" """);
            await db.IncludeOneAsync(payments.Select(p => p["b2cSale"] as Row).OfType<Row>().ToList(), "customer", "Customer", "customerId", "name");
            foreach (var a in payments)
            {
                if (a.StrN("reference") is { } reference && reference.StartsWith("JV-MTR-IN-", StringComparison.Ordinal))
                    continue;
                var amount = Math.Abs(a.Num("amount"));
                var common = new (string, object?)[]
                {
                    ("paymentMethod", a["paymentMethod"]), ("chequeNumber", a["chequeNumber"]), ("chequeBank", a["chequeBank"]), ("chequeClearDate", a["chequeClearDate"])
                };
                if (a["b2cPurchase"] is Row purchase)
                {
                    t.Add(new Dictionary<string, object?>
                    {
                        ["id"] = purchase.Str("id"), ["type"] = "purchase", ["searchType"] = "payment", ["number"] = a.Str("paymentNumber"), ["date"] = a.Date("paymentDate"),
                        ["party"] = VendorLabel(purchase["vendor"] as Row), ["amount"] = amount,
                        ["raw"] = Merge(purchase, [("paidAmount", amount), ("paymentAccountId", a["accountId"]), .. common, ("onlineReference", a["onlineReference"])])
                    });
                    continue;
                }
                if (a["b2cSale"] is Row sale)
                {
                    t.Add(new Dictionary<string, object?>
                    {
                        ["id"] = sale.Str("id"), ["type"] = "sale", ["searchType"] = "payment", ["number"] = a.Str("paymentNumber"), ["date"] = a.Date("paymentDate"),
                        ["party"] = ((Row)sale["customer"]!).Str("name"), ["amount"] = amount,
                        ["raw"] = Merge(sale, [("receivedAmount", amount), ("depositAccountId", a["accountId"]), .. common, ("onlineReference", a["onlineReference"])])
                    });
                    continue;
                }
                if (a["expense"] is Row expense)
                {
                    t.Add(new Dictionary<string, object?>
                    {
                        ["id"] = expense.Str("id"), ["type"] = "expense", ["searchType"] = "payment", ["number"] = a.Str("paymentNumber"), ["date"] = a.Date("paymentDate"),
                        ["party"] = $"{expense.Str("type")} Expense", ["amount"] = amount,
                        ["raw"] = Merge(expense, [("accountId", a["accountId"]), .. common, ("onlineRef", a["onlineReference"])])
                    });
                    continue;
                }
                var firstLedger = await db.FirstAsync("""SELECT "vendorId" FROM "LedgerEntry" WHERE "paymentId" = @id AND NOT "isArchived" ORDER BY "createdAt" ASC LIMIT 1""", new { id = a.Str("id") });
                var isVendor = !string.IsNullOrEmpty(a.StrN("vendorId")) || !string.IsNullOrEmpty(firstLedger?.StrN("vendorId"));
                var party = isVendor ? (a["vendor"] is Row v ? VendorLabel(v) : "Unknown Vendor") : (a["customer"] as Row)?.StrN("name") ?? "Unknown Customer";
                t.Add(new Dictionary<string, object?>
                {
                    ["id"] = a.Str("id"), ["type"] = "payment", ["searchType"] = "payment", ["number"] = a.Str("paymentNumber"), ["date"] = a.Date("paymentDate"),
                    ["party"] = party, ["amount"] = amount,
                    ["raw"] = new Dictionary<string, object?>
                    {
                        ["id"] = a.Str("id"), ["type"] = isVendor ? "VENDOR" : "CUSTOMER", ["date"] = a["paymentDate"],
                        ["personId"] = isVendor ? a["vendorId"] : a["customerId"], ["amount"] = amount, ["paymentMethod"] = a["paymentMethod"],
                        ["accountId"] = a["accountId"], ["chequeNumber"] = a["chequeNumber"], ["chequeBank"] = a["chequeBank"],
                        ["chequeClearDate"] = a["chequeClearDate"], ["onlineRef"] = a["onlineReference"], ["notes"] = a["notes"], ["mode"] = mode
                    }
                });
            }
            var adjustments = await db.QueryAsync(
                """SELECT * FROM "JournalEntry" WHERE "journalNumber" ILIKE @like AND "journalType" = 'ADJUSTMENT' AND mode = @mode AND NOT "isArchived" AND "journalNumber" LIKE 'JV-ADJ-%' ORDER BY date DESC LIMIT 8""",
                new { like, mode });
            await db.IncludeManyAsync(adjustments, "lines", "JournalLine", "journalId", "\"isArchived\" = FALSE", "\"lineNumber\" ASC");
            var adjLines = adjustments.SelectMany(j => (List<Row>)j["lines"]!).ToList();
            await db.IncludeOneAsync(adjLines, "vendor", "Vendor", "vendorId", """ "personName", "companyName" """);
            await db.IncludeOneAsync(adjLines, "customer", "Customer", "customerId", "name");
            foreach (var a in adjustments)
            {
                if (PartyAdjustmentService.ParseReference(a.StrN("reference")) is not { } parsed)
                    continue;
                var lines = (List<Row>)a["lines"]!;
                string Label(Row? line, string partyType) =>
                    line is null ? (partyType == "VENDOR" ? "Unknown Vendor" : "Unknown Customer")
                    : line["vendor"] is Row v ? VendorLabel(v) : line["customer"] is Row c ? c.Str("name") : "Unknown Party";
                var source = lines.FirstOrDefault(l => parsed.SourceType == "VENDOR" ? l.StrN("vendorId") == parsed.SourceId : l.StrN("customerId") == parsed.SourceId);
                var target = lines.FirstOrDefault(l => parsed.TargetType == "VENDOR" ? l.StrN("vendorId") == parsed.TargetId : l.StrN("customerId") == parsed.TargetId);
                t.Add(new Dictionary<string, object?>
                {
                    ["id"] = a.Str("journalNumber"), ["type"] = "adjustment", ["searchType"] = "payment", ["number"] = a.Str("journalNumber"),
                    ["date"] = a.Date("date"), ["party"] = $"{Label(source, parsed.SourceType)} -> {Label(target, parsed.TargetType)}",
                    ["amount"] = a.Num("totalDebit"), ["mode"] = mode, ["raw"] = new Dictionary<string, object?> { ["id"] = a.Str("journalNumber"), ["mode"] = mode }
                });
            }
        }
        if (canCashBank)
        {
            async Task<List<Row>> Journals(string prefix)
            {
                var rows = await db.QueryAsync(
                    """SELECT * FROM "JournalEntry" WHERE "journalNumber" ILIKE @like AND "journalType" = 'GENERAL' AND mode = @mode AND NOT "isArchived" AND "journalNumber" LIKE @prefix ORDER BY date DESC LIMIT 5""",
                    new { like, mode, prefix = prefix + "%" });
                foreach (var j in rows)
                    j["lines"] = await AccountOpeningBalance.JournalLinesAsync(db, j.Str("id"));
                return rows;
            }
            var openings = await Journals("JV-OPEN-");
            var transfers = await db.QueryAsync(
                """
                SELECT m.* FROM "ModeTransfer" m JOIN "JournalEntry" f ON f.id = m."fromJournalId" JOIN "JournalEntry" t ON t.id = m."toJournalId"
                WHERE NOT m."isArchived" AND (m."fromMode" = @mode OR m."toMode" = @mode)
                  AND (m."transferNumber" ILIKE @like OR f."journalNumber" ILIKE @like OR t."journalNumber" ILIKE @like)
                ORDER BY m."transferDate" DESC LIMIT 5
                """, new { like, mode });
            await db.IncludeOneAsync(transfers, "fromAccount", "ChartOfAccounts", "fromAccountId", "id, code, name");
            await db.IncludeOneAsync(transfers, "toAccount", "ChartOfAccounts", "toAccountId", "id, code, name");
            var cashBankTransfers = await Journals("JV-CBT-");
            var withdrawals = await Journals("JV-OWN-");
            static bool IsCashBank(Row l) => ((Row)l["account"]!).Str("accountSubType") is "CASH" or "BANK";
            foreach (var a in openings)
            {
                var line = ((List<Row>)a["lines"]!).FirstOrDefault(IsCashBank);
                if (line is null)
                    continue;
                var account = (Row)line["account"]!;
                t.Add(Entry(a.Str("id"), "opening-balance", a.Str("journalNumber"), a.Date("date"), $"{account.Str("code")} - {account.Str("name")}", Math.Abs(SignedLineAmount(line)), mode));
            }
            foreach (var a in cashBankTransfers)
            {
                var lines = (List<Row>)a["lines"]!;
                var from = lines.FirstOrDefault(l => l.Dec("credit") > 0);
                var to = lines.FirstOrDefault(l => l.Dec("debit") > 0);
                if (from is not null && to is not null)
                    t.Add(Entry(a.Str("id"), "transfer", a.Str("journalNumber"), a.Date("date"),
                        $"{((Row)from["account"]!).Str("name")} -> {((Row)to["account"]!).Str("name")}", to.Num("debit"), mode));
            }
            foreach (var a in transfers)
            {
                t.Add(new Dictionary<string, object?>
                {
                    ["id"] = a.Str("id"), ["type"] = "mode-transfer", ["searchType"] = "payment", ["number"] = a.Str("transferNumber"),
                    ["date"] = a.Date("transferDate"),
                    ["party"] = mode == a.Str("fromMode") ? $"To {a.Str("toMode")} • {((Row)a["toAccount"]!).Str("name")}" : $"From {a.Str("fromMode")} • {((Row)a["fromAccount"]!).Str("name")}",
                    ["amount"] = a.Num("amount"), ["raw"] = new Dictionary<string, object?> { ["id"] = a.Str("id") }
                });
            }
            foreach (var a in withdrawals)
            {
                var line = ((List<Row>)a["lines"]!).FirstOrDefault(IsCashBank);
                if (line is null)
                    continue;
                var account = (Row)line["account"]!;
                t.Add(Entry(a.Str("id"), "owner-withdrawal", a.Str("journalNumber"), a.Date("date"), $"{account.Str("code")} - {account.Str("name")}", Math.Abs(SignedLineAmount(line)), mode));
            }
        }
        return t;
    }

    private static Dictionary<string, object?> Entry(string id, string type, string number, DateTime date, string party, double amount, string mode) => new()
    {
        ["id"] = id, ["type"] = type, ["searchType"] = "payment", ["number"] = number, ["date"] = date, ["party"] = party, ["amount"] = amount,
        ["raw"] = new Dictionary<string, object?> { ["id"] = id, ["mode"] = mode }
    };
}
