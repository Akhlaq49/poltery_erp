using Poultry.Domain;
using Poultry.Infrastructure.Database;

namespace Poultry.Infrastructure.Erp;

/// <summary>lib/accounting/payment-allocation.ts — outstanding amounts of purchases/sales for linking payments.</summary>
public static class PaymentAllocation
{
    public sealed class Party(bool vendor)
    {
        public bool IsVendor { get; } = vendor;
        public string Table => IsVendor ? "B2CPurchase" : "B2CSale";
        public string LinkColumn => IsVendor ? "b2cPurchaseId" : "b2cSaleId";
        public string PartyColumn => IsVendor ? "vendorId" : "customerId";
        public string NumberColumn => IsVendor ? "purchaseNumber" : "saleNumber";
        public string DateColumn => IsVendor ? "purchaseDate" : "saleDate";
        public string AmountColumn => IsVendor ? "totalCost" : "totalAmount";
        public string LedgerType => IsVendor ? "PAYMENT" : "RECEIPT";
        public string DocType => IsVendor ? "PURCHASE" : "SALE";
    }

    public static readonly Party Vendor = new(true);
    public static readonly Party Customer = new(false);

    private static string ExcludeClause(string? excludePaymentId) =>
        string.IsNullOrEmpty(excludePaymentId) ? "" : "AND \"paymentId\" <> @exclude";

    private static async Task<List<Row>> DocumentsAsync(Db db, Party p, string where, object args, string? orderAndLimit = null)
    {
        var partyJoin = p.IsVendor
            ? """, v."personName" AS "__personName", v."companyName" AS "__companyName" FROM "B2CPurchase" d JOIN "Vendor" v ON v.id = d."vendorId" """
            : """, c.name AS "__name" FROM "B2CSale" d JOIN "Customer" c ON c.id = d."customerId" """;
        return await db.QueryAsync(
            $"""SELECT d.id, d."{p.NumberColumn}", d."{p.DateColumn}", d."{p.PartyColumn}", d."weightKg", d."{p.AmountColumn}", d."createdAt" {partyJoin} WHERE {where} {orderAndLimit}""",
            args);
    }

    private static string PartyName(Party p, Row d) =>
        p.IsVendor
            ? (d.StrN("__companyName") is { Length: > 0 } company ? $"{d.Str("__personName")} ({company})" : d.Str("__personName"))
            : d.Str("__name");

    private static Dictionary<string, object?> Summary(Party p, Row d, double linked)
    {
        var amount = Js.Round2(d.Num(p.AmountColumn));
        return new Dictionary<string, object?>
        {
            ["id"] = d.Str("id"), ["type"] = p.DocType, ["number"] = d.Str(p.NumberColumn), ["date"] = d.Date(p.DateColumn),
            ["partyId"] = d.Str(p.PartyColumn), ["partyName"] = PartyName(p, d), ["weightKg"] = Js.Round3(d.Num("weightKg")),
            ["amount"] = amount, ["linkedAmount"] = linked, ["remainingAmount"] = Js.Round2(amount - linked)
        };
    }

    private static async Task<double> LinkedAmountAsync(Db db, Party p, string documentId, string? excludePaymentId)
    {
        var rows = await db.QueryAsync(
            $"""SELECT debit, credit FROM "LedgerEntry" WHERE "{p.LinkColumn}" = @documentId AND "transactionType" = '{p.LedgerType}' AND "isArchived" = FALSE AND "paymentId" IS NOT NULL {ExcludeClause(excludePaymentId)}""",
            new { documentId, exclude = excludePaymentId ?? "" });
        return Js.Round2(rows.Aggregate(0d, (acc, r) => acc + Math.Max(Math.Abs(r.Num("debit")), Math.Abs(r.Num("credit")))));
    }

