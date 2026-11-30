import { FunctionOrigin } from "@/components/cron/FunctionLabel";
import { functionOption, functionText, groupFunctions, splitFunctionName } from "@/lib/function-presentation";
import { useId, useMemo, useState, type ComponentProps } from "react";
import { ChevronsUpDown } from "lucide-react";
import { Button } from "@/components/ui/button";
import {
  Command,
  CommandGroup,
  CommandInput,
  CommandItem,
  CommandList,
} from "@/components/ui/command";
import {
  Popover,
  PopoverContent,
  PopoverTrigger,
} from "@/components/ui/popover";
import type { FunctionInfoDto } from "@/services/api-types";
import { cn } from "@/lib/utils";

export function FunctionPicker({
  value,
  onChange,
  functions,
  loading,
  onRetry,
  allowCustom = false,
  emptyOptionLabel,
  className,
  ...triggerProps
}: {
  value: string;
  onChange: (value: string) => void;
  functions: readonly FunctionInfoDto[];
  loading?: boolean;
  onRetry?: () => void;
  allowCustom?: boolean;
  emptyOptionLabel?: string;
} & Omit<ComponentProps<"button">, "value" | "onChange">) {
  const [open, setOpen] = useState(false);
  const [search, setSearch] = useState("");
  const listId = useId();
  const emptyOptionId = `all-functions-${listId}`;
  const selected = functions.find(fn => fn.functionName === value);
  const { label, secondary: worker, badge } = functionOption(value, selected);
  const { shortName, namespace } = splitFunctionName(label);
  const groups = useMemo(() => groupFunctions(functions, search), [functions, search]);
  const query = search.trim();
  const canUseName = allowCustom && query.length > 0 &&
    !functions.some(fn => fn.functionName.toLowerCase() === query.toLowerCase());

  function select(name: string) {
    onChange(name);
    setOpen(false);
  }

  return (
    <Popover
      open={open}
      onOpenChange={(next) => {
        setOpen(next);
        if (next) setSearch("");
      }}
    >
      <PopoverTrigger asChild>
        <Button
          {...triggerProps}
          type="button"
          variant="outline"
          role="combobox"
          aria-label={value ? `Function, ${functionText(value, selected)}` : "Function"}
          aria-expanded={open}
          aria-haspopup="dialog"
          aria-controls={open ? listId : undefined}
          className={cn("h-auto min-h-9 w-full min-w-0 justify-between px-3 py-1 text-left text-xs font-normal", className)}
          title={functionText(value, selected) || undefined}
          onKeyDown={event => {
            if (event.key === "ArrowDown" || event.key === "ArrowUp") {
              event.preventDefault();
              setSearch("");
              setOpen(true);
            }
          }}
        >
          <span className="flex min-w-0 flex-col">
            <span className={cn("truncate", !value && "text-muted-foreground")}>{shortName || emptyOptionLabel || "Select a function"}</span>
            {(namespace || worker || badge) && <span className="flex min-w-0 items-center gap-1.5 text-[10px] text-muted-foreground">
              {namespace && <span className="truncate">{namespace}</span>}
              {worker && badge ? <FunctionOrigin runtime={badge} worker={worker} /> : badge}
            </span>}
          </span>
          <ChevronsUpDown className="size-3.5 shrink-0 text-muted-foreground" />
        </Button>
      </PopoverTrigger>
      <PopoverContent
        id={listId}
        aria-label="Choose a function"
        align="start"
        side="bottom"
        sideOffset={4}
        collisionPadding={12}
        className="w-[max(16rem,var(--radix-popover-trigger-width))] max-w-(--radix-popover-content-available-width) p-0"
        onEscapeKeyDown={(event) => event.stopPropagation()}
      >
        <Command shouldFilter={false} defaultValue={value || (emptyOptionLabel ? emptyOptionId : undefined)} loop>
          <CommandInput
            aria-label="Search functions"
            placeholder="Search functions or workers…"
            value={search}
            onValueChange={setSearch}
            maxLength={allowCustom ? 256 : undefined}
            className="text-xs"
          />
          <CommandList className="max-h-[min(16rem,calc(var(--radix-popover-content-available-height)-3rem))]">
            {emptyOptionLabel && !query && (
              <CommandItem
                value={emptyOptionId}
                data-checked={!value}
                onSelect={() => select("")}
                className="cursor-pointer text-xs"
              >
                {emptyOptionLabel}
              </CommandItem>
            )}
            {loading && (
              <p role="status" className="p-3 text-xs text-muted-foreground">
                Loading functions…
              </p>
            )}
            {onRetry && (
              <div
                role="status"
                className="space-y-2 p-3 text-xs text-muted-foreground"
              >
                <p>Could not load functions. Retry or enter the exact name.</p>
                <Button
                  type="button"
                  size="sm"
                  variant="outline"
                  onClick={onRetry}
                >
                  Retry
                </Button>
              </div>
            )}
            {groups.map(group => (
              <CommandGroup key={group.key} value={group.key} heading={group.worker && group.runtime
                ? <span className="flex items-center gap-2">{group.heading}<FunctionOrigin worker={group.worker} runtime={group.runtime} /></span>
                : group.heading}>
                {group.items.map(item => (
                  <CommandItem
                    key={item.key}
                    value={item.key}
                    data-checked={item.key === value}
                    title={item.key}
                    onSelect={() => select(item.key)}
                    className="cursor-pointer text-xs"
                  >
                    <span className="min-w-0 whitespace-normal wrap-anywhere">
                      <span className="block">{item.shortName}</span>
                      {item.namespace && <span className="block text-[10px] text-muted-foreground">{item.namespace}</span>}
                    </span>
                  </CommandItem>
                ))}
              </CommandGroup>
            ))}
            {!loading && !onRetry && groups.length === 0 && (
              <p role="status" className="p-3 text-xs text-muted-foreground">
                {query ? "No registered functions match." : "No registered functions."}
              </p>
            )}
            {canUseName && (
              <CommandGroup heading="Exact function name">
                <CommandItem
                  value={query}
                  onSelect={() => select(query)}
                  className="cursor-pointer text-xs"
                >
                  <span className="min-w-0 break-all">Use “{query}”</span>
                </CommandItem>
              </CommandGroup>
            )}
          </CommandList>
        </Command>
      </PopoverContent>
    </Popover>
  );
}
