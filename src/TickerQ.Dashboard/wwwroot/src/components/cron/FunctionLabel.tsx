import { useContext, useMemo, type ReactNode } from "react";
import { workerLogos } from "@/assets/worker-logos";
import { FunctionDirectory, functionOption, functionText } from "@/lib/function-presentation";
import { cn } from "@/lib/utils";
import { useAllFunctions } from "@/services/hooks";

export function FunctionDirectoryProvider({ children }: { children: ReactNode }) {
  const { data } = useAllFunctions();
  const directory = useMemo(() => new Map(data?.map(fn => [fn.functionName, fn])), [data]);
  return <FunctionDirectory.Provider value={directory}>{children}</FunctionDirectory.Provider>;
}

export function FunctionLabel({ name }: { name: string }) {
  const info = useContext(FunctionDirectory).get(name);
  const { label, badge, secondary } = functionOption(name, info);
  if (!secondary) return <>{label}</>;
  return <span className="inline-flex max-w-full flex-wrap items-center gap-x-1.5 gap-y-0.5 align-middle" title={functionText(name, info)}>
    <span className="min-w-0 break-all">{label}</span>
    <FunctionOrigin runtime={badge ?? "Worker"} worker={secondary} badge />
  </span>;
}

export function JobRowLabel({ name, id, idAction, chainWorkerFunctions }: {
  name: string; id: string; idAction?: ReactNode; chainWorkerFunctions?: readonly string[] | null;
}) {
  const info = useContext(FunctionDirectory).get(name);
  const { label, badge, secondary } = functionOption(name, info);
  return <span className="inline-flex min-w-0 max-w-60 flex-col items-start gap-0.5 align-middle">
    <span className="max-w-full truncate font-mono text-[11px] font-medium" title={label}>{label}</span>
    <span className="flex max-w-full items-center gap-1.5">
      <span className="shrink-0 font-mono text-[10px] tabular-nums text-muted-foreground/70" title={id}>{id.slice(0, 12)}</span>
      {idAction}
      {chainWorkerFunctions?.length
        ? <ChainWorkerOrigins functions={chainWorkerFunctions} />
        : secondary && <FunctionOrigin runtime={badge ?? "Worker"} worker={secondary} />}
    </span>
  </span>;
}

export function ChainWorkerOrigins({ functions }: { functions: readonly string[] }) {
  const directory = useContext(FunctionDirectory);
  const workersByRuntime = new Map<string, Set<string>>();
  for (const name of functions) {
    const { badge, secondary: worker } = functionOption(name, directory.get(name));
    if (!badge || !worker) continue;
    const workers = workersByRuntime.get(badge);
    if (workers) workers.add(worker);
    else workersByRuntime.set(badge, new Set([worker]));
  }
  return [...workersByRuntime].sort(([a], [b]) => a.localeCompare(b)).map(([runtime, workers]) => {
    const names = [...workers].sort().join(", ");
    if (workersByRuntime.size === 1 && workers.size === 1)
      return <FunctionOrigin key={runtime} runtime={runtime} worker={names} />;
    const logo = workerLogos.get(runtime);
    const label = `${runtime} · ${names}`;
    return logo
      ? <img key={runtime} src={logo} alt={label} title={label} className="size-3 shrink-0 object-contain" />
      : <span key={runtime} title={label} className="text-[10px] text-muted-foreground">{runtime}</span>;
  });
}

export function FunctionOrigin({ runtime, worker, badge }: { runtime: string; worker: string; badge?: boolean }) {
  const logo = workerLogos.get(runtime);
  return <span title={`${runtime} · ${worker}`} className={cn(
    "inline-flex min-w-0 max-w-full items-center gap-1 font-sans text-[10px] font-normal leading-tight text-muted-foreground",
    badge && "rounded border border-border bg-muted/50 px-1.5 py-0.5",
  )}>
    {logo
      ? <img src={logo} alt={runtime} className="size-3 shrink-0 object-contain" />
      : <><span className="shrink-0">{runtime}</span><span aria-hidden="true">·</span></>}
    <span className="truncate">{worker}</span>
  </span>;
}
