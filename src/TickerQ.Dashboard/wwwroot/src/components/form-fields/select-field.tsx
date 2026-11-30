import { FunctionOrigin } from "@/components/cron/FunctionLabel";
import type { ReactNode } from "react";
import type { Control, FieldPath, FieldValues } from "react-hook-form";
import {
  FormControl,
  FormField,
  FormItem,
  FormMessage,
} from "@/components/ui/form";
import {
  Select,
  SelectContent,
  SelectItem,
  SelectTrigger,
  SelectValue,
} from "@/components/ui/select";
import { cn } from "@/lib/utils";
import { FieldLabel } from "./field-label";
import { FieldInfo } from "./field-info";

export type SelectOption = {
  value: string;
  label: string;
  secondary?: string;
  /** Small pill after the label, e.g. "Script" for a dashboard-authored function. */
  badge?: string;
};

export type SelectFieldProps<T extends FieldValues> = {
  control: Control<T>;
  name: FieldPath<T>;
  label: string;
  required?: boolean;
  placeholder?: string;
  options: readonly SelectOption[];
  triggerClassName?: string;
  disabled?: boolean;
  info?: ReactNode;
  labelClassName?: string;
};

export function SelectField<T extends FieldValues>({
  control,
  name,
  label,
  required,
  placeholder,
  options,
  triggerClassName,
  disabled,
  info,
  labelClassName,
}: SelectFieldProps<T>) {
  return (
    <FormField
      control={control}
      name={name}
      render={({ field }) => (
        <FormItem>
          <FieldLabel
            label={label}
            required={required}
            className={labelClassName}
            labelEnd={info ? <FieldInfo>{info}</FieldInfo> : undefined}
          />
          <Select
            onValueChange={field.onChange}
            value={field.value ? String(field.value) : undefined}
            disabled={disabled ?? field.disabled}
          >
            <FormControl>
              {/* w-full so the form field spans its column like the Hub
                  (shadcn's default SelectTrigger is w-fit). */}
              <SelectTrigger className={cn("w-full", triggerClassName)}>
                <SelectValue placeholder={placeholder} />
              </SelectTrigger>
            </FormControl>
            <SelectContent>
              {options.map((opt) => (
                <SelectItem key={opt.value} value={opt.value} textValue={[opt.label, opt.secondary].filter(Boolean).join(" ")}>
                  <span>{opt.label}</span>
                  {opt.badge && opt.secondary ? (
                    <FunctionOrigin runtime={opt.badge} worker={opt.secondary} badge />
                  ) : opt.badge && (
                    <span className="ml-1.5 rounded-sm border border-primary/30 bg-primary/10 px-1 text-[9px] font-medium uppercase tracking-wide text-primary">
                      {opt.badge}
                    </span>
                  )}
                  {opt.secondary && !opt.badge && (
                    <span className="ml-1.5 text-muted-foreground/50">
                      · {opt.secondary}
                    </span>
                  )}
                </SelectItem>
              ))}
            </SelectContent>
          </Select>
          <FormMessage />
        </FormItem>
      )}
    />
  );
}
