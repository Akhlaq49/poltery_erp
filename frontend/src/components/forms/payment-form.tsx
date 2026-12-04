import { format } from "date-fns";
import { LoaderCircle, CalendarIcon, RefreshCcw } from "lucide-react";
import { useState, useMemo, useEffect } from "react";
import { useForm } from "react-hook-form";
import { toast } from "sonner";
import { Button } from "@/components/ui/button";
import { Calendar } from "@/components/ui/calendar";
import { Command } from "@/components/ui/command";
import { DatePicker } from "@/components/ui/date-picker";
import { Drawer } from "@/components/ui/drawer";
import { Input } from "@/components/ui/input";
import { Label } from "@/components/ui/label";
import { Popover, PopoverTrigger, PopoverContent } from "@/components/ui/popover";
import { Skeleton } from "@/components/ui/skeleton";
import { Tabs, TabsList, TabsTrigger } from "@/components/ui/tabs";
import { Textarea } from "@/components/ui/textarea";
import { useBusinessMode } from "@/contexts/business-mode-context";
import { AMOUNT_TOLERANCE, isZeroAmount, absoluteAmount } from "@/lib/accounting/amounts";
import { getErrorMessageFromResponse, getErrorMessage } from "@/lib/api-error";
import { getBusinessModeBadgeClassName } from "@/lib/business-mode";
import { formatDateForInput } from "@/lib/date-format";
import { useRouter } from "@/lib/navigation";
import { filterSettlementAccounts, formatAccountLabel } from "@/lib/payment-method";
import { formatCurrency, cn } from "@/lib/utils";
function toPartyType(type) {
  if (type && type.toUpperCase().includes("VENDOR")) {
    return "VENDOR";
  } else {
    return "CUSTOMER";
  }
}
function toTransactionOption(transaction) {
  const dateLabel = format(new Date(transaction.date), "dd MMM yyyy");
  const statusLabel =
    Math.abs(transaction.remainingAmount) < AMOUNT_TOLERANCE
      ? "Settled"
      : transaction.remainingAmount > 0
        ? `Open ${formatCurrency(transaction.remainingAmount)}`
        : `Advance ${formatCurrency(Math.abs(transaction.remainingAmount))}`;
  return {
    value: transaction.id,
    label: `${transaction.number} • ${dateLabel} • ${transaction.partyName} • ${transaction.weightKg.toFixed(3)} KG • ${formatCurrency(transaction.amount)} • ${statusLabel}`,
    summary: transaction
  };
}
export function PaymentForm({
  open,
  onOpenChange,
  mode,
  vendors,
  customers,
  accounts,
  initialData
}: {
  open?: boolean;
  onOpenChange?: (...args: any[]) => any;
  mode?: string;
  vendors?: any;
  customers?: any;
  accounts?: any;
  initialData?: any;
}) {
  const router = useRouter();
  const { mode: contextMode, setIsBusy } = useBusinessMode();
  const defaultMode = mode || contextMode;
  const isEditing = !!initialData;
  const [isSaving, setIsSaving] = useState(false);
  const [isLoadingData, setIsLoadingData] = useState(false);
  const [partyBalance, setPartyBalance] = useState(null);
  const [partyBalanceStatus, setPartyBalanceStatus] = useState(null);
  const [isLoadingBalance, setIsLoadingBalance] = useState(false);
  const [date, setDate] = useState(new Date());
  const [paymentMode, setPaymentMode] = useState(mode || initialData?.mode || contextMode);
  const [allocationType, setAllocationType] = useState("standalone");
  const [transactionQuery, setTransactionQuery] = useState("");
  const [isLoadingTransactions, setIsLoadingTransactions] = useState(false);
  const [transactionsError, setTransactionsError] = useState(null);
  const [transactionOptions, setTransactionOptions] = useState([]);
  const [selectedTransaction, setSelectedTransaction] = useState(null);
  const [editingPaymentId, setEditingPaymentId] = useState(null);
  const { register, handleSubmit, setValue, watch, reset } = useForm<any>({
    defaultValues: {
      type: "VENDOR",
      paymentMethod: "CASH",
      transactionId: ""
    }
  });
  const partyType = watch("type") || "VENDOR";
  const personId = watch("personId");
  const transactionId = watch("transactionId");
  const accountId = watch("accountId");
  const paymentMethod = watch("paymentMethod") || "CASH";
  const chequeClearingDate = watch("chequeClearingDate");
  const isNegativeAmount = Number.parseFloat(String(watch("amount") ?? "").trim()) < 0;
  const normalizedAccounts = useMemo(
    () =>
      accounts.map(account => ({
        ...account,
        code: account.code || "",
        accountSubType: account.accountSubType || account.type || "BANK"
      })),
    [accounts]
  );
  const settlementAccounts = useMemo(
    () =>
      filterSettlementAccounts(normalizedAccounts, paymentMethod, {
        includeSelectedId: accountId
      }),
    [normalizedAccounts, paymentMethod, accountId]
  );
  const fetchPartyBalance = async (silent = false) => {
    if (!personId) {
      setPartyBalance(null);
      setPartyBalanceStatus(null);
      return;
    }
    setIsLoadingBalance(true);
    try {
      const response = await fetch(`/api/ledger/balance?entityId=${personId}&type=${partyType}&mode=${paymentMode}`);
      if (!response.ok) {
        throw Error(await getErrorMessageFromResponse(response, "Failed to fetch balance"));
      }
      const data = await response.json();
      setPartyBalance(data.balance);
      setPartyBalanceStatus(data.status || null);
    } catch (error) {
      console.error("Failed to fetch balance", error);
      setPartyBalance(null);
      setPartyBalanceStatus(null);
      if (silent) {
        toast.error(getErrorMessage(error, "Failed to refresh balance"));
      }
    } finally {
      setIsLoadingBalance(false);
    }
  };
  useEffect(() => {
    fetchPartyBalance();
  }, [personId, partyType, paymentMode]);
  useEffect(() => {
    (async () => {
      if (open) {
        if (initialData?.id) {
          setIsLoadingData(true);
          try {
            const initialMode = initialData.mode || defaultMode;
            setPaymentMode(initialMode);
            const url =
              toPartyType(initialData.type) === "VENDOR"
                ? `/api/payments/vendor/${initialData.id}`
                : `/api/payments/customer/${initialData.id}`;
            const response = await fetch(`${url}?mode=${initialMode}`);
            if (!response.ok) {
              throw Error(await getErrorMessageFromResponse(response, "Failed to fetch payment details"));
            }
            const data = await response.json();
            const loadedPartyType = toPartyType(data.partyType || data.type);
            const linkedOption = data.linkedTransaction ? toTransactionOption(data.linkedTransaction) : null;
            setPaymentMode(data.mode || initialMode);
            setAllocationType(data.transactionLinkKind || "standalone");
            setSelectedTransaction(linkedOption);
            setTransactionOptions(linkedOption ? [linkedOption] : []);
            setTransactionQuery("");
            setDate(new Date(data.paymentDate || data.date));
            setEditingPaymentId(data.paymentId || null);
            setValue("type", loadedPartyType);
            setValue("personId", data.vendorId || data.customerId || initialData.personId);
            setValue("transactionId", data.transactionId || "");
            setValue("amount", Number(data.amount));
            setValue("paymentMethod", data.paymentMethod || "CASH");
            setValue("accountId", data.accountId || initialData.accountId || "");
            setValue("notes", data.notes || initialData.notes || "");
            setValue("chequeNumber", data.chequeNumber || "");
            setValue("chequeBank", data.chequeBank || "");
            setValue(
              "chequeClearingDate",
              data.chequeClearDate ? format(new Date(data.chequeClearDate), "yyyy-MM-dd") : ""
            );
            setValue("onlineReference", data.onlineReference || data.onlineRef || "");
          } catch (error) {
            console.error("Error fetching payment details:", error);
            toast.error(getErrorMessage(error, "Could not load latest details. Showing cached data."));
            setDate(new Date(initialData.date));
            setPaymentMode(initialData.mode || defaultMode);
            setAllocationType("standalone");
            setSelectedTransaction(null);
            setTransactionOptions([]);
            setTransactionQuery("");
            setEditingPaymentId(null);
            setValue("type", toPartyType(initialData.type));
            setValue("personId", initialData.personId);
            setValue("transactionId", "");
            setValue("amount", initialData.amount);
            setValue("paymentMethod", initialData.paymentMethod || "CASH");
            setValue("accountId", initialData.accountId || "");
            setValue("notes", initialData.notes || "");
            setValue("chequeNumber", initialData.chequeNumber || "");
            setValue("chequeBank", initialData.chequeBank || "");
            setValue(
              "chequeClearingDate",
              initialData.chequeClearDate ? format(new Date(initialData.chequeClearDate), "yyyy-MM-dd") : ""
            );
            setValue("onlineReference", initialData.onlineRef || "");
          } finally {
            setIsLoadingData(false);
          }
          return;
        }
        setPaymentMode(defaultMode);
        setAllocationType("standalone");
        setSelectedTransaction(null);
        setTransactionOptions([]);
        setTransactionQuery("");
        setEditingPaymentId(null);
        reset({
          type: "VENDOR",
          paymentMethod: "CASH",
          transactionId: "",
          personId: "",
          accountId: "",
          amount: "",
          notes: "",
          chequeNumber: "",
          chequeBank: "",
          chequeClearingDate: "",
          onlineReference: ""
        });
        setDate(new Date());
      }
    })();
  }, [defaultMode, initialData, open, reset, setValue]);
  useEffect(() => {
    if (!open || !personId || allocationType === "direct") {
      if (!personId && !selectedTransaction) {
        setTransactionOptions([]);
      }
      setTransactionsError(null);
      return;
    }
    const timer = window.setTimeout(async () => {
      setIsLoadingTransactions(true);
      setTransactionsError(null);
      try {
        const params = new URLSearchParams({
          type: partyType,
          personId,
          mode: paymentMode,
          query: transactionQuery
        });
        if (editingPaymentId) {
          params.set("excludePaymentId", editingPaymentId);
        }
        const response = await fetch(`/api/payments/transactions?${params.toString()}`);
        if (!response.ok) {
          throw Error(await getErrorMessageFromResponse(response, "Failed to fetch transactions"));
        }
        const data = await response.json();
        const options = Array.isArray(data.items) ? data.items.map(toTransactionOption) : [];
        if (selectedTransaction && !options.some(option => option.value === selectedTransaction.value)) {
          options.unshift(selectedTransaction);
        }
        setTransactionOptions(options);
      } catch (error) {
        console.error("Failed to fetch linked transactions", error);
        setTransactionsError(getErrorMessage(error, "Failed to fetch linked transactions"));
      } finally {
        setIsLoadingTransactions(false);
      }
    }, 250);
    return () => window.clearTimeout(timer);
  }, [
    open,
    personId,
    partyType,
    paymentMode,
    transactionQuery,
    isEditing,
    editingPaymentId,
    selectedTransaction,
    allocationType
  ]);
  useEffect(() => {
    if (paymentMethod === "CHEQUE") {
      setValue("onlineReference", "");
      return;
    }
    if (paymentMethod === "ONLINE") {
      setValue("chequeNumber", "");
      setValue("chequeBank", "");
      setValue("chequeClearingDate", "");
      return;
    }
    setValue("chequeNumber", "");
    setValue("chequeBank", "");
    setValue("chequeClearingDate", "");
    setValue("onlineReference", "");
  }, [paymentMethod, setValue]);
  useEffect(() => {
    const isValidAccount = settlementAccounts.some(account => account.id === accountId);
    if (accountId && !isValidAccount) {
      setValue("accountId", "");
    } else if (!accountId && settlementAccounts.length === 1) {
      setValue("accountId", settlementAccounts[0].id);
    }
  }, [accountId, settlementAccounts, setValue]);
  const onSubmit = async values => {
    if (!values.personId) {
      toast.error("Please select a person");
      return;
    }
    if (!values.accountId) {
      toast.error(paymentMethod === "CASH" ? "Please select a cash account" : "Please select a bank account");
      return;
    }
    const parsedAmount = Number.parseFloat(String(values.amount ?? "").trim());
    if (!Number.isFinite(parsedAmount)) {
      toast.error("Please enter a valid amount");
      return;
    }
    if (isZeroAmount(parsedAmount) && !isEditing) {
      toast.error(partyType === "VENDOR" ? "Payment amount cannot be zero" : "Receipt amount cannot be zero");
      return;
    }
    const amount = absoluteAmount(parsedAmount);
    setIsSaving(true);
    setIsBusy(true);
    try {
      const type = values.type || partyType;
      const dateValue = formatDateForInput(date);
      let paymentDateValue = dateValue || undefined;
      if (isEditing && initialData) {
        const originalDate = formatDateForInput(new Date(initialData.date));
        if (dateValue === originalDate) {
          paymentDateValue = undefined;
        }
      }
      const payload: Record<string, any> = {
        id: isEditing ? initialData?.id : undefined,
        date: paymentDateValue,
        amount,
        paymentMethod: values.paymentMethod,
        notes: values.notes,
        chequeNumber: values.chequeNumber || null,
        chequeBank: values.chequeBank || null,
        chequeClearDate: values.chequeClearingDate ? formatDateForInput(new Date(values.chequeClearingDate)) : null,
        onlineReference: values.onlineReference || null,
        transactionId: values.transactionId || null,
        mode: paymentMode
      };
      if (type === "VENDOR") {
        payload.vendorId = values.personId;
        payload.accountId = values.accountId;
      } else {
        payload.customerId = values.personId;
        payload.depositAccountId = values.accountId;
      }
      const response = await fetch(type === "VENDOR" ? "/api/payments/vendor" : "/api/payments/customer", {
        method: isEditing ? "PUT" : "POST",
        headers: {
          "Content-Type": "application/json"
        },
        body: JSON.stringify(payload)
      });
      if (!response.ok) {
        throw Error(await getErrorMessageFromResponse(response, "Failed to save transaction"));
      }
      toast.success(
        isEditing
          ? "Transaction updated successfully"
          : type === "VENDOR"
            ? "Payment recorded successfully"
            : "Receipt recorded successfully"
      );
      window.dispatchEvent(new Event("refresh-global-search"));
      onOpenChange(false);
      router.refresh();
    } catch (error) {
      toast.error(getErrorMessage(error, "Failed to save transaction"));
    } finally {
      setIsSaving(false);
      setIsBusy(false);
    }
  };
  const personOptions =
    partyType === "VENDOR"
      ? vendors.map(vendor => ({
          value: vendor.id,
          label: `${vendor.personName}${vendor.companyName ? ` (${vendor.companyName})` : ""}`
        }))
      : customers.map(customer => ({
          value: customer.id,
          label: customer.name
        }));
  const accountOptions = settlementAccounts.map(account => ({
    value: account.id,
    label: formatAccountLabel({
      code: account.code || "",
      name: account.name,
      isActive: account.isActive
    })
  }));
  const title = isEditing
    ? partyType === "VENDOR"
      ? "Edit Vendor Payment"
      : "Edit Customer Receipt"
    : partyType === "VENDOR"
      ? "Record Vendor Payment"
      : "Record Customer Receipt";
  const description = isEditing
    ? partyType === "VENDOR"
      ? "Update payment details"
      : "Update receipt details"
    : partyType === "VENDOR"
      ? "Record a payment made to a vendor"
      : "Record a payment received from a customer";
  return (
    <Drawer
      open={open}
      onOpenChange={onOpenChange}
      title={
        <div className="flex items-center gap-2">
          {title}
          <span
            className={cn(
              "text-xs px-2 py-0.5 rounded-full font-medium border",
              getBusinessModeBadgeClassName(paymentMode)
            )}
          >
            {paymentMode}
          </span>
        </div>
      }
      description={description}
      maxWidth="md"
    >
      {isLoadingData ? (
        <div className="flex items-center justify-center py-12">
          <div className="text-center space-y-3">
            <LoaderCircle className="h-8 w-8 animate-spin mx-auto text-emerald-600" />
            <p className="text-sm text-muted-foreground">Loading payment data...</p>
          </div>
        </div>
      ) : (
        <form onSubmit={handleSubmit(onSubmit)} className="flex flex-col h-full">
          <div className="space-y-4 flex-1 overflow-y-auto pb-6">
            <Tabs
              value={partyType}
              onValueChange={value => {
                if (!isEditing) {
                  setValue("type", value);
                  setValue("personId", "");
                  setValue("transactionId", "");
                  setSelectedTransaction(null);
                  setTransactionOptions([]);
                  setTransactionQuery("");
                }
              }}
              className="w-full"
            >
              <TabsList className="grid w-full grid-cols-2 h-11">
                <TabsTrigger value="VENDOR" className="h-9" disabled={isEditing}>
                  Vendor Payment (Out)
                </TabsTrigger>
                <TabsTrigger value="CUSTOMER" className="h-9" disabled={isEditing}>
                  Customer Receipt (In)
                </TabsTrigger>
              </TabsList>
            </Tabs>
            <div className="grid grid-cols-1 md:grid-cols-2 gap-4">
              <div className="space-y-2">
                <Label>Date</Label>
                <Popover>
                  <PopoverTrigger asChild>
                    <Button
                      variant="outline"
                      className={cn(
                        "w-full justify-start text-left font-normal h-11",
                        !date && "text-muted-foreground"
                      )}
                    >
                      <CalendarIcon className="mr-2 h-4 w-4" />
                      {date ? format(date, "PPP") : <span>Pick a date</span>}
                    </Button>
                  </PopoverTrigger>
                  <PopoverContent className="w-auto p-0" align="start">
                    <Calendar
                      mode="single"
                      selected={date}
                      onSelect={selected => selected && setDate(selected)}
                      initialFocus
                    />
                  </PopoverContent>
                </Popover>
              </div>
              <div className="space-y-2">
                <div className="flex justify-between items-center">
                  <Label>Amount (PKR) *</Label>
                  {personId && (
                    <div className="flex items-center gap-2">
                      <span className="text-xs text-muted-foreground">Current Balance:</span>
                      {isLoadingBalance ? (
                        <Skeleton className="h-4 w-16" />
                      ) : (
                        <span
                          className={cn(
                            "text-xs font-bold",
                            partyBalanceStatus === "SETTLED"
                              ? "text-muted-foreground"
                              : partyBalanceStatus === "PAYABLE" || partyBalanceStatus === "RECEIVABLE"
                                ? "text-emerald-600 dark:text-emerald-400"
                                : "text-blue-600 dark:text-blue-400"
                          )}
                        >
                          {partyBalance !== null && (
                            <>
                              {formatCurrency(Math.abs(partyBalance))}
                              <span className="ml-0.5 text-[10px] text-muted-foreground">
                                {partyBalanceStatus === "SETTLED"
                                  ? "Settled"
                                  : partyBalanceStatus === "PAYABLE"
                                    ? "Payable"
                                    : partyBalanceStatus === "RECEIVABLE"
                                      ? "Receivable"
                                      : "Advance"}
                              </span>
                            </>
                          )}
                        </span>
                      )}
                      <Button
                        type="button"
                        variant="ghost"
                        size="icon"
                        className="h-5 w-5 -mr-1"
                        onClick={() => fetchPartyBalance(true)}
                        disabled={isLoadingBalance}
                      >
                        <RefreshCcw className={cn("h-3 w-3", isLoadingBalance && "animate-spin")} />
                      </Button>
                    </div>
                  )}
                </div>
                <Input
                  type="number"
                  step="0.01"
                  placeholder="0.00"
                  {...register("amount")}
                  className="h-11 font-mono text-lg"
                />
                {isNegativeAmount && (
                  <p className="text-xs text-muted-foreground">
                    {partyType === "VENDOR"
                      ? "Negative input is treated as a normal vendor payment amount. It still records money paid to the vendor and can create an advance to vendor."
                      : "Negative input is treated as a normal customer receipt amount. It still records money received from the customer and can create an advance from customer."}
                  </p>
                )}
                {isEditing && (
                  <p className="text-xs text-muted-foreground">
                    {"Enter "}
                    <span className="font-medium">0</span>
                    {" only if you need to remove this"} {partyType === "VENDOR" ? "payment" : "receipt"}
                    {" entry and its accounting effect."}
                  </p>
                )}
              </div>
            </div>
            <div className="grid grid-cols-1 gap-4">
              <div className="space-y-2">
                <Label>
                  {partyType === "VENDOR" ? "Select Vendor" : "Select Customer"}
                  {" *"}
                </Label>
                <Command
                  value={personId}
                  onValueChange={value => {
                    setValue("personId", value);
                    if (allocationType !== "direct") {
                      setValue("transactionId", "");
                      setSelectedTransaction(null);
                      setTransactionOptions([]);
                      setTransactionQuery("");
                    }
                  }}
                  options={personOptions}
                  placeholder={`Search ${partyType === "VENDOR" ? "vendor" : "customer"}...`}
                  searchPlaceholder="Type to search..."
                  disabled={allocationType === "direct"}
                />
                {allocationType === "direct" && (
                  <p className="text-xs text-muted-foreground">
                    {"This party is locked because the payment originates from its linked "}
                    {partyType === "VENDOR" ? "purchase" : "sale"}
                    {" record."}
                  </p>
                )}
              </div>
              <div className="space-y-2">
                <Label>
                  {"Link to "}
                  {partyType === "VENDOR" ? "Purchase" : "Sale"}
                  {" (Optional)"}
                </Label>
                <Command
                  value={transactionId}
                  onValueChange={value => {
                    setValue("transactionId", value);
                    setSelectedTransaction(transactionOptions.find(option => option.value === value) || null);
                  }}
                  options={transactionOptions}
                  placeholder={
                    personId
                      ? `Search ${partyType === "VENDOR" ? "purchases" : "sales"} by number, name, amount, or weight`
                      : `Select a ${partyType === "VENDOR" ? "vendor" : "customer"} first`
                  }
                  searchPlaceholder="Search by number, name, weight, amount..."
                  emptyText={
                    personId
                      ? `No ${partyType === "VENDOR" ? "purchases" : "sales"} with remaining outstanding found.`
                      : `Select a ${partyType === "VENDOR" ? "vendor" : "customer"} first.`
                  }
                  disabled={!personId || allocationType === "direct"}
                  onSearchChange={setTransactionQuery}
                  isLoading={isLoadingTransactions}
                  wrapOptions
                />
                <p className="text-xs text-muted-foreground">
                  Optional. Link this {partyType === "VENDOR" ? "payment" : "receipt"}
                  {" to a specific"} {partyType === "VENDOR" ? "purchase" : "sale"}
                  {" so it follows that record during archive and restore."}
                </p>
                {transactionsError && <p className="text-xs text-destructive">{transactionsError}</p>}
              </div>
              {selectedTransaction && (
                <div className="rounded-xl border bg-muted/30 p-4 space-y-2">
                  <div className="flex items-center justify-between gap-3">
                    <div className="font-semibold text-sm">{selectedTransaction.summary.number}</div>
                    <div className="text-xs text-muted-foreground">
                      {format(new Date(selectedTransaction.summary.date), "dd MMM yyyy")}
                    </div>
                  </div>
                  <div className="text-sm text-muted-foreground">{selectedTransaction.summary.partyName}</div>
                  <div className="grid grid-cols-1 md:grid-cols-3 gap-3 text-xs">
                    <div>
                      <span className="text-muted-foreground">Weight</span>
                      <div className="font-semibold text-foreground">
                        {selectedTransaction.summary.weightKg.toFixed(3)}
                        {" KG"}
                      </div>
                    </div>
                    <div>
                      <span className="text-muted-foreground">Document Total</span>
                      <div className="font-semibold text-foreground">
                        {formatCurrency(selectedTransaction.summary.amount)}
                      </div>
                    </div>
                    <div>
                      <span className="text-muted-foreground">Outstanding</span>
                      <div
                        className={cn(
                          "font-semibold",
                          Math.abs(selectedTransaction.summary.remainingAmount) < AMOUNT_TOLERANCE
                            ? "text-muted-foreground"
                            : selectedTransaction.summary.remainingAmount > 0
                              ? "text-emerald-600 dark:text-emerald-400"
                              : "text-blue-600 dark:text-blue-400"
                        )}
                      >
                        {Math.abs(selectedTransaction.summary.remainingAmount) < AMOUNT_TOLERANCE
                          ? "Settled"
                          : selectedTransaction.summary.remainingAmount > 0
                            ? formatCurrency(selectedTransaction.summary.remainingAmount)
                            : `Advance ${formatCurrency(Math.abs(selectedTransaction.summary.remainingAmount))}`}
                      </div>
                    </div>
                  </div>
                  {allocationType === "direct" && (
                    <p className="text-xs text-muted-foreground">
                      This link is managed by the original {partyType === "VENDOR" ? "purchase" : "sale"}
                      {" entry and cannot be reassigned from this dialog."}
                    </p>
                  )}
                </div>
              )}
            </div>
            <div className="grid grid-cols-1 md:grid-cols-2 gap-4">
              <div className="space-y-2">
                <Label>Payment Method</Label>
                <Command
                  value={paymentMethod}
                  onValueChange={value => setValue("paymentMethod", value)}
                  options={[
                    {
                      value: "CASH",
                      label: "Cash"
                    },
                    {
                      value: "BANK",
                      label: "Bank Transfer"
                    },
                    {
                      value: "CHEQUE",
                      label: "Cheque"
                    },
                    {
                      value: "ONLINE",
                      label: "Online Payment"
                    }
                  ]}
                  placeholder="Select payment method"
                  searchPlaceholder="Search methods..."
                />
              </div>
            </div>
            <div className="space-y-2">
              <Label>
                {paymentMethod === "CASH" ? "Cash Account" : "Bank Account"}
                {" *"}
              </Label>
              <Command
                value={accountId}
                onValueChange={value => setValue("accountId", value)}
                options={accountOptions}
                placeholder={paymentMethod === "CASH" ? "Select cash account" : "Select bank account"}
                searchPlaceholder="Search accounts..."
                emptyText={
                  paymentMethod === "CASH"
                    ? "No active cash accounts available."
                    : "No active bank accounts available. Ask the first admin to add one in Settings."
                }
                wrapOptions
              />
            </div>
            {paymentMethod === "CHEQUE" && (
              <div className="grid grid-cols-1 md:grid-cols-2 gap-4">
                <div className="space-y-2">
                  <Label>Cheque Number</Label>
                  <Input {...register("chequeNumber")} placeholder="Cheque #" className="h-11" />
                </div>
                <div className="space-y-2">
                  <Label>Bank Name</Label>
                  <Input {...register("chequeBank")} placeholder="Bank name" className="h-11" />
                </div>
                <div className="space-y-2">
                  <Label>Clearing Date</Label>
                  <DatePicker
                    date={chequeClearingDate ? new Date(chequeClearingDate) : undefined}
                    onDateChange={clearingDate =>
                      setValue("chequeClearingDate", clearingDate ? format(clearingDate, "yyyy-MM-dd") : "")
                    }
                    placeholder="Pick a clearing date"
                  />
                </div>
              </div>
            )}
            {paymentMethod === "ONLINE" && (
              <div className="space-y-2">
                <Label>Reference Number</Label>
                <Input {...register("onlineReference")} placeholder="Transaction reference" className="h-11" />
              </div>
            )}
            <div className="space-y-2">
              <Label>Notes</Label>
              <Textarea {...register("notes")} placeholder="Optional notes..." className="resize-none" rows={3} />
            </div>
          </div>
          <div className="sticky bottom-0 flex gap-3 px-6 py-4 bg-background border-t mt-auto">
            <Button
              type="button"
              variant="outline"
              onClick={() => onOpenChange(false)}
              className="flex-1 h-11"
              disabled={isSaving}
            >
              Cancel
            </Button>
            <Button
              type="submit"
              className={cn(
                "flex-1 h-11 text-white",
                partyType === "VENDOR"
                  ? "bg-linear-to-r from-red-600 to-rose-600 hover:from-red-700 hover:to-rose-700"
                  : "bg-linear-to-r from-emerald-600 to-teal-600 hover:from-emerald-700 hover:to-teal-700"
              )}
              disabled={isSaving}
            >
              {isSaving && <LoaderCircle className="mr-2 h-4 w-4 animate-spin" />}
              {isEditing ? "Update Transaction" : partyType === "VENDOR" ? "Record Payment" : "Record Receipt"}
            </Button>
          </div>
        </form>
      )}
    </Drawer>
  );
}
