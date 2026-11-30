import { useState } from "react";
import { ChevronsUpDown, Server } from "lucide-react";
import { functionWorker } from "@/lib/function-node-filter";
import { workerLogos } from "@/assets/worker-logos";
import { workerRuntimes } from "@/lib/worker-runtimes";
import { Button } from "@/components/ui/button";
import { Command, CommandEmpty, CommandGroup, CommandInput, CommandItem, CommandList } from "@/components/ui/command";
import { Popover, PopoverContent, PopoverTrigger } from "@/components/ui/popover";
import { useCluster } from "@/services/hooks";
import type { FunctionInfoDto } from "@/services/api-types";

export function FunctionNodePicker({ value, onChange, functions }: {
  value: string | null; onChange: (value: string | null) => void; functions: FunctionInfoDto[];
}) {
  const [open, setOpen] = useState(false);
  const { data } = useCluster();
  const workers = new Map<string, string>();
  for (const fn of functions) {
    const name = functionWorker(fn);
    if (name) workers.set(name, fn.origin?.runtime ?? "");
  }
  for (const worker of data?.workers ?? []) workers.set(worker.name, worker.runtime ?? "nodejs");
  if (value && !workers.has(value)) workers.set(value, "");
  const choose = (node: string | null) => { onChange(node); setOpen(false); };
  const label = value === null ? "Any node" : value || "Scheduler";
  return <Popover open={open} onOpenChange={setOpen}>
    <PopoverTrigger asChild>
      <Button type="button" role="combobox" aria-expanded={open} aria-label={`Function node, ${label}`}
        variant="outline" className="h-8 w-full justify-between text-xs font-normal">
        <span className="truncate">{label}</span><ChevronsUpDown className="size-3.5 shrink-0" />
      </Button>
    </PopoverTrigger>
    <PopoverContent align="start" className="w-[var(--radix-popover-trigger-width)] p-0">
      <Command>
        <CommandInput placeholder="Search nodes…" aria-label="Search nodes" />
        <CommandList>
          <CommandEmpty>No matching nodes.</CommandEmpty>
          <CommandItem value="Any node" data-checked={value === null} onSelect={() => choose(null)}>Any node</CommandItem>
          <CommandItem value="Scheduler functions" data-checked={value === ""} onSelect={() => choose("")}>
            <Server />Scheduler
          </CommandItem>
          {workers.size > 0 && <CommandGroup heading="SDK workers">
            {[...workers].sort(([a], [b]) => a.localeCompare(b)).map(([name, runtime]) => {
              const runtimeLabel = workerRuntimes.get(runtime) ?? runtime;
              const logo = workerLogos.get(runtimeLabel);
              return <CommandItem key={name} value={`worker:${name}`} keywords={[name, runtime, runtimeLabel]} data-checked={value === name} onSelect={() => choose(name)}>
                {logo && <img src={logo} alt="" className="size-4 shrink-0" />}
                <span className="min-w-0 break-all">{name}</span>
                <span className="ml-auto shrink-0 text-xs text-muted-foreground">{runtimeLabel}</span>
              </CommandItem>;
            })}
          </CommandGroup>}
        </CommandList>
      </Command>
    </PopoverContent>
  </Popover>;
}
