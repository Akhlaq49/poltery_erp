import { zodResolver } from "@hookform/resolvers/zod";
import { LoaderCircle } from "lucide-react";
import { useState, useEffect } from "react";
import { useForm } from "react-hook-form";
import { toast } from "sonner";
import * as z from "zod";
import { Button } from "@/components/ui/button";
import { Command } from "@/components/ui/command";
import { Drawer } from "@/components/ui/drawer";
import { Input } from "@/components/ui/input";
import { Label } from "@/components/ui/label";
import { Select, SelectTrigger, SelectValue, SelectContent, SelectItem } from "@/components/ui/select";
import { useBusinessMode } from "@/contexts/business-mode-context";
import { getErrorMessageFromResponse, getErrorMessage } from "@/lib/api-error";
import { getBusinessModeBadgeClassName } from "@/lib/business-mode";
import { useRouter } from "@/lib/navigation";
import { cn } from "@/lib/utils";
const employeeSchema = z.object({
  name: z.string().min(2, "Name required"),
  role: z.string().min(2, "Role required"),
  customRole: z.string().optional(),
  cnic: z.string().optional(),
  phone: z.string().optional(),
  salaryType: z.enum(["DAILY", "WEEKLY", "MONTHLY"]),
  salaryAmount: z.string().min(1, "Salary amount required"),
  vehicleId: z.string().optional()
});
export function EmployeeForm({
  open,
  onOpenChange,
  vehicles,
  employee
}: {
  open?: boolean;
  onOpenChange?: (...args: any[]) => any;
  vehicles?: any;
  employee?: any;
}) {
  const [isSaving, setIsSaving] = useState(false);
  const router = useRouter();
  const { mode } = useBusinessMode();
  const {
    register,
    handleSubmit,
    formState: { errors },
    setValue,
    watch,
    reset
  } = useForm<z.infer<typeof employeeSchema>>({
    resolver: zodResolver(employeeSchema),
    defaultValues: {
      salaryType: "MONTHLY"
    }
  });
  const salaryType = watch("salaryType");
  const vehicleId = watch("vehicleId");
  const role = watch("role");
  useEffect(() => {
    if (employee) {
      const isPredefinedRole = [
        "Driver",
        "Helper",
        "Loader",
        "Cleaner",
        "Supervisor",
        "Manager",
        "Accountant",
        "Sales Representative",
        "Delivery Boy",
        "Warehouse Worker",
        "Security Guard",
        "Veterinarian",
        "Farm Worker",
        "Technician"
      ].includes(employee.role);
      setValue("name", employee.name);
      setValue("role", isPredefinedRole ? employee.role : "Other");
      setValue("customRole", isPredefinedRole ? "" : employee.role);
      setValue("cnic", employee.cnic || "");
      setValue("phone", employee.phone);
      setValue("salaryType", employee.salaryType);
      setValue("salaryAmount", employee.salaryAmount.toString());
      setValue("vehicleId", employee.vehicleId || "");
    } else {
      reset({
        salaryType: "MONTHLY"
      });
    }
  }, [employee, setValue, reset]);
  const onSubmit = async values => {
    setIsSaving(true);
    try {
      const resolvedRole = values.role === "Other" && values.customRole ? values.customRole : values.role;
      const response = await fetch(employee ? `/api/employees/${employee.id}` : "/api/employees", {
        method: employee ? "PUT" : "POST",
        headers: {
          "Content-Type": "application/json"
        },
        body: JSON.stringify({
          ...values,
          role: resolvedRole,
          salaryAmount: parseFloat(values.salaryAmount),
          vehicleId: values.vehicleId || null,
          mode: employee ? employee.mode : mode
        })
      });
      if (!response.ok) {
        throw Error(
          await getErrorMessageFromResponse(response, `Failed to ${employee ? "update" : "create"} employee`)
        );
      }
      toast.success(`Employee ${employee ? "updated" : "created"} successfully`);
      reset();
      onOpenChange(false);
      router.refresh();
    } catch (error) {
      toast.error(getErrorMessage(error, `Failed to ${employee ? "update" : "create"} employee`));
    } finally {
      setIsSaving(false);
    }
  };
  const employeeMode = employee?.mode || mode;
  const title = (
    <div className="flex items-center gap-2">
      {employee ? "Edit Employee" : "Add New Employee"}
      <span
        className={cn(
          "text-xs px-2 py-0.5 rounded-full font-medium border",
          getBusinessModeBadgeClassName(employeeMode)
        )}
      >
        {employeeMode}
      </span>
    </div>
  );
  return (
    <Drawer
      open={open}
      onOpenChange={onOpenChange}
      title={title}
      description={employee ? "Update employee information" : "Register a new employee with salary details"}
      maxWidth="md"
    >
      <form onSubmit={handleSubmit(onSubmit)} className="flex flex-col h-full">
        <div className="space-y-4 flex-1 overflow-y-auto pb-6">
          <div className="space-y-2">
            <Label>Name *</Label>
            <Input {...register("name")} placeholder="Enter name" className="glass h-11" />
            {errors.name && <p className="text-sm text-destructive">{errors.name.message}</p>}
          </div>
          <div className="space-y-2">
            <Label>Role *</Label>
            <Select value={role} onValueChange={value => setValue("role", value)}>
              <SelectTrigger className="glass h-11">
                <SelectValue placeholder="Select role" />
              </SelectTrigger>
              <SelectContent className="glass-card">
                <SelectItem value="Driver">Driver</SelectItem>
                <SelectItem value="Helper">Helper</SelectItem>
                <SelectItem value="Loader">Loader</SelectItem>
                <SelectItem value="Cleaner">Cleaner</SelectItem>
                <SelectItem value="Supervisor">Supervisor</SelectItem>
                <SelectItem value="Manager">Manager</SelectItem>
                <SelectItem value="Accountant">Accountant</SelectItem>
                <SelectItem value="Sales Representative">Sales Representative</SelectItem>
                <SelectItem value="Delivery Boy">Delivery Boy</SelectItem>
                <SelectItem value="Warehouse Worker">Warehouse Worker</SelectItem>
                <SelectItem value="Security Guard">Security Guard</SelectItem>
                <SelectItem value="Veterinarian">Veterinarian</SelectItem>
                <SelectItem value="Farm Worker">Farm Worker</SelectItem>
                <SelectItem value="Technician">Technician</SelectItem>
                <SelectItem value="Other">Other</SelectItem>
              </SelectContent>
            </Select>
            {errors.role && <p className="text-sm text-destructive">{errors.role.message}</p>}
          </div>
          {role === "Other" && (
            <div className="space-y-2">
              <Label>Specify Role (Optional)</Label>
              <Input {...register("customRole")} placeholder="Enter custom role" className="glass h-11" />
            </div>
          )}
          <div className="space-y-2">
            <Label>CNIC</Label>
            <Input {...register("cnic")} placeholder="12345-1234567-1" className="glass h-11" />
          </div>
          <div className="space-y-2">
            <Label>Phone Number (Optional)</Label>
            <Input {...register("phone")} placeholder="03001234567" className="glass h-11" />
          </div>
          <div className="space-y-2">
            <Label>Salary Type *</Label>
            <Select value={salaryType} onValueChange={value => setValue("salaryType", value as z.infer<typeof employeeSchema>["salaryType"])}>
              <SelectTrigger className="glass h-11">
                <SelectValue />
              </SelectTrigger>
              <SelectContent className="glass-card">
                <SelectItem value="DAILY">Daily</SelectItem>
                <SelectItem value="WEEKLY">Weekly</SelectItem>
                <SelectItem value="MONTHLY">Monthly</SelectItem>
              </SelectContent>
            </Select>
          </div>
          <div className="space-y-2">
            <Label>Salary Amount (PKR) *</Label>
            <Input {...register("salaryAmount")} type="number" step="0.01" placeholder="0.00" className="glass h-11" />
            {errors.salaryAmount && <p className="text-sm text-destructive">{errors.salaryAmount.message}</p>}
          </div>
          <div className="space-y-2">
            <Label>Assigned Vehicle (Optional)</Label>
            <Command
              value={vehicleId}
              onValueChange={value => setValue("vehicleId", value)}
              options={vehicles.map(vehicle => ({
                value: vehicle.id,
                label: vehicle.vehicleNumber
              }))}
              placeholder="Select vehicle"
              searchPlaceholder="Search vehicles..."
            />
          </div>
        </div>
        <div className="sticky bottom-0 flex gap-3 px-6 py-4 bg-background border-t">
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
            className="flex-1 h-11 bg-linear-to-r from-emerald-600 to-teal-600 hover:from-emerald-700 hover:to-teal-700"
            disabled={isSaving}
          >
            {isSaving && <LoaderCircle className="mr-2 h-4 w-4 animate-spin" />}
            {employee ? "Update" : "Create"}
            {" Employee"}
          </Button>
        </div>
      </form>
    </Drawer>
  );
}
