import type { Control, FieldPath, FieldValues } from "react-hook-form";
import { FunctionPicker } from "@/components/cron/FunctionPicker";
import { FormControl, FormField, FormItem, FormMessage } from "@/components/ui/form";
import type { FunctionInfoDto } from "@/services/api-types";
import { COMPACT_FIELD_LABEL_CLASS, FieldLabel } from "./field-label";
import { FieldInfo } from "./field-info";
import { TextField } from "./text-field";

export function FunctionField<T extends FieldValues>({ control, name, functions, info }: {
  control: Control<T>;
  name: FieldPath<T>;
  functions: readonly FunctionInfoDto[];
  info: string;
}) {
  if (!functions.length) {
    return <TextField control={control} name={name} label="Function" required info={info}
      labelClassName={COMPACT_FIELD_LABEL_CLASS} placeholder="MyFunctionName" />;
  }
  return <FormField control={control} name={name} render={({ field }) => (
    <FormItem className="min-w-0">
      <FieldLabel label="Function" required className={COMPACT_FIELD_LABEL_CLASS} labelEnd={<FieldInfo>{info}</FieldInfo>} />
      <FormControl>
        <FunctionPicker {...field} value={field.value ?? ""} functions={functions} aria-required />
      </FormControl>
      <FormMessage />
    </FormItem>
  )} />;
}
