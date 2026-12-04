CREATE TABLE [AuditLog] (
    [id] nvarchar(450) NOT NULL,
    [userId] nvarchar(450) NOT NULL,
    [action] nvarchar(64) NOT NULL,
    [entity] nvarchar(450) NOT NULL,
    [entityId] nvarchar(450) NOT NULL,
    [oldValue] nvarchar(max) NULL,
    [newValue] nvarchar(max) NULL,
    [ipAddress] nvarchar(max) NULL,
    [timestamp] datetime2(3) NOT NULL CONSTRAINT [DF_AuditLog_timestamp] DEFAULT SYSUTCDATETIME(),
    [mode] nvarchar(450) NOT NULL,
    CONSTRAINT [AuditLog_pkey] PRIMARY KEY ([id])
)
GO
CREATE TABLE [B2CPurchase] (
    [id] nvarchar(450) NOT NULL,
    [purchaseNumber] nvarchar(450) NOT NULL,
    [purchaseDate] datetime2(3) NOT NULL,
    [entryDate] datetime2(3) NOT NULL CONSTRAINT [DF_B2CPurchase_entryDate] DEFAULT SYSUTCDATETIME(),
    [vendorId] nvarchar(450) NOT NULL,
    [vehicleId] nvarchar(450) NULL,
    [weightKg] decimal(20, 3) NOT NULL,
    [ratePerKg] decimal(20, 2) NOT NULL,
    [totalCost] decimal(20, 2) NOT NULL,
    [notes] nvarchar(max) NULL,
    [attachments] nvarchar(max) NULL,
    [isArchived] bit NOT NULL CONSTRAINT [DF_B2CPurchase_isArchived] DEFAULT 0,
    [createdAt] datetime2(3) NOT NULL CONSTRAINT [DF_B2CPurchase_createdAt] DEFAULT SYSUTCDATETIME(),
    [updatedAt] datetime2(3) NOT NULL,
    [createdById] nvarchar(450) NOT NULL,
    [mode] nvarchar(450) NOT NULL,
    CONSTRAINT [B2CPurchase_pkey] PRIMARY KEY ([id])
)
GO
CREATE TABLE [B2CSale] (
    [id] nvarchar(450) NOT NULL,
    [saleNumber] nvarchar(450) NOT NULL,
    [saleDate] datetime2(3) NOT NULL,
    [entryDate] datetime2(3) NOT NULL CONSTRAINT [DF_B2CSale_entryDate] DEFAULT SYSUTCDATETIME(),
    [customerId] nvarchar(450) NOT NULL,
    [vehicleId] nvarchar(450) NULL,
    [weightKg] decimal(10, 3) NOT NULL,
    [ratePerKg] decimal(10, 2) NOT NULL,
    [totalAmount] decimal(20, 2) NOT NULL,
    [notes] nvarchar(max) NULL,
    [isArchived] bit NOT NULL CONSTRAINT [DF_B2CSale_isArchived] DEFAULT 0,
    [createdAt] datetime2(3) NOT NULL CONSTRAINT [DF_B2CSale_createdAt] DEFAULT SYSUTCDATETIME(),
    [updatedAt] datetime2(3) NOT NULL,
    [createdById] nvarchar(450) NOT NULL,
    [mode] nvarchar(450) NOT NULL,
    CONSTRAINT [B2CSale_pkey] PRIMARY KEY ([id])
)
GO
CREATE TABLE [Backup] (
    [id] nvarchar(450) NOT NULL,
    [filename] nvarchar(max) NOT NULL,
    [fileSize] bigint NOT NULL,
    [driveFileId] nvarchar(max) NULL,
    [status] nvarchar(450) NOT NULL,
    [createdAt] datetime2(3) NOT NULL CONSTRAINT [DF_Backup_createdAt] DEFAULT SYSUTCDATETIME(),
    CONSTRAINT [Backup_pkey] PRIMARY KEY ([id])
)
GO
CREATE TABLE [BankAccount] (
    [id] nvarchar(450) NOT NULL,
    [accountNumber] nvarchar(450) NOT NULL,
    [bankName] nvarchar(max) NOT NULL,
    [accountTitle] nvarchar(max) NOT NULL,
    [accountId] nvarchar(max) NULL,
    [isActive] bit NOT NULL CONSTRAINT [DF_BankAccount_isActive] DEFAULT 1,
    [createdAt] datetime2(3) NOT NULL CONSTRAINT [DF_BankAccount_createdAt] DEFAULT SYSUTCDATETIME(),
    [updatedAt] datetime2(3) NOT NULL,
    CONSTRAINT [BankAccount_pkey] PRIMARY KEY ([id])
)
GO
CREATE TABLE [BankReconciliation] (
    [id] nvarchar(450) NOT NULL,
    [bankAccountId] nvarchar(450) NOT NULL,
    [reconciliationDate] datetime2(3) NOT NULL,
    [statementBalance] decimal(20, 2) NOT NULL,
    [bookBalance] decimal(20, 2) NOT NULL,
    [difference] decimal(20, 2) NOT NULL,
    [status] nvarchar(64) NOT NULL CONSTRAINT [DF_BankReconciliation_status] DEFAULT N'UNRECONCILED',
    [notes] nvarchar(max) NULL,
    [reconciledById] nvarchar(max) NULL,
    [createdAt] datetime2(3) NOT NULL CONSTRAINT [DF_BankReconciliation_createdAt] DEFAULT SYSUTCDATETIME(),
    [updatedAt] datetime2(3) NOT NULL,
    CONSTRAINT [BankReconciliation_pkey] PRIMARY KEY ([id])
)
GO
CREATE TABLE [BankStatement] (
    [id] nvarchar(450) NOT NULL,
    [bankAccountId] nvarchar(450) NOT NULL,
    [statementDate] datetime2(3) NOT NULL,
    [transactionDate] datetime2(3) NOT NULL,
    [description] nvarchar(max) NOT NULL,
    [reference] nvarchar(max) NULL,
    [debit] decimal(20, 2) NOT NULL CONSTRAINT [DF_BankStatement_debit] DEFAULT 0,
    [credit] decimal(20, 2) NOT NULL CONSTRAINT [DF_BankStatement_credit] DEFAULT 0,
    [balance] decimal(20, 2) NOT NULL,
    [isReconciled] bit NOT NULL CONSTRAINT [DF_BankStatement_isReconciled] DEFAULT 0,
    [createdAt] datetime2(3) NOT NULL CONSTRAINT [DF_BankStatement_createdAt] DEFAULT SYSUTCDATETIME(),
    CONSTRAINT [BankStatement_pkey] PRIMARY KEY ([id])
)
GO
CREATE TABLE [ChartOfAccounts] (
    [id] nvarchar(450) NOT NULL,
    [code] nvarchar(450) NOT NULL,
    [name] nvarchar(max) NOT NULL,
    [accountType] nvarchar(64) NOT NULL,
    [accountSubType] nvarchar(64) NOT NULL,
    [parentId] nvarchar(450) NULL,
    [isControl] bit NOT NULL CONSTRAINT [DF_ChartOfAccounts_isControl] DEFAULT 0,
    [isActive] bit NOT NULL CONSTRAINT [DF_ChartOfAccounts_isActive] DEFAULT 1,
    [description] nvarchar(max) NULL,
    [createdAt] datetime2(3) NOT NULL CONSTRAINT [DF_ChartOfAccounts_createdAt] DEFAULT SYSUTCDATETIME(),
    [updatedAt] datetime2(3) NOT NULL,
    [bankAccountNumber] nvarchar(max) NULL,
    [bankAccountTitle] nvarchar(max) NULL,
    [bankBranchAddress] nvarchar(max) NULL,
    [bankBranchCode] nvarchar(max) NULL,
    [bankIban] nvarchar(max) NULL,
    [bankPhoneNumber] nvarchar(max) NULL,
    [bankSwiftCode] nvarchar(max) NULL,
    CONSTRAINT [ChartOfAccounts_pkey] PRIMARY KEY ([id])
)
GO
CREATE TABLE [Customer] (
    [id] nvarchar(450) NOT NULL,
    [type] nvarchar(64) NOT NULL,
    [name] nvarchar(450) NOT NULL,
    [city] nvarchar(max) NULL,
    [area] nvarchar(max) NULL,
    [phones] nvarchar(max) NULL,
    [creditLimit] decimal(20, 2) NULL,
    [paymentTerms] nvarchar(max) NULL,
    [openingBalance] decimal(20, 2) NULL,
    [gstStrn] nvarchar(max) NULL,
    [isActive] bit NOT NULL CONSTRAINT [DF_Customer_isActive] DEFAULT 1,
    [createdAt] datetime2(3) NOT NULL CONSTRAINT [DF_Customer_createdAt] DEFAULT SYSUTCDATETIME(),
    [updatedAt] datetime2(3) NOT NULL,
    [createdById] nvarchar(450) NOT NULL,
    [isArchived] bit NOT NULL CONSTRAINT [DF_Customer_isArchived] DEFAULT 0,
    [mode] nvarchar(450) NOT NULL,
    CONSTRAINT [Customer_pkey] PRIMARY KEY ([id])
)
GO
CREATE TABLE [DepreciationSchedule] (
    [id] nvarchar(450) NOT NULL,
    [assetId] nvarchar(450) NOT NULL,
    [periodDate] datetime2(3) NOT NULL,
    [depreciationAmount] decimal(20, 2) NOT NULL,
    [accumulatedDepreciation] decimal(20, 2) NOT NULL,
    [bookValue] decimal(20, 2) NOT NULL,
    [isPosted] bit NOT NULL CONSTRAINT [DF_DepreciationSchedule_isPosted] DEFAULT 0,
    [journalId] nvarchar(max) NULL,
    [createdAt] datetime2(3) NOT NULL CONSTRAINT [DF_DepreciationSchedule_createdAt] DEFAULT SYSUTCDATETIME(),
    [isArchived] bit NOT NULL CONSTRAINT [DF_DepreciationSchedule_isArchived] DEFAULT 0,
    CONSTRAINT [DepreciationSchedule_pkey] PRIMARY KEY ([id])
)
GO
CREATE TABLE [Employee] (
    [id] nvarchar(450) NOT NULL,
    [name] nvarchar(450) NOT NULL,
    [role] nvarchar(max) NOT NULL,
    [cnic] nvarchar(max) NULL,
    [phone] nvarchar(max) NULL,
    [salaryType] nvarchar(64) NOT NULL,
    [salaryAmount] decimal(10, 2) NOT NULL,
    [vehicleId] nvarchar(450) NULL,
    [isActive] bit NOT NULL CONSTRAINT [DF_Employee_isActive] DEFAULT 1,
    [createdAt] datetime2(3) NOT NULL CONSTRAINT [DF_Employee_createdAt] DEFAULT SYSUTCDATETIME(),
    [updatedAt] datetime2(3) NOT NULL,
    [isArchived] bit NOT NULL CONSTRAINT [DF_Employee_isArchived] DEFAULT 0,
    [mode] nvarchar(max) NOT NULL,
    CONSTRAINT [Employee_pkey] PRIMARY KEY ([id])
)
GO
CREATE TABLE [Expense] (
    [id] nvarchar(450) NOT NULL,
    [expenseNumber] nvarchar(450) NOT NULL,
    [expenseDate] datetime2(3) NOT NULL,
    [entryDate] datetime2(3) NOT NULL CONSTRAINT [DF_Expense_entryDate] DEFAULT SYSUTCDATETIME(),
    [type] nvarchar(450) NOT NULL,
    [amount] decimal(20, 2) NOT NULL,
    [employeeId] nvarchar(450) NULL,
    [paymentMethod] nvarchar(64) NOT NULL,
    [chequeNumber] nvarchar(max) NULL,
    [chequeBank] nvarchar(max) NULL,
    [chequeClearDate] datetime2(3) NULL,
    [onlineRef] nvarchar(max) NULL,
    [notes] nvarchar(max) NULL,
    [isArchived] bit NOT NULL CONSTRAINT [DF_Expense_isArchived] DEFAULT 0,
    [createdAt] datetime2(3) NOT NULL CONSTRAINT [DF_Expense_createdAt] DEFAULT SYSUTCDATETIME(),
    [updatedAt] datetime2(3) NOT NULL,
    [createdById] nvarchar(450) NOT NULL,
    [mode] nvarchar(450) NOT NULL,
    CONSTRAINT [Expense_pkey] PRIMARY KEY ([id])
)
GO
CREATE TABLE [ExpenseCategory] (
    [id] nvarchar(450) NOT NULL,
    [name] nvarchar(450) NOT NULL,
    [createdAt] datetime2(3) NOT NULL CONSTRAINT [DF_ExpenseCategory_createdAt] DEFAULT SYSUTCDATETIME(),
    [updatedAt] datetime2(3) NOT NULL,
    CONSTRAINT [ExpenseCategory_pkey] PRIMARY KEY ([id])
)
GO
CREATE TABLE [ExpenseVehicle] (
    [id] nvarchar(450) NOT NULL,
    [expenseId] nvarchar(450) NOT NULL,
    [vehicleId] nvarchar(450) NOT NULL,
    [createdAt] datetime2(3) NOT NULL CONSTRAINT [DF_ExpenseVehicle_createdAt] DEFAULT SYSUTCDATETIME(),
    [isArchived] bit NOT NULL CONSTRAINT [DF_ExpenseVehicle_isArchived] DEFAULT 0,
    CONSTRAINT [ExpenseVehicle_pkey] PRIMARY KEY ([id])
)
GO
CREATE TABLE [FBRLog] (
    [id] nvarchar(450) NOT NULL,
    [invoiceId] nvarchar(450) NULL,
    [action] nvarchar(max) NOT NULL,
    [request] nvarchar(max) NULL,
    [response] nvarchar(max) NULL,
    [status] nvarchar(450) NOT NULL,
    [errorMessage] nvarchar(max) NULL,
    [createdAt] datetime2(3) NOT NULL CONSTRAINT [DF_FBRLog_createdAt] DEFAULT SYSUTCDATETIME(),
    CONSTRAINT [FBRLog_pkey] PRIMARY KEY ([id])
)
GO
CREATE TABLE [FiscalPeriod] (
    [id] nvarchar(450) NOT NULL,
    [fiscalYearId] nvarchar(450) NOT NULL,
    [periodNumber] int NOT NULL,
    [name] nvarchar(max) NOT NULL,
    [startDate] datetime2(3) NOT NULL,
    [endDate] datetime2(3) NOT NULL,
    [status] nvarchar(64) NOT NULL CONSTRAINT [DF_FiscalPeriod_status] DEFAULT N'OPEN',
    [createdAt] datetime2(3) NOT NULL CONSTRAINT [DF_FiscalPeriod_createdAt] DEFAULT SYSUTCDATETIME(),
    [updatedAt] datetime2(3) NOT NULL,
    CONSTRAINT [FiscalPeriod_pkey] PRIMARY KEY ([id])
)
GO
CREATE TABLE [FiscalYear] (
    [id] nvarchar(450) NOT NULL,
    [year] int NOT NULL,
    [startDate] datetime2(3) NOT NULL,
    [endDate] datetime2(3) NOT NULL,
    [isCurrent] bit NOT NULL CONSTRAINT [DF_FiscalYear_isCurrent] DEFAULT 0,
    [createdAt] datetime2(3) NOT NULL CONSTRAINT [DF_FiscalYear_createdAt] DEFAULT SYSUTCDATETIME(),
    [updatedAt] datetime2(3) NOT NULL,
    CONSTRAINT [FiscalYear_pkey] PRIMARY KEY ([id])
)
GO
CREATE TABLE [FixedAsset] (
    [id] nvarchar(450) NOT NULL,
    [assetNumber] nvarchar(450) NOT NULL,
    [name] nvarchar(max) NOT NULL,
    [description] nvarchar(max) NULL,
    [category] nvarchar(450) NOT NULL,
    [purchaseDate] datetime2(3) NOT NULL,
    [purchaseCost] decimal(20, 2) NOT NULL,
    [salvageValue] decimal(20, 2) NOT NULL CONSTRAINT [DF_FixedAsset_salvageValue] DEFAULT 0,
    [usefulLifeYears] int NOT NULL,
    [depreciationMethod] nvarchar(64) NOT NULL CONSTRAINT [DF_FixedAsset_depreciationMethod] DEFAULT N'STRAIGHT_LINE',
    [accumulatedDepreciation] decimal(20, 2) NOT NULL CONSTRAINT [DF_FixedAsset_accumulatedDepreciation] DEFAULT 0,
    [bookValue] decimal(20, 2) NOT NULL,
    [isActive] bit NOT NULL CONSTRAINT [DF_FixedAsset_isActive] DEFAULT 1,
    [disposalDate] datetime2(3) NULL,
    [disposalAmount] decimal(20, 2) NULL,
    [createdAt] datetime2(3) NOT NULL CONSTRAINT [DF_FixedAsset_createdAt] DEFAULT SYSUTCDATETIME(),
    [updatedAt] datetime2(3) NOT NULL,
    [isArchived] bit NOT NULL CONSTRAINT [DF_FixedAsset_isArchived] DEFAULT 0,
    CONSTRAINT [FixedAsset_pkey] PRIMARY KEY ([id])
)
GO
CREATE TABLE [GeneralLedgerEntry] (
    [id] nvarchar(450) NOT NULL,
    [accountId] nvarchar(450) NOT NULL,
    [date] datetime2(3) NOT NULL,
    [journalId] nvarchar(450) NULL,
    [reference] nvarchar(max) NOT NULL,
    [description] nvarchar(max) NOT NULL,
    [debit] decimal(20, 2) NOT NULL,
    [credit] decimal(20, 2) NOT NULL,
    [balance] decimal(20, 2) NOT NULL,
    [vendorId] nvarchar(450) NULL,
    [customerId] nvarchar(450) NULL,
    [employeeId] nvarchar(450) NULL,
    [createdAt] datetime2(3) NOT NULL CONSTRAINT [DF_GeneralLedgerEntry_createdAt] DEFAULT SYSUTCDATETIME(),
    [isArchived] bit NOT NULL CONSTRAINT [DF_GeneralLedgerEntry_isArchived] DEFAULT 0,
    [mode] nvarchar(max) NOT NULL,
    CONSTRAINT [GeneralLedgerEntry_pkey] PRIMARY KEY ([id])
)
GO
CREATE TABLE [InventoryItem] (
    [id] nvarchar(450) NOT NULL,
    [code] nvarchar(450) NOT NULL,
    [name] nvarchar(max) NOT NULL,
    [description] nvarchar(max) NULL,
    [unit] nvarchar(max) NOT NULL CONSTRAINT [DF_InventoryItem_unit] DEFAULT N'KG',
    [costingMethod] nvarchar(64) NOT NULL CONSTRAINT [DF_InventoryItem_costingMethod] DEFAULT N'WEIGHTED_AVERAGE',
    [reorderLevel] decimal(20, 3) NULL,
    [isActive] bit NOT NULL CONSTRAINT [DF_InventoryItem_isActive] DEFAULT 1,
    [createdAt] datetime2(3) NOT NULL CONSTRAINT [DF_InventoryItem_createdAt] DEFAULT SYSUTCDATETIME(),
    [updatedAt] datetime2(3) NOT NULL,
    CONSTRAINT [InventoryItem_pkey] PRIMARY KEY ([id])
)
GO
CREATE TABLE [InventoryTransaction] (
    [id] nvarchar(450) NOT NULL,
    [itemId] nvarchar(450) NOT NULL,
    [date] datetime2(3) NOT NULL,
    [type] nvarchar(64) NOT NULL,
    [quantity] decimal(10, 3) NOT NULL,
    [unitCost] decimal(12, 2) NOT NULL,
    [totalCost] decimal(20, 2) NOT NULL,
    [reference] nvarchar(max) NULL,
    [notes] nvarchar(max) NULL,
    [createdAt] datetime2(3) NOT NULL CONSTRAINT [DF_InventoryTransaction_createdAt] DEFAULT SYSUTCDATETIME(),
    [b2cPurchaseId] nvarchar(450) NULL,
    [b2cSaleId] nvarchar(450) NULL,
    [isArchived] bit NOT NULL CONSTRAINT [DF_InventoryTransaction_isArchived] DEFAULT 0,
    [mode] nvarchar(450) NOT NULL,
    CONSTRAINT [InventoryTransaction_pkey] PRIMARY KEY ([id])
)
GO
CREATE TABLE [InventoryValuation] (
    [id] nvarchar(450) NOT NULL,
    [itemId] nvarchar(450) NOT NULL,
    [date] datetime2(3) NOT NULL,
    [quantity] decimal(10, 3) NOT NULL,
    [averageCost] decimal(12, 2) NOT NULL,
    [totalValue] decimal(20, 2) NOT NULL,
    [createdAt] datetime2(3) NOT NULL CONSTRAINT [DF_InventoryValuation_createdAt] DEFAULT SYSUTCDATETIME(),
    CONSTRAINT [InventoryValuation_pkey] PRIMARY KEY ([id])
)
GO
CREATE TABLE [Invoice] (
    [id] nvarchar(450) NOT NULL,
    [invoiceNumber] nvarchar(450) NOT NULL,
    [fbrInvoiceNumber] nvarchar(450) NULL,
    [customerId] nvarchar(450) NOT NULL,
    [invoiceDate] datetime2(3) NOT NULL,
    [dueDate] datetime2(3) NULL,
    [status] nvarchar(64) NOT NULL CONSTRAINT [DF_Invoice_status] DEFAULT N'DRAFT',
    [subtotal] decimal(20, 2) NOT NULL,
    [taxRateId] nvarchar(450) NULL,
    [taxAmount] decimal(20, 2) NOT NULL CONSTRAINT [DF_Invoice_taxAmount] DEFAULT 0,
    [totalAmount] decimal(20, 2) NOT NULL,
    [qrCode] nvarchar(max) NULL,
    [digitalSignature] nvarchar(max) NULL,
    [fbrResponse] nvarchar(max) NULL,
    [fbrSubmittedAt] datetime2(3) NULL,
    [notes] nvarchar(max) NULL,
    [createdAt] datetime2(3) NOT NULL CONSTRAINT [DF_Invoice_createdAt] DEFAULT SYSUTCDATETIME(),
    [updatedAt] datetime2(3) NOT NULL,
    [isArchived] bit NOT NULL CONSTRAINT [DF_Invoice_isArchived] DEFAULT 0,
    [mode] nvarchar(450) NOT NULL,
    CONSTRAINT [Invoice_pkey] PRIMARY KEY ([id])
)
GO
CREATE TABLE [InvoiceLine] (
    [id] nvarchar(450) NOT NULL,
    [invoiceId] nvarchar(450) NOT NULL,
    [lineNumber] int NOT NULL,
    [description] nvarchar(max) NOT NULL,
    [quantity] decimal(10, 3) NOT NULL,
    [unitPrice] decimal(12, 2) NOT NULL,
    [amount] decimal(20, 2) NOT NULL,
    [createdAt] datetime2(3) NOT NULL CONSTRAINT [DF_InvoiceLine_createdAt] DEFAULT SYSUTCDATETIME(),
    [isArchived] bit NOT NULL CONSTRAINT [DF_InvoiceLine_isArchived] DEFAULT 0,
    CONSTRAINT [InvoiceLine_pkey] PRIMARY KEY ([id])
)
GO
CREATE TABLE [InvoicePayment] (
    [id] nvarchar(450) NOT NULL,
    [invoiceId] nvarchar(450) NOT NULL,
    [paymentDate] datetime2(3) NOT NULL,
    [amount] decimal(20, 2) NOT NULL,
    [paymentMethod] nvarchar(64) NOT NULL,
    [reference] nvarchar(max) NULL,
    [notes] nvarchar(max) NULL,
    [createdAt] datetime2(3) NOT NULL CONSTRAINT [DF_InvoicePayment_createdAt] DEFAULT SYSUTCDATETIME(),
    [isArchived] bit NOT NULL CONSTRAINT [DF_InvoicePayment_isArchived] DEFAULT 0,
    CONSTRAINT [InvoicePayment_pkey] PRIMARY KEY ([id])
)
GO
CREATE TABLE [JournalEntry] (
    [id] nvarchar(450) NOT NULL,
    [journalNumber] nvarchar(450) NOT NULL,
    [journalType] nvarchar(64) NOT NULL,
    [status] nvarchar(64) NOT NULL CONSTRAINT [DF_JournalEntry_status] DEFAULT N'DRAFT',
    [date] datetime2(3) NOT NULL,
    [fiscalPeriodId] nvarchar(450) NULL,
    [reference] nvarchar(max) NULL,
    [description] nvarchar(max) NOT NULL,
    [totalDebit] decimal(20, 2) NOT NULL,
    [totalCredit] decimal(20, 2) NOT NULL,
    [createdById] nvarchar(max) NOT NULL,
    [approvedById] nvarchar(max) NULL,
    [postedById] nvarchar(max) NULL,
    [reversedById] nvarchar(max) NULL,
    [reversalJournalId] nvarchar(max) NULL,
    [createdAt] datetime2(3) NOT NULL CONSTRAINT [DF_JournalEntry_createdAt] DEFAULT SYSUTCDATETIME(),
    [approvedAt] datetime2(3) NULL,
    [postedAt] datetime2(3) NULL,
    [reversedAt] datetime2(3) NULL,
    [updatedAt] datetime2(3) NOT NULL,
    [isArchived] bit NOT NULL CONSTRAINT [DF_JournalEntry_isArchived] DEFAULT 0,
    [mode] nvarchar(450) NOT NULL,
    CONSTRAINT [JournalEntry_pkey] PRIMARY KEY ([id])
)
GO
CREATE TABLE [JournalLine] (
    [id] nvarchar(450) NOT NULL,
    [journalId] nvarchar(450) NOT NULL,
    [accountId] nvarchar(450) NOT NULL,
    [lineNumber] int NOT NULL,
    [description] nvarchar(max) NULL,
    [debit] decimal(20, 2) NOT NULL,
    [credit] decimal(20, 2) NOT NULL,
    [vendorId] nvarchar(450) NULL,
    [customerId] nvarchar(450) NULL,
    [employeeId] nvarchar(450) NULL,
    [createdAt] datetime2(3) NOT NULL CONSTRAINT [DF_JournalLine_createdAt] DEFAULT SYSUTCDATETIME(),
    [isArchived] bit NOT NULL CONSTRAINT [DF_JournalLine_isArchived] DEFAULT 0,
    CONSTRAINT [JournalLine_pkey] PRIMARY KEY ([id])
)
GO
CREATE TABLE [LedgerEntry] (
    [id] nvarchar(450) NOT NULL,
    [date] datetime2(3) NOT NULL,
    [ledgerType] nvarchar(64) NOT NULL,
    [transactionType] nvarchar(64) NOT NULL,
    [vendorId] nvarchar(450) NULL,
    [customerId] nvarchar(450) NULL,
    [reference] nvarchar(max) NOT NULL,
    [weightKg] decimal(10, 3) NULL,
    [ratePerKg] decimal(10, 2) NULL,
    [debit] decimal(20, 2) NOT NULL CONSTRAINT [DF_LedgerEntry_debit] DEFAULT 0,
    [credit] decimal(20, 2) NOT NULL CONSTRAINT [DF_LedgerEntry_credit] DEFAULT 0,
    [paymentMethod] nvarchar(64) NULL,
    [chequeNumber] nvarchar(max) NULL,
    [chequeBank] nvarchar(max) NULL,
    [chequeClearDate] datetime2(3) NULL,
    [onlineRef] nvarchar(max) NULL,
    [notes] nvarchar(max) NULL,
    [createdAt] datetime2(3) NOT NULL CONSTRAINT [DF_LedgerEntry_createdAt] DEFAULT SYSUTCDATETIME(),
    [createdById] nvarchar(450) NOT NULL,
    [b2cPurchaseId] nvarchar(450) NULL,
    [b2cSaleId] nvarchar(450) NULL,
    [expenseId] nvarchar(450) NULL,
    [accountId] nvarchar(450) NULL,
    [paymentId] nvarchar(450) NULL,
    [isArchived] bit NOT NULL CONSTRAINT [DF_LedgerEntry_isArchived] DEFAULT 0,
    [mode] nvarchar(450) NOT NULL,
    CONSTRAINT [LedgerEntry_pkey] PRIMARY KEY ([id])
)
GO
CREATE TABLE [ModeTransfer] (
    [id] nvarchar(450) NOT NULL,
    [transferNumber] nvarchar(450) NOT NULL,
    [transferDate] datetime2(3) NOT NULL,
    [amount] decimal(20, 2) NOT NULL,
    [notes] nvarchar(max) NULL,
    [fromMode] nvarchar(450) NOT NULL,
    [toMode] nvarchar(450) NOT NULL,
    [fromAccountId] nvarchar(450) NOT NULL,
    [toAccountId] nvarchar(450) NOT NULL,
    [fromJournalId] nvarchar(450) NOT NULL,
    [toJournalId] nvarchar(450) NOT NULL,
    [createdById] nvarchar(450) NOT NULL,
    [createdAt] datetime2(3) NOT NULL CONSTRAINT [DF_ModeTransfer_createdAt] DEFAULT SYSUTCDATETIME(),
    [updatedAt] datetime2(3) NOT NULL,
    [isArchived] bit NOT NULL CONSTRAINT [DF_ModeTransfer_isArchived] DEFAULT 0,
    CONSTRAINT [ModeTransfer_pkey] PRIMARY KEY ([id])
)
GO
CREATE TABLE [Notification] (
    [id] nvarchar(450) NOT NULL,
    [title] nvarchar(max) NOT NULL,
    [message] nvarchar(max) NOT NULL,
    [type] nvarchar(max) NOT NULL CONSTRAINT [DF_Notification_type] DEFAULT N'info',
    [read] bit NOT NULL CONSTRAINT [DF_Notification_read] DEFAULT 0,
    [link] nvarchar(max) NULL,
    [createdAt] datetime2(3) NOT NULL CONSTRAINT [DF_Notification_createdAt] DEFAULT SYSUTCDATETIME(),
    CONSTRAINT [Notification_pkey] PRIMARY KEY ([id])
)
GO
CREATE TABLE [Payment] (
    [id] nvarchar(450) NOT NULL,
    [paymentNumber] nvarchar(450) NOT NULL,
    [paymentDate] datetime2(3) NOT NULL,
    [type] nvarchar(64) NOT NULL,
    [amount] decimal(20, 2) NOT NULL,
    [paymentMethod] nvarchar(64) NOT NULL,
    [accountId] nvarchar(450) NOT NULL,
    [chequeNumber] nvarchar(max) NULL,
    [chequeBank] nvarchar(max) NULL,
    [chequeClearDate] datetime2(3) NULL,
    [onlineReference] nvarchar(max) NULL,
    [reference] nvarchar(max) NULL,
    [notes] nvarchar(max) NULL,
    [b2cPurchaseId] nvarchar(450) NULL,
    [b2cSaleId] nvarchar(450) NULL,
    [expenseId] nvarchar(450) NULL,
    [vendorId] nvarchar(450) NULL,
    [customerId] nvarchar(450) NULL,
    [journalEntryId] nvarchar(450) NULL,
    [createdAt] datetime2(3) NOT NULL CONSTRAINT [DF_Payment_createdAt] DEFAULT SYSUTCDATETIME(),
    [updatedAt] datetime2(3) NOT NULL,
    [createdById] nvarchar(450) NOT NULL,
    [isArchived] bit NOT NULL CONSTRAINT [DF_Payment_isArchived] DEFAULT 0,
    [mode] nvarchar(450) NOT NULL,
    CONSTRAINT [Payment_pkey] PRIMARY KEY ([id])
)
GO
CREATE TABLE [Session] (
    [id] nvarchar(450) NOT NULL,
    [userId] nvarchar(450) NOT NULL,
    [token] nvarchar(450) NOT NULL,
    [expiresAt] datetime2(3) NOT NULL,
    [createdAt] datetime2(3) NOT NULL CONSTRAINT [DF_Session_createdAt] DEFAULT SYSUTCDATETIME(),
    [updatedAt] datetime2(3) NOT NULL,
    [impersonatedBy] nvarchar(max) NULL,
    [isImpersonating] bit NOT NULL CONSTRAINT [DF_Session_isImpersonating] DEFAULT 0,
    [lastActivityAt] datetime2(3) NOT NULL CONSTRAINT [DF_Session_lastActivityAt] DEFAULT SYSUTCDATETIME(),
    CONSTRAINT [Session_pkey] PRIMARY KEY ([id])
)
GO
CREATE TABLE [SystemSettings] (
    [id] nvarchar(450) NOT NULL,
    [companyName] nvarchar(max) NOT NULL CONSTRAINT [DF_SystemSettings_companyName] DEFAULT N'Poultry Trade & Distribution ERP',
    [companyAddress] nvarchar(max) NULL,
    [companyPhone] nvarchar(max) NULL,
    [companyEmail] nvarchar(max) NULL,
    [autoBackupEnabled] bit NOT NULL CONSTRAINT [DF_SystemSettings_autoBackupEnabled] DEFAULT 1,
    [backupTime] nvarchar(max) NOT NULL CONSTRAINT [DF_SystemSettings_backupTime] DEFAULT N'02:00',
    [backupRetentionDays] int NOT NULL CONSTRAINT [DF_SystemSettings_backupRetentionDays] DEFAULT 3,
    [emailNotifications] bit NOT NULL CONSTRAINT [DF_SystemSettings_emailNotifications] DEFAULT 0,
    [smsNotifications] bit NOT NULL CONSTRAINT [DF_SystemSettings_smsNotifications] DEFAULT 0,
    [notificationEmail] nvarchar(max) NULL,
    [notificationPhone] nvarchar(max) NULL,
    [autoFBRInvoice] bit NOT NULL CONSTRAINT [DF_SystemSettings_autoFBRInvoice] DEFAULT 0,
    [fbrInvoiceThreshold] decimal(20, 2) NOT NULL CONSTRAINT [DF_SystemSettings_fbrInvoiceThreshold] DEFAULT 50000,
    [googleDriveRefreshToken] nvarchar(max) NULL,
    [googleDriveClientId] nvarchar(max) NULL,
    [googleDriveClientSecret] nvarchar(max) NULL,
    [googleDriveFolderId] nvarchar(max) NULL,
    [createdAt] datetime2(3) NOT NULL CONSTRAINT [DF_SystemSettings_createdAt] DEFAULT SYSUTCDATETIME(),
    [updatedAt] datetime2(3) NOT NULL,
    [backupTimezone] nvarchar(max) NULL,
    [lastSuccessfulScheduledBackupRunAt] datetime2(3) NULL,
    CONSTRAINT [SystemSettings_pkey] PRIMARY KEY ([id])
)
GO
CREATE TABLE [TaxLedger] (
    [id] nvarchar(450) NOT NULL,
    [date] datetime2(3) NOT NULL,
    [taxType] nvarchar(64) NOT NULL,
    [reference] nvarchar(max) NOT NULL,
    [description] nvarchar(max) NOT NULL,
    [inputTax] decimal(20, 2) NOT NULL CONSTRAINT [DF_TaxLedger_inputTax] DEFAULT 0,
    [outputTax] decimal(20, 2) NOT NULL CONSTRAINT [DF_TaxLedger_outputTax] DEFAULT 0,
    [netTax] decimal(20, 2) NOT NULL,
    [isPaid] bit NOT NULL CONSTRAINT [DF_TaxLedger_isPaid] DEFAULT 0,
    [paidDate] datetime2(3) NULL,
    [createdAt] datetime2(3) NOT NULL CONSTRAINT [DF_TaxLedger_createdAt] DEFAULT SYSUTCDATETIME(),
    [isArchived] bit NOT NULL CONSTRAINT [DF_TaxLedger_isArchived] DEFAULT 0,
    CONSTRAINT [TaxLedger_pkey] PRIMARY KEY ([id])
)
GO
CREATE TABLE [TaxRate] (
    [id] nvarchar(450) NOT NULL,
    [taxType] nvarchar(64) NOT NULL,
    [name] nvarchar(max) NOT NULL,
    [rate] decimal(12, 2) NOT NULL,
    [effectiveFrom] datetime2(3) NOT NULL,
    [effectiveTo] datetime2(3) NULL,
    [isActive] bit NOT NULL CONSTRAINT [DF_TaxRate_isActive] DEFAULT 1,
    [createdAt] datetime2(3) NOT NULL CONSTRAINT [DF_TaxRate_createdAt] DEFAULT SYSUTCDATETIME(),
    [updatedAt] datetime2(3) NOT NULL,
    [isArchived] bit NOT NULL CONSTRAINT [DF_TaxRate_isArchived] DEFAULT 0,
    CONSTRAINT [TaxRate_pkey] PRIMARY KEY ([id])
)
GO
CREATE TABLE [User] (
    [id] nvarchar(450) NOT NULL,
    [email] nvarchar(450) NOT NULL,
    [password] nvarchar(max) NOT NULL,
    [name] nvarchar(max) NOT NULL,
    [phone] nvarchar(max) NULL,
    [role] nvarchar(64) NOT NULL CONSTRAINT [DF_User_role] DEFAULT N'VIEWER',
    [isActive] bit NOT NULL CONSTRAINT [DF_User_isActive] DEFAULT 1,
    [isFirstAdmin] bit NOT NULL CONSTRAINT [DF_User_isFirstAdmin] DEFAULT 0,
    [createdAt] datetime2(3) NOT NULL CONSTRAINT [DF_User_createdAt] DEFAULT SYSUTCDATETIME(),
    [updatedAt] datetime2(3) NOT NULL,
    [lastLoginAt] datetime2(3) NULL,
    [resetToken] nvarchar(450) NULL,
    [resetTokenExpiry] datetime2(3) NULL,
    CONSTRAINT [User_pkey] PRIMARY KEY ([id])
)
GO
CREATE TABLE [UserPermission] (
    [id] nvarchar(450) NOT NULL,
    [userId] nvarchar(450) NOT NULL,
    [resource] nvarchar(450) NOT NULL,
    [canView] bit NOT NULL CONSTRAINT [DF_UserPermission_canView] DEFAULT 0,
    [canCreate] bit NOT NULL CONSTRAINT [DF_UserPermission_canCreate] DEFAULT 0,
    [canEdit] bit NOT NULL CONSTRAINT [DF_UserPermission_canEdit] DEFAULT 0,
    [canDelete] bit NOT NULL CONSTRAINT [DF_UserPermission_canDelete] DEFAULT 0,
    [canExport] bit NOT NULL CONSTRAINT [DF_UserPermission_canExport] DEFAULT 0,
    [createdAt] datetime2(3) NOT NULL CONSTRAINT [DF_UserPermission_createdAt] DEFAULT SYSUTCDATETIME(),
    [updatedAt] datetime2(3) NOT NULL,
    CONSTRAINT [UserPermission_pkey] PRIMARY KEY ([id])
)
GO
CREATE TABLE [Vehicle] (
    [id] nvarchar(450) NOT NULL,
    [vehicleNumber] nvarchar(450) NOT NULL,
    [vehicleType] nvarchar(max) NOT NULL,
    [capacityKg] decimal(10, 3) NOT NULL,
    [driverName] nvarchar(max) NULL,
    [isActive] bit NOT NULL CONSTRAINT [DF_Vehicle_isActive] DEFAULT 1,
    [createdAt] datetime2(3) NOT NULL CONSTRAINT [DF_Vehicle_createdAt] DEFAULT SYSUTCDATETIME(),
    [updatedAt] datetime2(3) NOT NULL,
    [isArchived] bit NOT NULL CONSTRAINT [DF_Vehicle_isArchived] DEFAULT 0,
    [mode] nvarchar(450) NOT NULL,
    CONSTRAINT [Vehicle_pkey] PRIMARY KEY ([id])
)
GO
CREATE TABLE [Vendor] (
    [id] nvarchar(450) NOT NULL,
    [companyName] nvarchar(max) NULL,
    [personName] nvarchar(450) NOT NULL,
    [cnic] nvarchar(max) NULL,
    [ntn] nvarchar(max) NULL,
    [gstStrn] nvarchar(max) NULL,
    [phones] nvarchar(max) NULL,
    [city] nvarchar(max) NULL,
    [area] nvarchar(max) NULL,
    [address] nvarchar(max) NULL,
    [bankName] nvarchar(max) NULL,
    [accountNumber] nvarchar(max) NULL,
    [accountTitle] nvarchar(max) NULL,
    [openingBalance] decimal(20, 2) NULL,
    [isActive] bit NOT NULL CONSTRAINT [DF_Vendor_isActive] DEFAULT 1,
    [createdAt] datetime2(3) NOT NULL CONSTRAINT [DF_Vendor_createdAt] DEFAULT SYSUTCDATETIME(),
    [updatedAt] datetime2(3) NOT NULL,
    [createdById] nvarchar(450) NOT NULL,
    [isArchived] bit NOT NULL CONSTRAINT [DF_Vendor_isArchived] DEFAULT 0,
    [mode] nvarchar(450) NOT NULL,
    CONSTRAINT [Vendor_pkey] PRIMARY KEY ([id])
)
GO
CREATE TABLE [VendorBill] (
    [id] nvarchar(450) NOT NULL,
    [billNumber] nvarchar(450) NOT NULL,
    [vendorId] nvarchar(450) NOT NULL,
    [billDate] datetime2(3) NOT NULL,
    [dueDate] datetime2(3) NULL,
    [subtotal] decimal(20, 2) NOT NULL,
    [taxRateId] nvarchar(450) NULL,
    [taxAmount] decimal(20, 2) NOT NULL CONSTRAINT [DF_VendorBill_taxAmount] DEFAULT 0,
    [totalAmount] decimal(20, 2) NOT NULL,
    [isPaid] bit NOT NULL CONSTRAINT [DF_VendorBill_isPaid] DEFAULT 0,
    [paidDate] datetime2(3) NULL,
    [notes] nvarchar(max) NULL,
    [createdAt] datetime2(3) NOT NULL CONSTRAINT [DF_VendorBill_createdAt] DEFAULT SYSUTCDATETIME(),
    [updatedAt] datetime2(3) NOT NULL,
    [isArchived] bit NOT NULL CONSTRAINT [DF_VendorBill_isArchived] DEFAULT 0,
    CONSTRAINT [VendorBill_pkey] PRIMARY KEY ([id])
)
GO
CREATE TABLE [VendorBillLine] (
    [id] nvarchar(450) NOT NULL,
    [billId] nvarchar(450) NOT NULL,
    [lineNumber] int NOT NULL,
    [description] nvarchar(max) NOT NULL,
    [quantity] decimal(10, 3) NOT NULL,
    [unitPrice] decimal(15, 2) NOT NULL,
    [amount] decimal(20, 2) NOT NULL,
    [createdAt] datetime2(3) NOT NULL CONSTRAINT [DF_VendorBillLine_createdAt] DEFAULT SYSUTCDATETIME(),
    [isArchived] bit NOT NULL CONSTRAINT [DF_VendorBillLine_isArchived] DEFAULT 0,
    CONSTRAINT [VendorBillLine_pkey] PRIMARY KEY ([id])
)
GO
CREATE TABLE [VendorBillPayment] (
    [id] nvarchar(450) NOT NULL,
    [billId] nvarchar(450) NOT NULL,
    [paymentDate] datetime2(3) NOT NULL,
    [amount] decimal(20, 2) NOT NULL,
    [paymentMethod] nvarchar(64) NOT NULL,
    [reference] nvarchar(max) NULL,
    [notes] nvarchar(max) NULL,
    [createdAt] datetime2(3) NOT NULL CONSTRAINT [DF_VendorBillPayment_createdAt] DEFAULT SYSUTCDATETIME(),
    [isArchived] bit NOT NULL CONSTRAINT [DF_VendorBillPayment_isArchived] DEFAULT 0,
    CONSTRAINT [VendorBillPayment_pkey] PRIMARY KEY ([id])
)
GO
CREATE INDEX [AuditLog_action_idx] ON [AuditLog] ([action])
GO
CREATE INDEX [AuditLog_entityId_idx] ON [AuditLog] ([entityId])
GO
CREATE INDEX [AuditLog_entity_idx] ON [AuditLog] ([entity])
GO
CREATE INDEX [AuditLog_mode_idx] ON [AuditLog] ([mode])
GO
CREATE INDEX [AuditLog_timestamp_idx] ON [AuditLog] ([timestamp])
GO
CREATE INDEX [AuditLog_userId_idx] ON [AuditLog] ([userId])
GO
CREATE INDEX [B2CPurchase_createdById_idx] ON [B2CPurchase] ([createdById])
GO
CREATE INDEX [B2CPurchase_isArchived_idx] ON [B2CPurchase] ([isArchived])
GO
CREATE INDEX [B2CPurchase_mode_idx] ON [B2CPurchase] ([mode])
GO
CREATE INDEX [B2CPurchase_purchaseDate_idx] ON [B2CPurchase] ([purchaseDate])
GO
CREATE UNIQUE INDEX [B2CPurchase_purchaseNumber_key] ON [B2CPurchase] ([purchaseNumber])
GO
CREATE INDEX [B2CPurchase_vehicleId_idx] ON [B2CPurchase] ([vehicleId])
GO
CREATE INDEX [B2CPurchase_vendorId_idx] ON [B2CPurchase] ([vendorId])
GO
CREATE INDEX [B2CSale_createdById_idx] ON [B2CSale] ([createdById])
GO
CREATE INDEX [B2CSale_customerId_idx] ON [B2CSale] ([customerId])
GO
CREATE INDEX [B2CSale_isArchived_idx] ON [B2CSale] ([isArchived])
GO
CREATE INDEX [B2CSale_mode_idx] ON [B2CSale] ([mode])
GO
CREATE INDEX [B2CSale_saleDate_idx] ON [B2CSale] ([saleDate])
GO
CREATE UNIQUE INDEX [B2CSale_saleNumber_key] ON [B2CSale] ([saleNumber])
GO
CREATE INDEX [B2CSale_vehicleId_idx] ON [B2CSale] ([vehicleId])
GO
CREATE INDEX [Backup_createdAt_idx] ON [Backup] ([createdAt])
GO
CREATE INDEX [Backup_status_idx] ON [Backup] ([status])
GO
CREATE INDEX [BankAccount_accountNumber_idx] ON [BankAccount] ([accountNumber])
GO
CREATE UNIQUE INDEX [BankAccount_accountNumber_key] ON [BankAccount] ([accountNumber])
GO
CREATE INDEX [BankAccount_isActive_idx] ON [BankAccount] ([isActive])
GO
CREATE INDEX [BankReconciliation_bankAccountId_idx] ON [BankReconciliation] ([bankAccountId])
GO
CREATE INDEX [BankReconciliation_reconciliationDate_idx] ON [BankReconciliation] ([reconciliationDate])
GO
CREATE INDEX [BankReconciliation_status_idx] ON [BankReconciliation] ([status])
GO
CREATE INDEX [BankStatement_bankAccountId_idx] ON [BankStatement] ([bankAccountId])
GO
CREATE INDEX [BankStatement_isReconciled_idx] ON [BankStatement] ([isReconciled])
GO
CREATE INDEX [BankStatement_statementDate_idx] ON [BankStatement] ([statementDate])
GO
CREATE INDEX [ChartOfAccounts_accountType_idx] ON [ChartOfAccounts] ([accountType])
GO
CREATE INDEX [ChartOfAccounts_code_idx] ON [ChartOfAccounts] ([code])
GO
CREATE UNIQUE INDEX [ChartOfAccounts_code_key] ON [ChartOfAccounts] ([code])
GO
CREATE INDEX [ChartOfAccounts_isActive_idx] ON [ChartOfAccounts] ([isActive])
GO
CREATE INDEX [ChartOfAccounts_parentId_idx] ON [ChartOfAccounts] ([parentId])
GO
CREATE INDEX [Customer_createdById_idx] ON [Customer] ([createdById])
GO
CREATE INDEX [Customer_isActive_idx] ON [Customer] ([isActive])
GO
CREATE INDEX [Customer_isArchived_idx] ON [Customer] ([isArchived])
GO
CREATE INDEX [Customer_mode_idx] ON [Customer] ([mode])
GO
CREATE INDEX [Customer_name_idx] ON [Customer] ([name])
GO
CREATE INDEX [Customer_type_idx] ON [Customer] ([type])
GO
CREATE INDEX [DepreciationSchedule_assetId_idx] ON [DepreciationSchedule] ([assetId])
GO
CREATE INDEX [DepreciationSchedule_isArchived_idx] ON [DepreciationSchedule] ([isArchived])
GO
CREATE INDEX [DepreciationSchedule_isPosted_idx] ON [DepreciationSchedule] ([isPosted])
GO
CREATE INDEX [DepreciationSchedule_periodDate_idx] ON [DepreciationSchedule] ([periodDate])
GO
CREATE INDEX [Employee_isActive_idx] ON [Employee] ([isActive])
GO
CREATE INDEX [Employee_isArchived_idx] ON [Employee] ([isArchived])
GO
CREATE INDEX [Employee_name_idx] ON [Employee] ([name])
GO
CREATE INDEX [Expense_createdById_idx] ON [Expense] ([createdById])
GO
CREATE INDEX [Expense_employeeId_idx] ON [Expense] ([employeeId])
GO
CREATE INDEX [Expense_expenseDate_idx] ON [Expense] ([expenseDate])
GO
CREATE UNIQUE INDEX [Expense_expenseNumber_key] ON [Expense] ([expenseNumber])
GO
CREATE INDEX [Expense_isArchived_idx] ON [Expense] ([isArchived])
GO
CREATE INDEX [Expense_mode_idx] ON [Expense] ([mode])
GO
CREATE INDEX [Expense_type_idx] ON [Expense] ([type])
GO
CREATE UNIQUE INDEX [ExpenseCategory_name_key] ON [ExpenseCategory] ([name])
GO
CREATE INDEX [ExpenseVehicle_expenseId_idx] ON [ExpenseVehicle] ([expenseId])
GO
CREATE INDEX [ExpenseVehicle_isArchived_idx] ON [ExpenseVehicle] ([isArchived])
GO
CREATE INDEX [ExpenseVehicle_vehicleId_idx] ON [ExpenseVehicle] ([vehicleId])
GO
CREATE INDEX [FBRLog_createdAt_idx] ON [FBRLog] ([createdAt])
GO
CREATE INDEX [FBRLog_invoiceId_idx] ON [FBRLog] ([invoiceId])
GO
CREATE INDEX [FBRLog_status_idx] ON [FBRLog] ([status])
GO
CREATE INDEX [FiscalPeriod_fiscalYearId_idx] ON [FiscalPeriod] ([fiscalYearId])
GO
CREATE UNIQUE INDEX [FiscalPeriod_fiscalYearId_periodNumber_key] ON [FiscalPeriod] ([fiscalYearId], [periodNumber])
GO
CREATE INDEX [FiscalPeriod_status_idx] ON [FiscalPeriod] ([status])
GO
CREATE INDEX [FiscalYear_isCurrent_idx] ON [FiscalYear] ([isCurrent])
GO
CREATE INDEX [FiscalYear_year_idx] ON [FiscalYear] ([year])
GO
CREATE UNIQUE INDEX [FiscalYear_year_key] ON [FiscalYear] ([year])
GO
CREATE INDEX [FixedAsset_assetNumber_idx] ON [FixedAsset] ([assetNumber])
GO
CREATE UNIQUE INDEX [FixedAsset_assetNumber_key] ON [FixedAsset] ([assetNumber])
GO
CREATE INDEX [FixedAsset_category_idx] ON [FixedAsset] ([category])
GO
CREATE INDEX [FixedAsset_isActive_idx] ON [FixedAsset] ([isActive])
GO
CREATE INDEX [FixedAsset_isArchived_idx] ON [FixedAsset] ([isArchived])
GO
CREATE INDEX [GeneralLedgerEntry_accountId_idx] ON [GeneralLedgerEntry] ([accountId])
GO
CREATE INDEX [GeneralLedgerEntry_customerId_idx] ON [GeneralLedgerEntry] ([customerId])
GO
CREATE INDEX [GeneralLedgerEntry_date_idx] ON [GeneralLedgerEntry] ([date])
GO
CREATE INDEX [GeneralLedgerEntry_employeeId_idx] ON [GeneralLedgerEntry] ([employeeId])
GO
CREATE INDEX [GeneralLedgerEntry_isArchived_idx] ON [GeneralLedgerEntry] ([isArchived])
GO
CREATE INDEX [GeneralLedgerEntry_journalId_idx] ON [GeneralLedgerEntry] ([journalId])
GO
CREATE INDEX [GeneralLedgerEntry_vendorId_idx] ON [GeneralLedgerEntry] ([vendorId])
GO
CREATE INDEX [InventoryItem_code_idx] ON [InventoryItem] ([code])
GO
CREATE UNIQUE INDEX [InventoryItem_code_key] ON [InventoryItem] ([code])
GO
CREATE INDEX [InventoryItem_isActive_idx] ON [InventoryItem] ([isActive])
GO
CREATE INDEX [InventoryTransaction_b2cPurchaseId_idx] ON [InventoryTransaction] ([b2cPurchaseId])
GO
CREATE INDEX [InventoryTransaction_b2cSaleId_idx] ON [InventoryTransaction] ([b2cSaleId])
GO
CREATE INDEX [InventoryTransaction_date_idx] ON [InventoryTransaction] ([date])
GO
CREATE INDEX [InventoryTransaction_isArchived_idx] ON [InventoryTransaction] ([isArchived])
GO
CREATE INDEX [InventoryTransaction_itemId_idx] ON [InventoryTransaction] ([itemId])
GO
CREATE INDEX [InventoryTransaction_mode_idx] ON [InventoryTransaction] ([mode])
GO
CREATE INDEX [InventoryTransaction_type_idx] ON [InventoryTransaction] ([type])
GO
CREATE INDEX [InventoryValuation_date_idx] ON [InventoryValuation] ([date])
GO
CREATE INDEX [InventoryValuation_itemId_idx] ON [InventoryValuation] ([itemId])
GO
CREATE INDEX [Invoice_customerId_idx] ON [Invoice] ([customerId])
GO
CREATE INDEX [Invoice_fbrInvoiceNumber_idx] ON [Invoice] ([fbrInvoiceNumber])
GO
CREATE UNIQUE INDEX [Invoice_fbrInvoiceNumber_key] ON [Invoice] ([fbrInvoiceNumber]) WHERE [fbrInvoiceNumber] IS NOT NULL
GO
CREATE INDEX [Invoice_invoiceDate_idx] ON [Invoice] ([invoiceDate])
GO
CREATE INDEX [Invoice_invoiceNumber_idx] ON [Invoice] ([invoiceNumber])
GO
CREATE UNIQUE INDEX [Invoice_invoiceNumber_key] ON [Invoice] ([invoiceNumber])
GO
CREATE INDEX [Invoice_isArchived_idx] ON [Invoice] ([isArchived])
GO
CREATE INDEX [Invoice_mode_idx] ON [Invoice] ([mode])
GO
CREATE INDEX [Invoice_status_idx] ON [Invoice] ([status])
GO
CREATE INDEX [InvoiceLine_invoiceId_idx] ON [InvoiceLine] ([invoiceId])
GO
CREATE INDEX [InvoiceLine_isArchived_idx] ON [InvoiceLine] ([isArchived])
GO
CREATE INDEX [InvoicePayment_invoiceId_idx] ON [InvoicePayment] ([invoiceId])
GO
CREATE INDEX [InvoicePayment_isArchived_idx] ON [InvoicePayment] ([isArchived])
GO
CREATE INDEX [InvoicePayment_paymentDate_idx] ON [InvoicePayment] ([paymentDate])
GO
CREATE INDEX [JournalEntry_date_idx] ON [JournalEntry] ([date])
GO
CREATE INDEX [JournalEntry_fiscalPeriodId_idx] ON [JournalEntry] ([fiscalPeriodId])
GO
CREATE INDEX [JournalEntry_isArchived_idx] ON [JournalEntry] ([isArchived])
GO
CREATE INDEX [JournalEntry_journalNumber_idx] ON [JournalEntry] ([journalNumber])
GO
CREATE UNIQUE INDEX [JournalEntry_journalNumber_key] ON [JournalEntry] ([journalNumber])
GO
CREATE INDEX [JournalEntry_journalType_idx] ON [JournalEntry] ([journalType])
GO
CREATE INDEX [JournalEntry_mode_idx] ON [JournalEntry] ([mode])
GO
CREATE INDEX [JournalEntry_status_idx] ON [JournalEntry] ([status])
GO
CREATE INDEX [JournalLine_accountId_idx] ON [JournalLine] ([accountId])
GO
CREATE INDEX [JournalLine_customerId_idx] ON [JournalLine] ([customerId])
GO
CREATE INDEX [JournalLine_employeeId_idx] ON [JournalLine] ([employeeId])
GO
CREATE INDEX [JournalLine_isArchived_idx] ON [JournalLine] ([isArchived])
GO
CREATE INDEX [JournalLine_journalId_idx] ON [JournalLine] ([journalId])
GO
CREATE INDEX [JournalLine_vendorId_idx] ON [JournalLine] ([vendorId])
GO
CREATE INDEX [LedgerEntry_accountId_idx] ON [LedgerEntry] ([accountId])
GO
CREATE INDEX [LedgerEntry_b2cPurchaseId_idx] ON [LedgerEntry] ([b2cPurchaseId])
GO
CREATE INDEX [LedgerEntry_b2cSaleId_idx] ON [LedgerEntry] ([b2cSaleId])
GO
CREATE INDEX [LedgerEntry_createdById_idx] ON [LedgerEntry] ([createdById])
GO
CREATE INDEX [LedgerEntry_customerId_idx] ON [LedgerEntry] ([customerId])
GO
CREATE INDEX [LedgerEntry_date_idx] ON [LedgerEntry] ([date])
GO
CREATE INDEX [LedgerEntry_expenseId_idx] ON [LedgerEntry] ([expenseId])
GO
CREATE INDEX [LedgerEntry_isArchived_idx] ON [LedgerEntry] ([isArchived])
GO
CREATE INDEX [LedgerEntry_ledgerType_idx] ON [LedgerEntry] ([ledgerType])
GO
CREATE INDEX [LedgerEntry_mode_idx] ON [LedgerEntry] ([mode])
GO
CREATE INDEX [LedgerEntry_paymentId_idx] ON [LedgerEntry] ([paymentId])
GO
CREATE INDEX [LedgerEntry_transactionType_idx] ON [LedgerEntry] ([transactionType])
GO
CREATE INDEX [LedgerEntry_vendorId_idx] ON [LedgerEntry] ([vendorId])
GO
CREATE INDEX [ModeTransfer_createdById_idx] ON [ModeTransfer] ([createdById])
GO
CREATE INDEX [ModeTransfer_fromAccountId_idx] ON [ModeTransfer] ([fromAccountId])
GO
CREATE UNIQUE INDEX [ModeTransfer_fromJournalId_key] ON [ModeTransfer] ([fromJournalId])
GO
CREATE INDEX [ModeTransfer_fromMode_idx] ON [ModeTransfer] ([fromMode])
GO
CREATE INDEX [ModeTransfer_isArchived_idx] ON [ModeTransfer] ([isArchived])
GO
CREATE INDEX [ModeTransfer_toAccountId_idx] ON [ModeTransfer] ([toAccountId])
GO
CREATE UNIQUE INDEX [ModeTransfer_toJournalId_key] ON [ModeTransfer] ([toJournalId])
GO
CREATE INDEX [ModeTransfer_toMode_idx] ON [ModeTransfer] ([toMode])
GO
CREATE INDEX [ModeTransfer_transferDate_idx] ON [ModeTransfer] ([transferDate])
GO
CREATE UNIQUE INDEX [ModeTransfer_transferNumber_key] ON [ModeTransfer] ([transferNumber])
GO
CREATE INDEX [Notification_createdAt_idx] ON [Notification] ([createdAt])
GO
CREATE INDEX [Notification_read_idx] ON [Notification] ([read])
GO
CREATE INDEX [Payment_accountId_idx] ON [Payment] ([accountId])
GO
CREATE INDEX [Payment_b2cPurchaseId_idx] ON [Payment] ([b2cPurchaseId])
GO
CREATE UNIQUE INDEX [Payment_b2cPurchaseId_key] ON [Payment] ([b2cPurchaseId]) WHERE [b2cPurchaseId] IS NOT NULL
GO
CREATE INDEX [Payment_b2cSaleId_idx] ON [Payment] ([b2cSaleId])
GO
CREATE UNIQUE INDEX [Payment_b2cSaleId_key] ON [Payment] ([b2cSaleId]) WHERE [b2cSaleId] IS NOT NULL
GO
CREATE INDEX [Payment_createdById_idx] ON [Payment] ([createdById])
GO
CREATE INDEX [Payment_customerId_idx] ON [Payment] ([customerId])
GO
CREATE INDEX [Payment_expenseId_idx] ON [Payment] ([expenseId])
GO
CREATE UNIQUE INDEX [Payment_expenseId_key] ON [Payment] ([expenseId]) WHERE [expenseId] IS NOT NULL
GO
CREATE INDEX [Payment_isArchived_idx] ON [Payment] ([isArchived])
GO
CREATE UNIQUE INDEX [Payment_journalEntryId_key] ON [Payment] ([journalEntryId]) WHERE [journalEntryId] IS NOT NULL
GO
CREATE INDEX [Payment_mode_idx] ON [Payment] ([mode])
GO
CREATE INDEX [Payment_paymentDate_idx] ON [Payment] ([paymentDate])
GO
CREATE UNIQUE INDEX [Payment_paymentNumber_key] ON [Payment] ([paymentNumber])
GO
CREATE INDEX [Payment_type_idx] ON [Payment] ([type])
GO
CREATE INDEX [Payment_vendorId_idx] ON [Payment] ([vendorId])
GO
CREATE INDEX [Session_expiresAt_idx] ON [Session] ([expiresAt])
GO
CREATE INDEX [Session_isImpersonating_idx] ON [Session] ([isImpersonating])
GO
CREATE INDEX [Session_lastActivityAt_idx] ON [Session] ([lastActivityAt])
GO
CREATE INDEX [Session_token_idx] ON [Session] ([token])
GO
CREATE UNIQUE INDEX [Session_token_key] ON [Session] ([token])
GO
CREATE INDEX [Session_userId_idx] ON [Session] ([userId])
GO
CREATE INDEX [TaxLedger_date_idx] ON [TaxLedger] ([date])
GO
CREATE INDEX [TaxLedger_isArchived_idx] ON [TaxLedger] ([isArchived])
GO
CREATE INDEX [TaxLedger_isPaid_idx] ON [TaxLedger] ([isPaid])
GO
CREATE INDEX [TaxLedger_taxType_idx] ON [TaxLedger] ([taxType])
GO
CREATE INDEX [TaxRate_effectiveFrom_idx] ON [TaxRate] ([effectiveFrom])
GO
CREATE INDEX [TaxRate_isActive_idx] ON [TaxRate] ([isActive])
GO
CREATE INDEX [TaxRate_isArchived_idx] ON [TaxRate] ([isArchived])
GO
CREATE INDEX [TaxRate_taxType_idx] ON [TaxRate] ([taxType])
GO
CREATE INDEX [User_email_idx] ON [User] ([email])
GO
CREATE UNIQUE INDEX [User_email_key] ON [User] ([email])
GO
CREATE INDEX [User_isActive_idx] ON [User] ([isActive])
GO
CREATE INDEX [User_isFirstAdmin_idx] ON [User] ([isFirstAdmin])
GO
CREATE INDEX [User_resetToken_idx] ON [User] ([resetToken])
GO
CREATE INDEX [User_role_idx] ON [User] ([role])
GO
CREATE INDEX [UserPermission_userId_idx] ON [UserPermission] ([userId])
GO
CREATE UNIQUE INDEX [UserPermission_userId_resource_key] ON [UserPermission] ([userId], [resource])
GO
CREATE INDEX [Vehicle_isActive_idx] ON [Vehicle] ([isActive])
GO
CREATE INDEX [Vehicle_isArchived_idx] ON [Vehicle] ([isArchived])
GO
CREATE UNIQUE INDEX [Vehicle_mode_vehicleNumber_key] ON [Vehicle] ([mode], [vehicleNumber])
GO
CREATE INDEX [Vehicle_vehicleNumber_idx] ON [Vehicle] ([vehicleNumber])
GO
CREATE INDEX [Vendor_createdById_idx] ON [Vendor] ([createdById])
GO
CREATE INDEX [Vendor_isActive_idx] ON [Vendor] ([isActive])
GO
CREATE INDEX [Vendor_isArchived_idx] ON [Vendor] ([isArchived])
GO
CREATE INDEX [Vendor_mode_idx] ON [Vendor] ([mode])
GO
CREATE INDEX [Vendor_personName_idx] ON [Vendor] ([personName])
GO
CREATE INDEX [VendorBill_billDate_idx] ON [VendorBill] ([billDate])
GO
CREATE INDEX [VendorBill_billNumber_idx] ON [VendorBill] ([billNumber])
GO
CREATE UNIQUE INDEX [VendorBill_billNumber_key] ON [VendorBill] ([billNumber])
GO
CREATE INDEX [VendorBill_isArchived_idx] ON [VendorBill] ([isArchived])
GO
CREATE INDEX [VendorBill_isPaid_idx] ON [VendorBill] ([isPaid])
GO
CREATE INDEX [VendorBill_vendorId_idx] ON [VendorBill] ([vendorId])
GO
CREATE INDEX [VendorBillLine_billId_idx] ON [VendorBillLine] ([billId])
GO
CREATE INDEX [VendorBillLine_isArchived_idx] ON [VendorBillLine] ([isArchived])
GO
CREATE INDEX [VendorBillPayment_billId_idx] ON [VendorBillPayment] ([billId])
GO
CREATE INDEX [VendorBillPayment_isArchived_idx] ON [VendorBillPayment] ([isArchived])
GO
CREATE INDEX [VendorBillPayment_paymentDate_idx] ON [VendorBillPayment] ([paymentDate])
GO
ALTER TABLE [AuditLog] ADD CONSTRAINT [AuditLog_userId_fkey] FOREIGN KEY ([userId]) REFERENCES [User] ([id]) ON UPDATE CASCADE
GO
ALTER TABLE [B2CPurchase] ADD CONSTRAINT [B2CPurchase_createdById_fkey] FOREIGN KEY ([createdById]) REFERENCES [User] ([id]) ON UPDATE CASCADE
GO
ALTER TABLE [B2CPurchase] ADD CONSTRAINT [B2CPurchase_vehicleId_fkey] FOREIGN KEY ([vehicleId]) REFERENCES [Vehicle] ([id]) ON DELETE SET NULL ON UPDATE CASCADE
GO
ALTER TABLE [B2CPurchase] ADD CONSTRAINT [B2CPurchase_vendorId_fkey] FOREIGN KEY ([vendorId]) REFERENCES [Vendor] ([id]) ON UPDATE CASCADE
GO
ALTER TABLE [B2CSale] ADD CONSTRAINT [B2CSale_createdById_fkey] FOREIGN KEY ([createdById]) REFERENCES [User] ([id]) ON UPDATE CASCADE
GO
ALTER TABLE [B2CSale] ADD CONSTRAINT [B2CSale_customerId_fkey] FOREIGN KEY ([customerId]) REFERENCES [Customer] ([id]) ON UPDATE CASCADE
GO
ALTER TABLE [B2CSale] ADD CONSTRAINT [B2CSale_vehicleId_fkey] FOREIGN KEY ([vehicleId]) REFERENCES [Vehicle] ([id]) ON DELETE SET NULL ON UPDATE CASCADE
GO
ALTER TABLE [BankReconciliation] ADD CONSTRAINT [BankReconciliation_bankAccountId_fkey] FOREIGN KEY ([bankAccountId]) REFERENCES [BankAccount] ([id]) ON UPDATE CASCADE
GO
ALTER TABLE [BankStatement] ADD CONSTRAINT [BankStatement_bankAccountId_fkey] FOREIGN KEY ([bankAccountId]) REFERENCES [BankAccount] ([id]) ON UPDATE CASCADE
GO
ALTER TABLE [ChartOfAccounts] ADD CONSTRAINT [ChartOfAccounts_parentId_fkey] FOREIGN KEY ([parentId]) REFERENCES [ChartOfAccounts] ([id]) ON DELETE SET NULL ON UPDATE CASCADE
GO
ALTER TABLE [Customer] ADD CONSTRAINT [Customer_createdById_fkey] FOREIGN KEY ([createdById]) REFERENCES [User] ([id]) ON UPDATE CASCADE
GO
ALTER TABLE [DepreciationSchedule] ADD CONSTRAINT [DepreciationSchedule_assetId_fkey] FOREIGN KEY ([assetId]) REFERENCES [FixedAsset] ([id]) ON UPDATE CASCADE
GO
ALTER TABLE [Employee] ADD CONSTRAINT [Employee_vehicleId_fkey] FOREIGN KEY ([vehicleId]) REFERENCES [Vehicle] ([id]) ON DELETE SET NULL ON UPDATE CASCADE
GO
ALTER TABLE [Expense] ADD CONSTRAINT [Expense_createdById_fkey] FOREIGN KEY ([createdById]) REFERENCES [User] ([id]) ON UPDATE CASCADE
GO
ALTER TABLE [Expense] ADD CONSTRAINT [Expense_employeeId_fkey] FOREIGN KEY ([employeeId]) REFERENCES [Employee] ([id]) ON DELETE SET NULL ON UPDATE CASCADE
GO
ALTER TABLE [ExpenseVehicle] ADD CONSTRAINT [ExpenseVehicle_expenseId_fkey] FOREIGN KEY ([expenseId]) REFERENCES [Expense] ([id]) ON UPDATE CASCADE
GO
ALTER TABLE [ExpenseVehicle] ADD CONSTRAINT [ExpenseVehicle_vehicleId_fkey] FOREIGN KEY ([vehicleId]) REFERENCES [Vehicle] ([id]) ON UPDATE CASCADE
GO
ALTER TABLE [FiscalPeriod] ADD CONSTRAINT [FiscalPeriod_fiscalYearId_fkey] FOREIGN KEY ([fiscalYearId]) REFERENCES [FiscalYear] ([id]) ON UPDATE CASCADE
GO
ALTER TABLE [GeneralLedgerEntry] ADD CONSTRAINT [GeneralLedgerEntry_accountId_fkey] FOREIGN KEY ([accountId]) REFERENCES [ChartOfAccounts] ([id]) ON UPDATE CASCADE
GO
ALTER TABLE [GeneralLedgerEntry] ADD CONSTRAINT [GeneralLedgerEntry_customerId_fkey] FOREIGN KEY ([customerId]) REFERENCES [Customer] ([id]) ON DELETE SET NULL ON UPDATE CASCADE
GO
ALTER TABLE [GeneralLedgerEntry] ADD CONSTRAINT [GeneralLedgerEntry_employeeId_fkey] FOREIGN KEY ([employeeId]) REFERENCES [Employee] ([id]) ON DELETE SET NULL ON UPDATE CASCADE
GO
ALTER TABLE [GeneralLedgerEntry] ADD CONSTRAINT [GeneralLedgerEntry_journalId_fkey] FOREIGN KEY ([journalId]) REFERENCES [JournalEntry] ([id]) ON DELETE SET NULL ON UPDATE CASCADE
GO
ALTER TABLE [GeneralLedgerEntry] ADD CONSTRAINT [GeneralLedgerEntry_vendorId_fkey] FOREIGN KEY ([vendorId]) REFERENCES [Vendor] ([id]) ON DELETE SET NULL ON UPDATE CASCADE
GO
ALTER TABLE [InventoryTransaction] ADD CONSTRAINT [InventoryTransaction_b2cPurchaseId_fkey] FOREIGN KEY ([b2cPurchaseId]) REFERENCES [B2CPurchase] ([id]) ON DELETE SET NULL ON UPDATE CASCADE
GO
ALTER TABLE [InventoryTransaction] ADD CONSTRAINT [InventoryTransaction_b2cSaleId_fkey] FOREIGN KEY ([b2cSaleId]) REFERENCES [B2CSale] ([id]) ON DELETE SET NULL ON UPDATE CASCADE
GO
ALTER TABLE [InventoryTransaction] ADD CONSTRAINT [InventoryTransaction_itemId_fkey] FOREIGN KEY ([itemId]) REFERENCES [InventoryItem] ([id]) ON UPDATE CASCADE
GO
ALTER TABLE [InventoryValuation] ADD CONSTRAINT [InventoryValuation_itemId_fkey] FOREIGN KEY ([itemId]) REFERENCES [InventoryItem] ([id]) ON UPDATE CASCADE
GO
ALTER TABLE [Invoice] ADD CONSTRAINT [Invoice_customerId_fkey] FOREIGN KEY ([customerId]) REFERENCES [Customer] ([id]) ON UPDATE CASCADE
GO
ALTER TABLE [Invoice] ADD CONSTRAINT [Invoice_taxRateId_fkey] FOREIGN KEY ([taxRateId]) REFERENCES [TaxRate] ([id]) ON DELETE SET NULL ON UPDATE CASCADE
GO
ALTER TABLE [InvoiceLine] ADD CONSTRAINT [InvoiceLine_invoiceId_fkey] FOREIGN KEY ([invoiceId]) REFERENCES [Invoice] ([id]) ON UPDATE CASCADE
GO
ALTER TABLE [InvoicePayment] ADD CONSTRAINT [InvoicePayment_invoiceId_fkey] FOREIGN KEY ([invoiceId]) REFERENCES [Invoice] ([id]) ON UPDATE CASCADE
GO
ALTER TABLE [JournalEntry] ADD CONSTRAINT [JournalEntry_fiscalPeriodId_fkey] FOREIGN KEY ([fiscalPeriodId]) REFERENCES [FiscalPeriod] ([id]) ON DELETE SET NULL ON UPDATE CASCADE
GO
ALTER TABLE [JournalLine] ADD CONSTRAINT [JournalLine_accountId_fkey] FOREIGN KEY ([accountId]) REFERENCES [ChartOfAccounts] ([id]) ON UPDATE CASCADE
GO
ALTER TABLE [JournalLine] ADD CONSTRAINT [JournalLine_customerId_fkey] FOREIGN KEY ([customerId]) REFERENCES [Customer] ([id]) ON DELETE SET NULL ON UPDATE CASCADE
GO
ALTER TABLE [JournalLine] ADD CONSTRAINT [JournalLine_employeeId_fkey] FOREIGN KEY ([employeeId]) REFERENCES [Employee] ([id]) ON DELETE SET NULL ON UPDATE CASCADE
GO
ALTER TABLE [JournalLine] ADD CONSTRAINT [JournalLine_journalId_fkey] FOREIGN KEY ([journalId]) REFERENCES [JournalEntry] ([id]) ON DELETE CASCADE ON UPDATE CASCADE
GO
ALTER TABLE [JournalLine] ADD CONSTRAINT [JournalLine_vendorId_fkey] FOREIGN KEY ([vendorId]) REFERENCES [Vendor] ([id]) ON DELETE SET NULL ON UPDATE CASCADE
GO
ALTER TABLE [LedgerEntry] ADD CONSTRAINT [LedgerEntry_accountId_fkey] FOREIGN KEY ([accountId]) REFERENCES [ChartOfAccounts] ([id]) ON DELETE SET NULL ON UPDATE CASCADE
GO
ALTER TABLE [LedgerEntry] ADD CONSTRAINT [LedgerEntry_b2cPurchaseId_fkey] FOREIGN KEY ([b2cPurchaseId]) REFERENCES [B2CPurchase] ([id]) ON DELETE SET NULL ON UPDATE CASCADE
GO
ALTER TABLE [LedgerEntry] ADD CONSTRAINT [LedgerEntry_b2cSaleId_fkey] FOREIGN KEY ([b2cSaleId]) REFERENCES [B2CSale] ([id]) ON DELETE SET NULL ON UPDATE CASCADE
GO
ALTER TABLE [LedgerEntry] ADD CONSTRAINT [LedgerEntry_createdById_fkey] FOREIGN KEY ([createdById]) REFERENCES [User] ([id]) ON UPDATE CASCADE
GO
ALTER TABLE [LedgerEntry] ADD CONSTRAINT [LedgerEntry_customerId_fkey] FOREIGN KEY ([customerId]) REFERENCES [Customer] ([id]) ON DELETE SET NULL ON UPDATE CASCADE
GO
ALTER TABLE [LedgerEntry] ADD CONSTRAINT [LedgerEntry_expenseId_fkey] FOREIGN KEY ([expenseId]) REFERENCES [Expense] ([id]) ON DELETE SET NULL ON UPDATE CASCADE
GO
ALTER TABLE [LedgerEntry] ADD CONSTRAINT [LedgerEntry_paymentId_fkey] FOREIGN KEY ([paymentId]) REFERENCES [Payment] ([id]) ON DELETE SET NULL ON UPDATE CASCADE
GO
ALTER TABLE [LedgerEntry] ADD CONSTRAINT [LedgerEntry_vendorId_fkey] FOREIGN KEY ([vendorId]) REFERENCES [Vendor] ([id]) ON DELETE SET NULL ON UPDATE CASCADE
GO
ALTER TABLE [ModeTransfer] ADD CONSTRAINT [ModeTransfer_createdById_fkey] FOREIGN KEY ([createdById]) REFERENCES [User] ([id]) ON UPDATE CASCADE
GO
ALTER TABLE [ModeTransfer] ADD CONSTRAINT [ModeTransfer_fromAccountId_fkey] FOREIGN KEY ([fromAccountId]) REFERENCES [ChartOfAccounts] ([id]) ON UPDATE CASCADE
GO
ALTER TABLE [ModeTransfer] ADD CONSTRAINT [ModeTransfer_fromJournalId_fkey] FOREIGN KEY ([fromJournalId]) REFERENCES [JournalEntry] ([id]) ON UPDATE CASCADE
GO
ALTER TABLE [ModeTransfer] ADD CONSTRAINT [ModeTransfer_toAccountId_fkey] FOREIGN KEY ([toAccountId]) REFERENCES [ChartOfAccounts] ([id]) ON UPDATE CASCADE
GO
ALTER TABLE [ModeTransfer] ADD CONSTRAINT [ModeTransfer_toJournalId_fkey] FOREIGN KEY ([toJournalId]) REFERENCES [JournalEntry] ([id]) ON UPDATE CASCADE
GO
ALTER TABLE [Payment] ADD CONSTRAINT [Payment_accountId_fkey] FOREIGN KEY ([accountId]) REFERENCES [ChartOfAccounts] ([id]) ON UPDATE CASCADE
GO
ALTER TABLE [Payment] ADD CONSTRAINT [Payment_b2cPurchaseId_fkey] FOREIGN KEY ([b2cPurchaseId]) REFERENCES [B2CPurchase] ([id]) ON DELETE SET NULL ON UPDATE CASCADE
GO
ALTER TABLE [Payment] ADD CONSTRAINT [Payment_b2cSaleId_fkey] FOREIGN KEY ([b2cSaleId]) REFERENCES [B2CSale] ([id]) ON DELETE SET NULL ON UPDATE CASCADE
GO
ALTER TABLE [Payment] ADD CONSTRAINT [Payment_createdById_fkey] FOREIGN KEY ([createdById]) REFERENCES [User] ([id]) ON UPDATE CASCADE
GO
ALTER TABLE [Payment] ADD CONSTRAINT [Payment_customerId_fkey] FOREIGN KEY ([customerId]) REFERENCES [Customer] ([id]) ON DELETE SET NULL ON UPDATE CASCADE
GO
ALTER TABLE [Payment] ADD CONSTRAINT [Payment_expenseId_fkey] FOREIGN KEY ([expenseId]) REFERENCES [Expense] ([id]) ON DELETE SET NULL ON UPDATE CASCADE
GO
ALTER TABLE [Payment] ADD CONSTRAINT [Payment_journalEntryId_fkey] FOREIGN KEY ([journalEntryId]) REFERENCES [JournalEntry] ([id]) ON DELETE SET NULL ON UPDATE CASCADE
GO
ALTER TABLE [Payment] ADD CONSTRAINT [Payment_vendorId_fkey] FOREIGN KEY ([vendorId]) REFERENCES [Vendor] ([id]) ON DELETE SET NULL ON UPDATE CASCADE
GO
ALTER TABLE [Session] ADD CONSTRAINT [Session_userId_fkey] FOREIGN KEY ([userId]) REFERENCES [User] ([id]) ON DELETE CASCADE ON UPDATE CASCADE
GO
ALTER TABLE [UserPermission] ADD CONSTRAINT [UserPermission_userId_fkey] FOREIGN KEY ([userId]) REFERENCES [User] ([id]) ON DELETE CASCADE ON UPDATE CASCADE
GO
ALTER TABLE [Vendor] ADD CONSTRAINT [Vendor_createdById_fkey] FOREIGN KEY ([createdById]) REFERENCES [User] ([id]) ON UPDATE CASCADE
GO
ALTER TABLE [VendorBill] ADD CONSTRAINT [VendorBill_taxRateId_fkey] FOREIGN KEY ([taxRateId]) REFERENCES [TaxRate] ([id]) ON DELETE SET NULL ON UPDATE CASCADE
GO
ALTER TABLE [VendorBill] ADD CONSTRAINT [VendorBill_vendorId_fkey] FOREIGN KEY ([vendorId]) REFERENCES [Vendor] ([id]) ON UPDATE CASCADE
GO
ALTER TABLE [VendorBillLine] ADD CONSTRAINT [VendorBillLine_billId_fkey] FOREIGN KEY ([billId]) REFERENCES [VendorBill] ([id]) ON UPDATE CASCADE
GO
ALTER TABLE [VendorBillPayment] ADD CONSTRAINT [VendorBillPayment_billId_fkey] FOREIGN KEY ([billId]) REFERENCES [VendorBill] ([id]) ON UPDATE CASCADE
GO
