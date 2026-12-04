namespace Poultry.Infrastructure.Database;

// Generated from schema.sqlserver.sql (column names across all tables).
internal static class SqlServerColumns
{
    /// <summary>bit columns: bare boolean predicates on them are rewritten to "= 1".</summary>
    public static readonly HashSet<string> Booleans = ["autoBackupEnabled", "autoFBRInvoice", "canCreate", "canDelete", "canEdit", "canExport", "canView", "emailNotifications", "isActive", "isArchived", "isControl", "isCurrent", "isFirstAdmin", "isImpersonating", "isPaid", "isPosted", "isReconciled", "read", "smsNotifications"];

    /// <summary>Columns that are nullable in at least one table: ORDER BY on them emulates PostgreSQL NULL placement.</summary>
    public static readonly HashSet<string> Nullable = ["accountId", "accountNumber", "accountTitle", "address", "approvedAt", "approvedById", "area", "attachments", "b2cPurchaseId", "b2cSaleId", "backupTimezone", "bankAccountNumber", "bankAccountTitle", "bankBranchAddress", "bankBranchCode", "bankIban", "bankName", "bankPhoneNumber", "bankSwiftCode", "chequeBank", "chequeClearDate", "chequeNumber", "city", "cnic", "companyAddress", "companyEmail", "companyName", "companyPhone", "creditLimit", "customerId", "description", "digitalSignature", "disposalAmount", "disposalDate", "driveFileId", "driverName", "dueDate", "effectiveTo", "employeeId", "errorMessage", "expenseId", "fbrInvoiceNumber", "fbrResponse", "fbrSubmittedAt", "fiscalPeriodId", "googleDriveClientId", "googleDriveClientSecret", "googleDriveFolderId", "googleDriveRefreshToken", "gstStrn", "impersonatedBy", "invoiceId", "ipAddress", "journalEntryId", "journalId", "lastLoginAt", "lastSuccessfulScheduledBackupRunAt", "link", "newValue", "notes", "notificationEmail", "notificationPhone", "ntn", "oldValue", "onlineRef", "onlineReference", "openingBalance", "paidDate", "parentId", "paymentId", "paymentMethod", "paymentTerms", "phone", "phones", "postedAt", "postedById", "qrCode", "ratePerKg", "reconciledById", "reference", "reorderLevel", "request", "resetToken", "resetTokenExpiry", "response", "reversalJournalId", "reversedAt", "reversedById", "taxRateId", "vehicleId", "vendorId", "weightKg"];

    /// <summary>JSON columns (Prisma Json) stored as nvarchar(max).</summary>
    public static readonly HashSet<string> Json = ["oldValue", "newValue", "fbrResponse", "request", "response"];

    /// <summary>Scalar-list columns (Prisma String[]) stored as a JSON array in nvarchar(max).</summary>
    public static readonly HashSet<string> Lists = ["phones", "attachments"];

    /// <summary>Prisma enums (stored as nvarchar): values are validated on write like PostgreSQL enum types.</summary>
    public static readonly Dictionary<string, HashSet<string>> Enums = new()
    {
        ["UserRole"] = ["ADMIN", "MANAGER", "EDITOR", "VIEWER"],
        ["CustomerType"] = ["SHOP", "COMPANY", "INDIVIDUAL"],
        ["SalaryType"] = ["DAILY", "WEEKLY", "MONTHLY"],
        ["PaymentMethod"] = ["CASH", "BANK", "CHEQUE", "ONLINE"],
        ["LedgerType"] = ["B2C"],
        ["TransactionType"] = ["PURCHASE", "SALE", "PAYMENT", "RECEIPT", "COMMISSION", "EXPENSE", "OPENING_BALANCE"],
        ["PaymentType"] = ["VENDOR_PAYMENT", "CUSTOMER_RECEIPT", "EXPENSE_PAYMENT", "STANDALONE_VENDOR_PAYMENT", "STANDALONE_CUSTOMER_RECEIPT"],
        ["AuditAction"] = ["CREATE", "UPDATE", "ARCHIVE", "RESTORE"],
        ["AccountType"] = ["ASSET", "LIABILITY", "EQUITY", "REVENUE", "EXPENSE"],
        ["AccountSubType"] = ["CURRENT_ASSET", "FIXED_ASSET", "INVENTORY", "ACCOUNTS_RECEIVABLE", "CASH", "BANK", "CURRENT_LIABILITY", "LONG_TERM_LIABILITY", "ACCOUNTS_PAYABLE", "TAX_PAYABLE", "CAPITAL", "RETAINED_EARNINGS", "DRAWINGS", "SALES_REVENUE", "SERVICE_REVENUE", "OTHER_INCOME", "COST_OF_GOODS_SOLD", "OPERATING_EXPENSE", "ADMINISTRATIVE_EXPENSE", "FINANCIAL_EXPENSE"],
        ["PeriodStatus"] = ["OPEN", "SOFT_CLOSED", "HARD_CLOSED"],
        ["JournalType"] = ["GENERAL", "SALES", "PURCHASE", "CASH_RECEIPT", "CASH_DISBURSEMENT", "ADJUSTMENT", "REVERSAL", "DEPRECIATION", "INVENTORY"],
        ["JournalStatus"] = ["DRAFT", "PENDING_APPROVAL", "APPROVED", "POSTED", "REVERSED", "REJECTED"],
        ["CostingMethod"] = ["FIFO", "WEIGHTED_AVERAGE"],
        ["InventoryTransactionType"] = ["PURCHASE", "SALE", "ADJUSTMENT", "OPENING_BALANCE"],
        ["DepreciationMethod"] = ["STRAIGHT_LINE", "DECLINING_BALANCE", "UNITS_OF_PRODUCTION"],
        ["TaxType"] = ["SALES_TAX", "GST", "INCOME_TAX", "WITHHOLDING_TAX"],
        ["InvoiceStatus"] = ["DRAFT", "PENDING_FBR", "FBR_APPROVED", "FBR_REJECTED", "POSTED", "CANCELLED"],
        ["ReconciliationStatus"] = ["UNRECONCILED", "RECONCILED", "DISPUTED"]
    };
}
