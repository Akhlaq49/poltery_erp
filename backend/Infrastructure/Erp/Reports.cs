using Poultry.Domain;
using Poultry.Infrastructure.Database;

namespace Poultry.Infrastructure.Erp;

/// <summary>ReportsService (lib/accounting/reports-service.ts) and lib/profit.ts</summary>
public static class Reports
{
    private static bool NonZero(double v) => Math.Abs(v) > 0.005;

    private static async Task<Dictionary<string, (double Debit, double Credit)>> SumsAsync(Db db, string mode, DateTime? from, DateTime? to, bool lteOnly = false)
    {
        var where = new List<string> { "mode = @mode", "\"isArchived\" = FALSE" };
        if (from is not null) where.Add("date >= @from");
        if (to is not null) where.Add("date <= @to");
        return (await db.QueryAsync(
                $"""SELECT "accountId", SUM(debit) AS debit, SUM(credit) AS credit FROM "GeneralLedgerEntry" WHERE {string.Join(" AND ", where)} GROUP BY "accountId" """,
                new { mode, from, to }))
            .ToDictionary(r => r.Str("accountId"), r => (r.NumN("debit") ?? 0, r.NumN("credit") ?? 0));
    }

    /// <summary>generateProfitAndLoss(startDate, endDate, mode)</summary>
    public static async Task<Dictionary<string, object?>> ProfitAndLossAsync(Db db, DateTime? start, DateTime? end, string mode)
    {
        var accounts = await db.QueryAsync(
            """SELECT id, code, name, "accountType"::text AS "accountType", "accountSubType"::text AS "accountSubType" FROM "ChartOfAccounts" WHERE "accountType" IN ('REVENUE', 'EXPENSE') ORDER BY code ASC""");
        var sums = await SumsAsync(db, mode, start, end);
        List<Dictionary<string, object?>> Lines(string type) => accounts.Where(a => a.Str("accountType") == type).Select(a =>
        {
            var (d, c) = sums.TryGetValue(a.Str("id"), out var s) ? s : (0, 0);
            return new Dictionary<string, object?>
            {
                ["code"] = a.Str("code"), ["name"] = a.Str("name"), ["subType"] = a.Str("accountSubType"), ["amount"] = GlBalance.Normal(type, d, c)
            };
        }).Where(x => NonZero((double)x["amount"]!)).ToList();
        var revenue = Lines("REVENUE");
        var expenses = Lines("EXPENSE");
        var totalRevenue = revenue.Aggregate(0d, (acc, x) => acc + (double)x["amount"]!);
        var cogs = expenses.Where(x => (string)x["subType"]! == "COST_OF_GOODS_SOLD").Aggregate(0d, (acc, x) => acc + (double)x["amount"]!);
        var opex = expenses.Where(x => (string)x["subType"]! != "COST_OF_GOODS_SOLD").Aggregate(0d, (acc, x) => acc + (double)x["amount"]!);
        var gross = totalRevenue - cogs;
        var net = gross - opex;
        return new Dictionary<string, object?>
        {
            ["startDate"] = start, ["endDate"] = end, ["mode"] = mode, ["revenue"] = revenue, ["expenses"] = expenses,
            ["totalRevenue"] = totalRevenue, ["totalExpenses"] = cogs + opex, ["costOfSales"] = cogs, ["operatingExpenses"] = opex,
            ["grossProfit"] = gross, ["netProfit"] = net, ["profitMargin"] = totalRevenue > 0 ? net / totalRevenue * 100 : 0
        };
    }

    /// <summary>getProfitReport({ date, fromDate, toDate, mode }) from lib/profit.ts</summary>
    public static async Task<Dictionary<string, object?>> ProfitReportAsync(Db db, string? date, string? fromDate, string? toDate, string? mode)
    {
        var resolved = BusinessModes.Resolve(mode);
        var range = Dates.RangeFilter(date, fromDate, toDate);
        var pl = await ProfitAndLossAsync(db, range?.Gte, range?.Lte, resolved);
        return new Dictionary<string, object?>
        {
            ["summary"] = new Dictionary<string, object?>
            {
                ["revenue"] = pl["totalRevenue"], ["costOfSales"] = pl["costOfSales"], ["operatingExpenses"] = pl["operatingExpenses"],
                ["grossProfit"] = pl["grossProfit"], ["netProfit"] = pl["netProfit"]
            },
            ["vehicleProfit"] = new List<object>()
        };
    }