    /// <summary>getPurchaseAllocationSummary / getSaleAllocationSummary</summary>
    public static async Task<Dictionary<string, object?>?> SummaryAsync(Db db, Party p, string documentId, string partyId, string mode, string? excludePaymentId = null)
    {
        var doc = (await DocumentsAsync(db, p,
            $"""d.id = @documentId AND d."{p.PartyColumn}" = @partyId AND d.mode = @mode AND d."isArchived" = FALSE""",
            new { documentId, partyId, mode }, "LIMIT 1")).FirstOrDefault();
        if (doc is null)
            return null;
        return Summary(p, doc, await LinkedAmountAsync(db, p, doc.Str("id"), excludePaymentId));
    }

    /// <summary>validatePurchasePaymentAllocation / validateSaleReceiptAllocation</summary>
    public static async Task<Dictionary<string, object?>> ValidateAsync(Db db, Party p, string documentId, string partyId, string mode, double amount, string? excludePaymentId = null)
    {
        var summary = await SummaryAsync(db, p, documentId, partyId, mode, excludePaymentId)
                      ?? throw new InventoryValidationError(p.IsVendor
                          ? "Selected purchase is not available for this vendor in the current mode"
                          : "Selected sale is not available for this customer in the current mode");
        var remaining = (double)summary["remainingAmount"]!;
        if (amount > remaining + 0.01)
            throw new InventoryValidationError(p.IsVendor
                ? $"Linked payment exceeds the remaining outstanding for {summary["number"]}. Remaining: PKR {Js.ToFixed(remaining, 2)}"
                : $"Linked receipt exceeds the remaining outstanding for {summary["number"]}. Remaining: PKR {Js.ToFixed(remaining, 2)}");
        return summary;
    }

    /// <summary>listOutstandingPurchases / listOutstandingSales</summary>
    public static async Task<List<Dictionary<string, object?>>> OutstandingAsync(Db db, Party p, string partyId, string mode, string? query, string? excludePaymentId, int limit = 25)
    {
        var q = query?.Trim().ToLowerInvariant() ?? "";
        var docs = await DocumentsAsync(db, p,
            $"""d."{p.PartyColumn}" = @partyId AND d.mode = @mode AND d."isArchived" = FALSE""",
            new { partyId, mode }, $"""ORDER BY d."{p.DateColumn}" DESC, d."createdAt" DESC {(q.Length > 0 ? "" : "LIMIT " + limit)}""");
        var ids = docs.Select(d => d.Str("id")).ToArray();
        var linked = new Dictionary<string, double>();
        if (ids.Length > 0)
        {
            foreach (var r in await db.QueryAsync(
                         $"""SELECT "{p.LinkColumn}" AS doc, debit, credit FROM "LedgerEntry" WHERE "{p.LinkColumn}" = ANY(@ids) AND "transactionType" = '{p.LedgerType}' AND "isArchived" = FALSE AND "paymentId" IS NOT NULL {ExcludeClause(excludePaymentId)}""",
                         new { ids, exclude = excludePaymentId ?? "" }))
            {
                if (r.StrN("doc") is not { } doc)
                    continue;
                linked[doc] = Js.Round2((linked.TryGetValue(doc, out var v) ? v : 0) + Math.Max(Math.Abs(r.Num("debit")), Math.Abs(r.Num("credit"))));
            }
        }
        return docs.Select(d => Summary(p, d, linked.TryGetValue(d.Str("id"), out var l) ? l : 0))
            .Where(s => (double)s["remainingAmount"]! > 0.009)
            .Where(s => q.Length == 0 || SearchText(s).Contains(q, StringComparison.Ordinal))
            .Take(limit)
            .ToList();
    }

    private static string SearchText(Dictionary<string, object?> s) =>
        string.Join(' ', s["number"], ((string)s["id"]!)[^Math.Min(8, ((string)s["id"]!).Length)..], s["partyName"],
            Js.ToFixed((double)s["weightKg"]!, 3), Js.ToFixed((double)s["amount"]!, 2), Js.ToFixed((double)s["remainingAmount"]!, 2)).ToLowerInvariant();
}
