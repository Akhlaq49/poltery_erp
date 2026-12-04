import { format } from "date-fns";
import { LoaderCircle, Eye, ChevronLeft, ChevronRight } from "lucide-react";
import { useState, useEffect } from "react";
import { FilterToggle } from "@/components/filter-toggle";
import { Badge } from "@/components/ui/badge";
import { Button } from "@/components/ui/button";
import { Command } from "@/components/ui/command";
import { DatePicker } from "@/components/ui/date-picker";
import { Dialog, DialogContent, DialogHeader, DialogTitle } from "@/components/ui/dialog";
import { Table, TableHeader, TableRow, TableHead, TableBody, TableCell } from "@/components/ui/table";
import { useBusinessMode } from "@/contexts/business-mode-context";
import { useUrlFilters } from "@/hooks/use-url-filters";
import { getCurrentMonthRange } from "@/lib/current-month-range";
import { getEntityLabel } from "@/lib/entity-labels";
import { useSearchParams } from "@/lib/navigation";
export function ActivityLogClient({ users }: { users?: any }) {
  const { mode } = useBusinessMode();
  const searchParams = useSearchParams();
  const [logs, setLogs] = useState([]);
  const [isLoading, setIsLoading] = useState(true);
  const [totalPages, setTotalPages] = useState(1);
  const [selectedLog, setSelectedLog] = useState(null);
  const [showFilters, setShowFilters] = useState(true);
  const { setFilter, setPage, clearFilters, getFilter } = useUrlFilters();
  const monthRange = getCurrentMonthRange();
  const page = parseInt(searchParams.get("page") || "1");
  const filters = {
    entity: searchParams.get("entity") || "all",
    action: searchParams.get("action") || "all",
    userId: searchParams.get("userId") || "all",
    fromDate: searchParams.get("fromDate") || monthRange.fromDate,
    toDate: searchParams.get("toDate") || monthRange.toDate
  };
  const fetchLogs = async pageNumber => {
    setIsLoading(true);
    try {
      const params = new URLSearchParams({
        page: pageNumber.toString(),
        limit: "50",
        mode
      });
      if (filters.entity && filters.entity !== "all") {
        params.append("entity", filters.entity);
      }
      if (filters.action && filters.action !== "all") {
        params.append("action", filters.action);
      }
      if (filters.userId && filters.userId !== "all") {
        params.append("userId", filters.userId);
      }
      if (filters.fromDate) {
        params.append("fromDate", filters.fromDate);
      }
      if (filters.toDate) {
        params.append("toDate", filters.toDate);
      }
      const response = await fetch(`/api/activity-logs?${params.toString()}`);
      const data = await response.json();
      if (data.logs) {
        setLogs(data.logs);
        setTotalPages(data.pagination.pages);
      }
    } catch (error) {
      console.error("Failed to fetch logs:", error);
    } finally {
      setIsLoading(false);
    }
  };
  useEffect(() => {
    fetchLogs(page);
  }, [page, mode, filters.entity, filters.action, filters.userId, filters.fromDate, filters.toDate]);
  const getActionClassName = action => {
    switch (action) {
      case "CREATE":
        return "bg-emerald-100 text-emerald-700 border-emerald-200";
      case "UPDATE":
        return "bg-blue-100 text-blue-700 border-blue-200";
      case "DELETE":
      case "ARCHIVE":
        return "bg-rose-100 text-rose-700 border-rose-200";
      default:
        return "bg-slate-100 text-slate-700 border-slate-200";
    }
  };
  if (isLoading && logs.length === 0) {
    return (
      <div className="flex justify-center p-8">
        <LoaderCircle className="h-8 w-8 animate-spin text-emerald-600" />
      </div>
    );
  } else {
    return (
      <div className="space-y-4">
        <div className="flex justify-end">
          <FilterToggle
            showFilters={showFilters}
            onToggle={() => setShowFilters(!showFilters)}
            activeCount={
              +(filters.entity !== "all") +
              +(filters.action !== "all") +
              +(filters.userId !== "all") +
              +!!filters.fromDate +
              +!!filters.toDate
            }
            onClear={() => {
              clearFilters();
            }}
          />
        </div>
        {showFilters && (
          <div className="space-y-4 p-4 border rounded-lg bg-muted/30">
            <div className="grid grid-cols-1 md:grid-cols-2 lg:grid-cols-4 gap-4">
              <div className="space-y-2">
                <label className="text-sm font-medium">Entity Type</label>
                <Command
                  value={filters.entity}
                  onValueChange={value => {
                    setFilter("entity", value);
                  }}
                  options={[
                    {
                      value: "all",
                      label: "All Entities"
                    },
                    {
                      value: "vendor",
                      label: "Vendor"
                    },
                    {
                      value: "customer",
                      label: "Customer"
                    },
                    {
                      value: "b2cpurchase",
                      label: "Purchase"
                    },
                    {
                      value: "b2csale",
                      label: "Sale"
                    },
                    {
                      value: "expense",
                      label: "Expense"
                    },
                    {
                      value: "payment",
                      label: "Payment"
                    },
                    {
                      value: "user",
                      label: "User"
                    }
                  ]}
                  placeholder="Select entity type"
                  searchPlaceholder="Search..."
                />
              </div>
              <div className="space-y-2">
                <label className="text-sm font-medium">Action</label>
                <Command
                  value={filters.action}
                  onValueChange={value => {
                    setFilter("action", value);
                  }}
                  options={[
                    {
                      value: "all",
                      label: "All Actions"
                    },
                    {
                      value: "create",
                      label: "Create"
                    },
                    {
                      value: "update",
                      label: "Update"
                    },
                    {
                      value: "archive",
                      label: "Archive"
                    },
                    {
                      value: "restore",
                      label: "Restore"
                    }
                  ]}
                  placeholder="Select action"
                  searchPlaceholder="Search..."
                />
              </div>
              <div className="space-y-2">
                <label className="text-sm font-medium">User</label>
                <Command
                  value={filters.userId}
                  onValueChange={value => {
                    setFilter("userId", value);
                  }}
                  options={[
                    {
                      value: "all",
                      label: "All Users"
                    },
                    ...users.map(user => ({
                      value: user.id,
                      label: `${user.name} (${user.email})`
                    }))
                  ]}
                  placeholder="Select user"
                  searchPlaceholder="Search users..."
                />
              </div>
              <div className="space-y-2">
                <label className="text-sm font-medium">From Date</label>
                <DatePicker
                  date={filters.fromDate ? new Date(filters.fromDate) : undefined}
                  onDateChange={date => {
                    setFilter("fromDate", date ? format(date, "yyyy-MM-dd") : "");
                  }}
                  placeholder="From date"
                />
              </div>
              <div className="space-y-2">
                <label className="text-sm font-medium">To Date</label>
                <DatePicker
                  date={filters.toDate ? new Date(filters.toDate) : undefined}
                  onDateChange={date => {
                    setFilter("toDate", date ? format(date, "yyyy-MM-dd") : "");
                  }}
                  placeholder="To date"
                />
              </div>
            </div>
          </div>
        )}
        <div className="rounded-md border">
          <Table>
            <TableHeader>
              <TableRow>
                <TableHead>{"Date & Time"}</TableHead>
                <TableHead>User</TableHead>
                <TableHead>Action</TableHead>
                <TableHead>Entity</TableHead>
                <TableHead>Details</TableHead>
                <TableHead className="text-right">View</TableHead>
              </TableRow>
            </TableHeader>
            <TableBody>
              {logs.length === 0 ? (
                <TableRow>
                  <TableCell colSpan={6} className="text-center py-8 text-muted-foreground">
                    No activity logs found.
                  </TableCell>
                </TableRow>
              ) : (
                logs.map(log => (
                  <TableRow key={log.id}>
                    <TableCell className="font-medium whitespace-nowrap">
                      {format(new Date(log.timestamp), "MMM dd, yyyy HH:mm:ss")}
                    </TableCell>
                    <TableCell>
                      <div className="flex flex-col">
                        <span className="font-medium">{log.user?.name || "System"}</span>
                        <span className="text-xs text-muted-foreground">{log.user?.email}</span>
                      </div>
                    </TableCell>
                    <TableCell>
                      <Badge variant="outline" className={getActionClassName(log.action)}>
                        {log.action}
                      </Badge>
                    </TableCell>
                    <TableCell>
                      <span className="font-medium">{getEntityLabel(log.entity)}</span>
                      <span className="ml-2 text-xs text-muted-foreground opacity-50">#{log.entityId.slice(-6)}</span>
                    </TableCell>
                    <TableCell className="max-w-50 truncate text-muted-foreground text-sm">
                      {log.action === "UPDATE" ? "Field changes detected" : `Action on ${getEntityLabel(log.entity)}`}
                    </TableCell>
                    <TableCell className="text-right">
                      <Button variant="ghost" size="icon" onClick={() => setSelectedLog(log)}>
                        <Eye className="h-4 w-4" />
                      </Button>
                    </TableCell>
                  </TableRow>
                ))
              )}
            </TableBody>
          </Table>
        </div>
        <div className="flex items-center justify-between px-2">
          <div className="text-sm text-muted-foreground">
            {"Page "}
            {page}
            {" of "}
            {totalPages}
          </div>
          <div className="flex items-center space-x-2">
            <Button
              variant="outline"
              size="sm"
              onClick={() => setPage(Math.max(1, page - 1))}
              disabled={page === 1 || isLoading}
            >
              <ChevronLeft className="h-4 w-4 mr-1" />
              Previous
            </Button>
            <Button
              variant="outline"
              size="sm"
              onClick={() => setPage(Math.min(totalPages, page + 1))}
              disabled={page === totalPages || isLoading}
            >
              Next
              <ChevronRight className="h-4 w-4 ml-1" />
            </Button>
          </div>
        </div>
        <Dialog open={!!selectedLog} onOpenChange={() => setSelectedLog(null)}>
          <DialogContent className="max-w-2xl max-h-[80vh] overflow-y-auto">
            <DialogHeader>
              <DialogTitle>Activity Details</DialogTitle>
            </DialogHeader>
            {selectedLog && (
              <div className="space-y-4 py-4">
                <div className="grid grid-cols-2 gap-4 text-sm">
                  <div>
                    <p className="text-muted-foreground">Action</p>
                    <Badge variant="outline" className={getActionClassName(selectedLog.action)}>
                      {selectedLog.action}
                    </Badge>
                  </div>
                  <div>
                    <p className="text-muted-foreground">Entity</p>
                    <p className="font-medium">
                      {getEntityLabel(selectedLog.entity)}
                      {" (ID:"} {selectedLog.entityId})
                    </p>
                  </div>
                  <div>
                    <p className="text-muted-foreground">Performed By</p>
                    <p className="font-medium">
                      {selectedLog.user?.name}
                      {" ("}
                      {selectedLog.user?.email})
                    </p>
                  </div>
                  <div>
                    <p className="text-muted-foreground">Timestamp</p>
                    <p className="font-medium">{format(new Date(selectedLog.timestamp), "MMMM dd, yyyy HH:mm:ss")}</p>
                  </div>
                </div>
                {selectedLog.oldValue && (
                  <div className="space-y-2">
                    <p className="text-sm font-semibold text-rose-600">Previous Value</p>
                    <pre className="bg-muted p-4 rounded-lg text-xs overflow-x-auto">
                      {JSON.stringify(selectedLog.oldValue, null, 2)}
                    </pre>
                  </div>
                )}
                {selectedLog.newValue && (
                  <div className="space-y-2">
                    <p className="text-sm font-semibold text-emerald-600">New Value</p>
                    <pre className="bg-muted p-4 rounded-lg text-xs overflow-x-auto">
                      {JSON.stringify(selectedLog.newValue, null, 2)}
                    </pre>
                  </div>
                )}
              </div>
            )}
          </DialogContent>
        </Dialog>
      </div>
    );
  }
}
