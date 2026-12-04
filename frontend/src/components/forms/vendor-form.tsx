import { zodResolver } from "@hookform/resolvers/zod";
import { LoaderCircle } from "lucide-react";
import { useState, useEffect } from "react";
import { useForm } from "react-hook-form";
import { toast } from "sonner";
import * as z from "zod";
import { Button } from "@/components/ui/button";
import { Drawer } from "@/components/ui/drawer";
import { Input } from "@/components/ui/input";
import { Label } from "@/components/ui/label";
import { useBusinessMode } from "@/contexts/business-mode-context";
import { getErrorMessageFromResponse, getErrorMessage } from "@/lib/api-error";
import { getBusinessModeBadgeClassName } from "@/lib/business-mode";
import { useRouter } from "@/lib/navigation";
import { cn } from "@/lib/utils";
const vendorSchema = z.object({
  personName: z.string().min(2, "Name required"),
  companyName: z.string().optional(),
  phonesText: z.string().optional(),
  cnic: z.string().optional(),
  ntn: z.string().optional(),
  gstStrn: z.string().optional(),
  city: z.string().optional(),
  area: z.string().optional(),
  address: z.string().optional(),
  bankName: z.string().optional(),
  accountNumber: z.string().optional(),
  accountTitle: z.string().optional()
});
export function VendorForm({
  open,
  onOpenChange,
  vendor
}: {
  open?: boolean;
  onOpenChange?: (...args: any[]) => any;
  vendor?: any;
}) {
  const [isSaving, setIsSaving] = useState(false);
  const router = useRouter();
  const { mode } = useBusinessMode();
  const {
    register,
    handleSubmit,
    formState: { errors },
    setValue,
    reset
  } = useForm<z.infer<typeof vendorSchema>>({
    resolver: zodResolver(vendorSchema),
    defaultValues: {}
  });
  useEffect(() => {
    if (vendor) {
      setValue("personName", vendor.personName);
      setValue("companyName", vendor.companyName || "");
      setValue("phonesText", vendor.phones?.join(", ") || "");
      setValue("cnic", vendor.cnic || "");
      setValue("ntn", vendor.ntn || "");
      setValue("gstStrn", vendor.gstStrn || "");
      setValue("city", vendor.city || "");
      setValue("area", vendor.area || "");
      setValue("address", vendor.address || "");
      setValue("bankName", vendor.bankName || "");
      setValue("accountNumber", vendor.accountNumber || "");
      setValue("accountTitle", vendor.accountTitle || "");
    } else {
      reset({
        personName: "",
        companyName: "",
        phonesText: "",
        cnic: "",
        ntn: "",
        gstStrn: "",
        city: "",
        area: "",
        address: "",
        bankName: "",
        accountNumber: "",
        accountTitle: ""
      });
    }
  }, [vendor, setValue, reset]);
  const onSubmit = async values => {
    setIsSaving(true);
    try {
      const phones = (values.phonesText || "")
        .split(/[\n,]+/)
        .map(phone => phone.trim())
        .filter(Boolean);
      const response = await fetch(vendor ? `/api/vendors/${vendor.id}` : "/api/vendors", {
        method: vendor ? "PUT" : "POST",
        headers: {
          "Content-Type": "application/json"
        },
        body: JSON.stringify({
          ...values,
          phones,
          mode: vendor ? vendor.mode : mode
        })
      });
      if (!response.ok) {
        throw Error(await getErrorMessageFromResponse(response, `Failed to ${vendor ? "update" : "create"} vendor`));
      }
      toast.success(`Vendor ${vendor ? "updated" : "created"} successfully`);
      reset();
      onOpenChange(false);
      router.refresh();
    } catch (error) {
      toast.error(getErrorMessage(error, `Failed to ${vendor ? "update" : "create"} vendor`));
    } finally {
      setIsSaving(false);
    }
  };
  const vendorMode = vendor?.mode || mode;
  const title = (
    <div className="flex items-center gap-2">
      {vendor ? "Edit Vendor" : "Add New Vendor"}
      <span
        className={cn("text-xs px-2 py-0.5 rounded-full font-medium border", getBusinessModeBadgeClassName(vendorMode))}
      >
        {vendorMode}
      </span>
    </div>
  );
  return (
    <Drawer
      open={open}
      onOpenChange={onOpenChange}
      title={title}
      description={vendor ? "Update vendor information" : "Create a new vendor"}
      maxWidth="md"
    >
      <form onSubmit={handleSubmit(onSubmit)} className="flex flex-col h-full">
        <div className="space-y-4 flex-1 overflow-y-auto pb-6 px-1">
          <div className="space-y-2">
            <Label>Person Name *</Label>
            <Input {...register("personName")} placeholder="Enter name" className="glass h-11" />
            {errors.personName && <p className="text-sm text-destructive">{errors.personName.message}</p>}
          </div>
          <div className="space-y-2">
            <Label>Company Name</Label>
            <Input {...register("companyName")} placeholder="Optional" className="glass h-11" />
          </div>
          <div className="space-y-2">
            <Label>Phone Number(s)</Label>
            <Input {...register("phonesText")} placeholder="03001234567, 03111234567" className="glass h-11" />
            <p className="text-xs text-muted-foreground">Separate multiple numbers with commas</p>
          </div>
          <div className="grid grid-cols-1 md:grid-cols-2 gap-4">
            <div className="space-y-2">
              <Label>CNIC</Label>
              <Input {...register("cnic")} placeholder="35202-1234567-1" className="glass h-11" />
            </div>
            <div className="space-y-2">
              <Label>NTN</Label>
              <Input {...register("ntn")} placeholder="Optional" className="glass h-11" />
            </div>
          </div>
          <div className="space-y-2">
            <Label>GST / STRN</Label>
            <Input {...register("gstStrn")} placeholder="Optional" className="glass h-11" />
          </div>
          <div className="grid grid-cols-1 md:grid-cols-2 gap-4">
            <div className="space-y-2">
              <Label>City</Label>
              <Input {...register("city")} placeholder="e.g., Lahore" className="glass h-11" />
            </div>
            <div className="space-y-2">
              <Label>Area</Label>
              <Input {...register("area")} placeholder="e.g., Model Town" className="glass h-11" />
            </div>
          </div>
          <div className="space-y-2">
            <Label>Address</Label>
            <Input {...register("address")} placeholder="Full address" className="glass h-11" />
          </div>
          <div className="space-y-2">
            <Label>Bank Name</Label>
            <Input {...register("bankName")} placeholder="Optional" className="glass h-11" />
          </div>
          <div className="grid grid-cols-1 md:grid-cols-2 gap-4">
            <div className="space-y-2">
              <Label>Account Number</Label>
              <Input {...register("accountNumber")} placeholder="Optional" className="glass h-11" />
            </div>
            <div className="space-y-2">
              <Label>Account Title</Label>
              <Input {...register("accountTitle")} placeholder="Optional" className="glass h-11" />
            </div>
          </div>
          <p className="text-xs text-muted-foreground">
            Dated opening balances are managed from the vendor list using the wallet action.
          </p>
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
            {vendor ? "Update" : "Create"}
            {" Vendor"}
          </Button>
        </div>
      </form>
    </Drawer>
  );
}