    /// <summary>JournalService.getAccountBalance(accountId, asOfDate, mode)</summary>
    public static async Task<double> AccountBalanceAsync(Db db, string accountId, DateTime? asOf, string mode)
    {
        var type = await db.ScalarAsync<string>("""SELECT "accountType"::text FROM "ChartOfAccounts" WHERE id = @accountId""", new { accountId })
                   ?? throw new Exception("Account not found");
        var sums = await db.FirstAsync(
            $"""SELECT SUM(debit) AS debit, SUM(credit) AS credit FROM "GeneralLedgerEntry" WHERE "accountId" = @accountId AND "isArchived" = FALSE AND mode = @mode {(asOf is not null ? "AND date <= @asOf" : "")}""",
            new { accountId, mode, asOf });
        return GlBalance.Normal(type, sums?.NumN("debit") ?? 0, sums?.NumN("credit") ?? 0);
    }

    /// <summary>buildTrialBalanceIndex({ asOfDate, mode }) from lib/accounting/party-opening-balance-index.ts</summary>
    public static async Task<Dictionary<string, object?>> TrialBalanceIndexAsync(Db db, object? asOfDate, string mode)
    {
        var asOf = Dates.ParseLocalDate(asOfDate);
        var accounts = await db.QueryAsync(
            """SELECT id, code, name, "accountType"::text AS "accountType", "accountSubType"::text AS "accountSubType", "isActive", "isControl", "parentId" FROM "ChartOfAccounts" ORDER BY code ASC""");
        var sums = await SumsAsync(db, mode, null, asOf);
        var openings = await db.QueryAsync(
            """SELECT reference, "totalDebit" FROM "JournalEntry" WHERE mode = @mode AND "isArchived" = FALSE AND reference LIKE 'PARTY-OPENING:%' AND date <= @asOf""",
            new { mode, asOf });
        var customerRows = await db.QueryAsync(
            """
            SELECT e."accountId", e.debit, e.credit, e."customerId", a.code, a.name AS "accountName", c.name AS "partyName"
            FROM "GeneralLedgerEntry" e JOIN "ChartOfAccounts" a ON a.id = e."accountId" JOIN "Customer" c ON c.id = e."customerId"
            WHERE e.mode = @mode AND e."isArchived" = FALSE AND e.date <= @asOf AND e."customerId" IS NOT NULL AND a."accountSubType" = 'ACCOUNTS_RECEIVABLE'
            """, new { mode, asOf });
        var vendorRows = await db.QueryAsync(
            """
            SELECT e."accountId", e.debit, e.credit, e."vendorId", a.code, a.name AS "accountName", v."personName" AS "partyName", v."companyName"
            FROM "GeneralLedgerEntry" e JOIN "ChartOfAccounts" a ON a.id = e."accountId" JOIN "Vendor" v ON v.id = e."vendorId"
            WHERE e.mode = @mode AND e."isArchived" = FALSE AND e.date <= @asOf AND e."vendorId" IS NOT NULL AND a."accountSubType" = 'ACCOUNTS_PAYABLE'
            """, new { mode, asOf });

        var byId = accounts.ToDictionary(a => a.Str("id"));
        var childCounts = accounts.Where(a => a.StrN("parentId") is not null).GroupBy(a => a.Str("parentId")).ToDictionary(g => g.Key, g => g.Count());
        var depthCache = new Dictionary<string, int>();
        int Depth(string id)
        {
            if (depthCache.TryGetValue(id, out var d))
                return d;
            if (!byId.TryGetValue(id, out var a) || a.StrN("parentId") is not { } parent)
                return depthCache[id] = 0;
            return depthCache[id] = Depth(parent) + 1;
        }

        double customerAdj = 0, vendorAdj = 0;
        int customerEntries = 0, vendorEntries = 0;
        foreach (var o in openings)
        {
            if (o.StrN("reference") is not { } reference)
                continue;
            var parts = reference.Split(':');
            if (parts.Length != 3)
                continue;
            var amount = o.NumN("totalDebit") ?? 0;
            if (parts[1] == "customer") { customerEntries++; customerAdj += amount; }
            else if (parts[1] == "vendor") { vendorEntries++; vendorAdj += amount; }
        }

        List<Dictionary<string, object?>> Breakdown(List<Row> rows, string partyField, bool vendor)
        {
            var map = new Dictionary<string, Dictionary<string, object?>>();
            var order = new List<string>();
            foreach (var r in rows)
            {
                var key = r.Str("accountId") + ":" + r.Str(partyField);
                var debit = r.Num("debit");
                var credit = r.Num("credit");
                if (map.TryGetValue(key, out var e))
                {
                    e["totalDebit"] = (double)e["totalDebit"]! + debit;
                    e["totalCredit"] = (double)e["totalCredit"]! + credit;
                    var n = (double)e["totalDebit"]! - (double)e["totalCredit"]!;
                    e["netBalance"] = n;
                    e["debitBalance"] = n > 0 ? n : 0;
                    e["creditBalance"] = n < 0 ? Math.Abs(n) : 0;
                    continue;
                }
                var net = debit - credit;
                map[key] = new Dictionary<string, object?>
                {
                    ["id"] = key, ["accountId"] = r.Str("accountId"), ["accountCode"] = r.Str("code"), ["accountName"] = r.Str("accountName"),
                    ["partyId"] = r.Str(partyField), ["partyName"] = r.Str("partyName"), ["partySecondaryName"] = vendor ? r.StrN("companyName") : null,
                    ["totalDebit"] = debit, ["totalCredit"] = credit, ["netBalance"] = net, ["debitBalance"] = net > 0 ? net : 0,
                    ["creditBalance"] = net < 0 ? Math.Abs(net) : 0
                };
                order.Add(key);
            }
            return order.Select(k => map[k]).OrderBy(e => (string)e["partyName"]!, NaturalComparer.Instance).ToList();
        }

        var rowsOut = accounts.Select(a =>
        {
            var (debit, credit) = sums.TryGetValue(a.Str("id"), out var s) ? s : (0, 0);
            var net = debit - credit;
            var parent = a.StrN("parentId") is { } pid && byId.TryGetValue(pid, out var p) ? p : null;
            return new Dictionary<string, object?>
            {
                ["id"] = a.Str("id"), ["code"] = a.Str("code"), ["name"] = a.Str("name"), ["accountType"] = a.Str("accountType"),
                ["accountSubType"] = a.Str("accountSubType"), ["isActive"] = a.Bool("isActive"), ["isControl"] = a.Bool("isControl"),
                ["parentId"] = a.StrN("parentId"), ["parentCode"] = parent?.StrN("code") is { Length: > 0 } pc ? pc : null,
                ["parentName"] = parent?.StrN("name") is { Length: > 0 } pn ? pn : null,
                ["hasChildren"] = (childCounts.TryGetValue(a.Str("id"), out var cc) ? cc : 0) > 0, ["depth"] = Depth(a.Str("id")),
                ["totalDebit"] = debit, ["totalCredit"] = credit, ["netBalance"] = net, ["debitBalance"] = net > 0 ? net : 0,
                ["creditBalance"] = net < 0 ? Math.Abs(net) : 0
            };
        }).OrderBy(r => (string)r["code"]!, NaturalComparer.Instance).ToList();

        var movementDebit = rowsOut.Aggregate(0d, (acc, r) => acc + (double)r["totalDebit"]!);
        var movementCredit = rowsOut.Aggregate(0d, (acc, r) => acc + (double)r["totalCredit"]!);
        var totalDebit = rowsOut.Aggregate(0d, (acc, r) => acc + (double)r["debitBalance"]!);
        var totalCredit = rowsOut.Aggregate(0d, (acc, r) => acc + (double)r["creditBalance"]!);
        var difference = totalDebit - totalCredit;
        return new Dictionary<string, object?>
        {
            ["asOfDate"] = asOf, ["rows"] = rowsOut, ["movementTotalDebit"] = movementDebit, ["movementTotalCredit"] = movementCredit,
            ["totalDebit"] = totalDebit, ["totalCredit"] = totalCredit, ["difference"] = difference, ["isBalanced"] = Math.Abs(difference) < 0.005,
            ["nonZeroAccountCount"] = rowsOut.Count(r => NonZero((double)r["debitBalance"]!) || NonZero((double)r["creditBalance"]!)),
            ["openingBalanceSummary"] = new Dictionary<string, object?>
            {
                ["customerEntries"] = customerEntries, ["vendorEntries"] = vendorEntries,
                ["totalCustomerAdjustment"] = customerAdj, ["totalVendorAdjustment"] = vendorAdj
            },
            ["customerBreakdown"] = Breakdown(customerRows, "customerId", false),
            ["vendorBreakdown"] = Breakdown(vendorRows, "vendorId", true)
        };
    }
}

/// <summary>String.prototype.localeCompare(b, undefined, { numeric: true }) approximation (ICU root collation with numeric ordering).</summary>
public sealed class NaturalComparer : IComparer<string>
{
    public static readonly NaturalComparer Instance = new();
    private static readonly System.Globalization.CompareInfo Compare = System.Globalization.CultureInfo.InvariantCulture.CompareInfo;

    int IComparer<string>.Compare(string? x, string? y) =>
        Compare.Compare(x ?? "", y ?? "", System.Globalization.CompareOptions.NumericOrdering | System.Globalization.CompareOptions.IgnoreKanaType);
}
