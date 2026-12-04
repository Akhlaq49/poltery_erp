namespace Poultry.Infrastructure.Database;

// Generated from prisma.schema.prisma: client-side now() defaults, @updatedAt and enum-typed columns.
public static class TableColumns
{
    private static readonly Dictionary<string, string[]> Now = new()
    {
        ["User"] = ["createdAt"],
        ["Session"] = ["lastActivityAt", "createdAt"],
        ["UserPermission"] = ["createdAt"],
        ["SystemSettings"] = ["createdAt"],
        ["Vendor"] = ["createdAt"],
        ["Customer"] = ["createdAt"],
        ["Vehicle"] = ["createdAt"],
        ["Employee"] = ["createdAt"],
        ["B2CPurchase"] = ["entryDate", "createdAt"],
        ["B2CSale"] = ["entryDate", "createdAt"],
        ["Expense"] = ["entryDate", "createdAt"],
        ["ExpenseVehicle"] = ["createdAt"],
        ["LedgerEntry"] = ["createdAt"],
        ["Payment"] = ["createdAt"],
        ["AuditLog"] = ["timestamp"],
        ["Notification"] = ["createdAt"],
        ["Backup"] = ["createdAt"],
        ["ChartOfAccounts"] = ["createdAt"],
        ["FiscalYear"] = ["createdAt"],
        ["FiscalPeriod"] = ["createdAt"],
        ["JournalEntry"] = ["createdAt"],
        ["ModeTransfer"] = ["createdAt"],
        ["JournalLine"] = ["createdAt"],
        ["GeneralLedgerEntry"] = ["createdAt"],
        ["InventoryItem"] = ["createdAt"],
        ["InventoryTransaction"] = ["createdAt"],
        ["InventoryValuation"] = ["createdAt"],
        ["FixedAsset"] = ["createdAt"],
        ["DepreciationSchedule"] = ["createdAt"],
        ["TaxRate"] = ["createdAt"],
        ["TaxLedger"] = ["createdAt"],
        ["Invoice"] = ["createdAt"],
        ["InvoiceLine"] = ["createdAt"],
        ["InvoicePayment"] = ["createdAt"],
        ["VendorBill"] = ["createdAt"],
        ["VendorBillLine"] = ["createdAt"],
        ["VendorBillPayment"] = ["createdAt"],
        ["FBRLog"] = ["createdAt"],
        ["BankAccount"] = ["createdAt"],
        ["BankStatement"] = ["createdAt"],
        ["BankReconciliation"] = ["createdAt"],
        ["ExpenseCategory"] = ["createdAt"]
    };

    private static readonly HashSet<string> UpdatedAt = ["User", "Session", "UserPermission", "SystemSettings", "Vendor", "Customer", "Vehicle", "Employee", "B2CPurchase", "B2CSale", "Expense", "Payment", "ChartOfAccounts", "FiscalYear", "FiscalPeriod", "JournalEntry", "ModeTransfer", "InventoryItem", "FixedAsset", "TaxRate", "Invoice", "VendorBill", "BankAccount", "BankReconciliation", "ExpenseCategory"];

    private static readonly Dictionary<(string, string), string> Enums = new()
    {
        [("User", "role")] = "UserRole",
        [("Customer", "type")] = "CustomerType",
        [("Employee", "salaryType")] = "SalaryType",
        [("Expense", "paymentMethod")] = "PaymentMethod",
        [("LedgerEntry", "ledgerType")] = "LedgerType",
        [("LedgerEntry", "transactionType")] = "TransactionType",
        [("LedgerEntry", "paymentMethod")] = "PaymentMethod",
        [("Payment", "type")] = "PaymentType",
        [("Payment", "paymentMethod")] = "PaymentMethod",
        [("AuditLog", "action")] = "AuditAction",
        [("ChartOfAccounts", "accountType")] = "AccountType",
        [("ChartOfAccounts", "accountSubType")] = "AccountSubType",
        [("FiscalPeriod", "status")] = "PeriodStatus",
        [("JournalEntry", "journalType")] = "JournalType",
        [("JournalEntry", "status")] = "JournalStatus",
        [("InventoryItem", "costingMethod")] = "CostingMethod",
        [("InventoryTransaction", "type")] = "InventoryTransactionType",
        [("FixedAsset", "depreciationMethod")] = "DepreciationMethod",
        [("TaxRate", "taxType")] = "TaxType",
        [("TaxLedger", "taxType")] = "TaxType",
        [("Invoice", "status")] = "InvoiceStatus",
        [("InvoicePayment", "paymentMethod")] = "PaymentMethod",
        [("VendorBillPayment", "paymentMethod")] = "PaymentMethod",
        [("BankReconciliation", "status")] = "ReconciliationStatus"
    };

    // String[] columns: Prisma writes an empty list when the field is omitted on create.
    private static readonly HashSet<(string, string)> Lists = [("Vendor", "phones"), ("Customer", "phones"), ("B2CPurchase", "attachments")];

    public static IEnumerable<string> ListColumns(string table) => Lists.Where(l => l.Item1 == table).Select(l => l.Item2);

    public static IReadOnlyList<string> NowColumns(string table) => Now.TryGetValue(table, out var c) ? c : [];
    public static bool HasCreatedAt(string table) => NowColumns(table).Contains("createdAt");
    public static bool HasUpdatedAt(string table) => UpdatedAt.Contains(table);
    public static string? EnumType(string table, string column) => Enums.TryGetValue((table, column), out var e) ? e : null;
}
