import { Link } from "react-router-dom";
import { useId, useState, type ReactNode } from "react";
import { ArrowUpRight, ChevronDown, RefreshCw, Server } from "lucide-react";
import { workerRuntimes } from "@/lib/worker-runtimes";
import { workerLogos } from "@/assets/worker-logos";
import { DataCard, PageHeader } from "@/components/cron/PageHeader";
import { QueryErrorNotice } from "@/components/cron/QueryErrorNotice";
import { Button } from "@/components/ui/button";
import { Badge } from "@/components/ui/badge";
import { formatAbsolute, formatTooltip, relativeTime } from "@/lib/cron/format";
import { formatApplicationNamespace, formatFriendlyVersion, getRuntimeConfig } from "@/lib/runtime-config";
import { useTimezone } from "@/lib/timezone";
import { cn } from "@/lib/utils";
import { useCluster, useWorkerFunctions } from "@/services/hooks";
import type { NodeHealthStatus, WorkerNodeDto } from "@/services/api-types";

const PAGE_SIZE = 8;
const columns = "@min-[46rem]:grid-cols-[minmax(10rem,2fr)_minmax(8rem,1.25fr)_4.5rem_4rem_4.5rem_minmax(7rem,1fr)_1rem]";
const rank: Record<NodeHealthStatus, number> = { Healthy: 0, Degraded: 1, Down: 2 };
const tones = {
  healthy: "bg-status-healthy/10 text-status-healthy",
  warning: "bg-status-warning/10 text-status-warning",
  offline: "bg-muted text-muted-foreground",
};

function dashboardLink(value: string | null) {
  if (!value) return null;
  try {
    const url = new URL(value);
    return ["http:", "https:"].includes(url.protocol) ? url.href : null;
  } catch { return null; }
}

function ClusterRow({ name, runtime, health, stopped, running, queued, functions, heartbeat, children }: {
  name: string; runtime: string; health: NodeHealthStatus; stopped?: boolean;
  running: string; queued: number | null; functions: number; heartbeat: string | null; children: ReactNode;
}) {
  const [open, setOpen] = useState(false);
  const detailsId = useId();
  const { timezone } = useTimezone();
  const [label, tone] = health === "Down" ? ["Offline", tones.offline]
    : health === "Degraded" ? ["Heartbeat delayed", tones.warning]
    : stopped ? ["Stopped", tones.warning] : ["Online", tones.healthy];
  return <li className="min-w-0">
    <button type="button" aria-expanded={open} aria-controls={open ? detailsId : undefined}
      aria-label={`${name}, ${label}, ${open ? "hide" : "show"} details`}
      className={cn("grid w-full grid-cols-[minmax(0,1fr)_auto_1rem] items-center gap-x-2 gap-y-2 px-4 py-3 text-left text-sm hover:bg-muted/40 focus-visible:outline-primary", columns)}
      onClick={() => setOpen(previous => !previous)}>
      <span className="min-w-0">
        <span className="block truncate font-medium" title={name}>{name}</span>
        <span className="block truncate text-xs text-muted-foreground">{runtime}</span>
      </span>
      <span className={cn("inline-flex w-fit items-center gap-1.5 rounded px-2 py-1 text-[11px] font-medium", tone)}>
        <span className="size-1.5 shrink-0 rounded-full bg-current" />{label}
      </span>
      <span className="hidden tabular-nums @min-[46rem]:block">{running}</span>
      <span className="hidden tabular-nums @min-[46rem]:block">{queued?.toLocaleString() ?? "—"}</span>
      <span className="hidden tabular-nums @min-[46rem]:block">{functions.toLocaleString()}</span>
      <span className="hidden text-xs text-muted-foreground @min-[46rem]:block" title={formatTooltip(heartbeat, timezone)}>{relativeTime(heartbeat)}</span>
      <ChevronDown aria-hidden="true" className={cn("size-4 text-muted-foreground transition-transform", open && "rotate-180")} />
      <span className="col-span-full flex flex-wrap gap-x-4 gap-y-1 text-xs text-muted-foreground @min-[46rem]:hidden">
        <span>{running} running</span><span>{queued?.toLocaleString() ?? "—"} queued</span><span>{functions} functions</span>
      </span>
    </button>
    {open && <div id={detailsId} className="space-y-4 border-t border-border/60 bg-muted/20 px-4 py-4">
      {children}
      <p className="text-xs text-muted-foreground @min-[46rem]:hidden">Last heartbeat · {heartbeat ? formatAbsolute(heartbeat, timezone) : "Pending"}</p>
    </div>}
  </li>;
}

function NodeGroup<T>({ title, icon, items, render, empty, total = items.length, footer }: {
  title: string; icon: ReactNode; items: T[]; render: (item: T) => ReactNode; empty: string; total?: number; footer?: ReactNode;
}) {
  const [page, setPage] = useState(0);
  const pages = Math.max(1, Math.ceil(items.length / PAGE_SIZE));
  const current = Math.min(page, pages - 1);
  return <section aria-label={title} className="@container"><DataCard>
    <div className="flex items-center gap-2 border-b border-border px-4 py-3">
      <span className="text-primary">{icon}</span>
      <h2 className="text-sm font-semibold">{title}</h2>
      <span className="text-xs tabular-nums text-muted-foreground">{total}</span>
    </div>
    {items.length ? <>
      <div aria-hidden="true" className={cn("hidden items-center gap-x-2 border-b border-border bg-muted/20 px-4 py-2 text-xs text-muted-foreground @min-[46rem]:grid", columns)}>
        {["Name", "Status", "Running", "Queued", "Functions", "Last heartbeat"].map(label => <span key={label}>{label}</span>)}
      </div>
      <ul className="divide-y divide-border">{items.slice(current * PAGE_SIZE, (current + 1) * PAGE_SIZE).map(render)}</ul>
    </> : <p className="px-4 py-5 text-sm text-muted-foreground">{empty}</p>}
    {footer}
    {pages > 1 && <div className="flex items-center justify-end gap-3 border-t border-border px-4 py-2">
      <Button variant="outline" size="sm" disabled={!current} onClick={() => setPage(current - 1)}>Previous</Button>
      <span className="text-xs text-muted-foreground">{current + 1} / {pages}</span>
      <Button variant="outline" size="sm" disabled={current === pages - 1} onClick={() => setPage(current + 1)}>Next</Button>
    </div>}
  </DataCard></section>;
}

function Meta({ label, value }: { label: string; value: ReactNode }) {
  return <div className="min-w-0"><dt className="text-muted-foreground">{label}</dt><dd className="mt-1 break-all">{value}</dd></div>;
}

function WorkerDetails({ worker }: { worker: WorkerNodeDto }) {
  const functions = useWorkerFunctions(worker.name, worker.instanceId);
  const { timezone } = useTimezone();
  return <>
    <dl className="grid gap-3 text-xs sm:grid-cols-2">
      <Meta label="Instance" value={worker.instanceId} />
      <Meta label="Connected at" value={formatAbsolute(worker.connectedAt, timezone)} />
    </dl>
    <nav aria-label={`Jobs on ${worker.name}`} className="flex flex-wrap gap-2">
      {[["time-tickers", "Time Tickers"], ["cron-tickers", "Cron Tickers"], ["executions", "Executions"]].map(([path, label]) =>
        <Button key={path} asChild variant="outline" size="sm">
          <Link to={`/${path}?worker=${encodeURIComponent(worker.name)}`}>{label}</Link>
        </Button>)}
    </nav>
    <div><h3 className="mb-2 text-xs font-medium">Registered functions</h3>
      {functions.isError && <QueryErrorNotice message="Could not load the worker’s functions." onRetry={() => void functions.refetch()} />}
      {functions.isPending && <p className="text-xs text-muted-foreground">Loading functions…</p>}
      {functions.data && (functions.data.length ? <ul className="flex max-h-48 flex-wrap gap-1.5 overflow-y-auto">
        {functions.data.map(name => <li key={name} className="max-w-full break-all rounded border border-border bg-card px-2 py-1 font-mono text-xs">{name}</li>)}
      </ul> : <p className="text-xs text-muted-foreground">No functions registered.</p>)}
    </div>
  </>;
}

export default function NodesPage() {
  const query = useCluster();
  const [showOffline, setShowOffline] = useState(false);
  const { timezone } = useTimezone();
  const schedulers = [...(query.data?.schedulers ?? [])].sort((a, b) => rank[a.healthStatus] - rank[b.healthStatus]
    || Number(b.isRunning) - Number(a.isRunning) || (a.nodeName || a.nodeIdentifier).localeCompare(b.nodeName || b.nodeIdentifier));
  const reporting = schedulers.filter(node => node.healthStatus !== "Down");
  const offlineCount = schedulers.length - reporting.length;
  const canFoldOffline = offlineCount > 0 && reporting.length > 0;
  const workers = [...(query.data?.workers ?? [])].sort((a, b) => rank[a.healthStatus] - rank[b.healthStatus] || a.name.localeCompare(b.name));
  const namespace = formatApplicationNamespace(getRuntimeConfig().applicationNamespace);
  return <div className="mx-auto max-w-7xl space-y-5">
    <PageHeader title="Cluster nodes" count={query.data ? schedulers.length + workers.length : undefined}>
      <Badge variant="outline" className="h-8 max-w-full gap-2 rounded-md font-normal">
        <span className="text-muted-foreground">Namespace</span><span className="max-w-48 truncate font-mono" title={namespace}>{namespace}</span>
      </Badge>
      <Button variant="outline" size="sm" onClick={() => void query.refetch()} disabled={query.isFetching}>
        <RefreshCw aria-hidden="true" className={cn("size-3.5", query.isFetching && "animate-spin")} /> Refresh
      </Button>
    </PageHeader>
    {query.isError && <QueryErrorNotice message="Could not refresh cluster nodes." onRetry={() => void query.refetch()} />}
    {query.isPending && <DataCard className="p-5 text-sm text-muted-foreground"><span role="status">Loading cluster nodes…</span></DataCard>}
    {query.data && <>
      <NodeGroup title="TickerQ schedulers" icon={<Server className="size-4" />} total={schedulers.length}
        items={canFoldOffline && !showOffline ? reporting : schedulers}
        footer={canFoldOffline && <button type="button" aria-expanded={showOffline} onClick={() => setShowOffline(value => !value)}
          className="flex w-full items-center gap-2 border-t border-border px-4 py-2.5 text-left text-xs text-muted-foreground hover:text-foreground">
          <ChevronDown aria-hidden="true" className={cn("size-3.5", showOffline && "rotate-180")} />
          {showOffline ? "Hide" : "Show"} {offlineCount} offline scheduler{offlineCount === 1 ? "" : "s"}
        </button>}
        empty="No scheduler has reported a heartbeat." render={node => {
        const url = dashboardLink(node.dashboardUrl);
        return <ClusterRow key={node.nodeKey} name={node.nodeName || node.nodeIdentifier} runtime={["TickerQ", formatFriendlyVersion(node.version)].filter(Boolean).join(" ")}
          health={node.healthStatus} stopped={!node.isRunning} running={node.healthStatus === "Healthy" ? `${node.activeJobs} / ${node.maxConcurrency}` : "—"}
          queued={node.healthStatus === "Healthy" ? node.queuedJobs : null} functions={node.functionCount} heartbeat={node.lastHeartbeat}>
          <dl className="grid grid-cols-2 gap-3 text-xs sm:grid-cols-3">
            <Meta label="Node identifier" value={node.nodeIdentifier} /><Meta label="Instance" value={node.nodeKey} />
            <Meta label="Started" value={formatAbsolute(node.startedAt, timezone)} />
            <Meta label="Function waits" value={node.waitingForFunction} /><Meta label="Retry delays" value={node.retryingJobs} />
          </dl>
          {url && <Button asChild variant="outline" size="sm"><a href={url} target="_blank" rel="noreferrer">Open dashboard <ArrowUpRight className="size-3" /></a></Button>}
        </ClusterRow>;
      }} />
      {[...workerRuntimes].map(([runtime, label]) => {
        const members = workers.filter(worker => (worker.runtime ?? "nodejs") === runtime);
        if (!members.length && (runtime !== "nodejs" || workers.length > 0)) return null;
        return <NodeGroup key={runtime} title={label + " workers"}
          icon={<img src={workerLogos.get(label)} alt="" className="h-5 w-auto" />}
          items={members} empty="No SDK workers have registered with this host." render={worker =>
            <ClusterRow key={worker.name} name={worker.name} runtime={[label, worker.runtimeVersion, "· gRPC"].filter(Boolean).join(" ")}
              health={worker.healthStatus} running={worker.activeJobs?.toLocaleString() ?? "—"} queued={worker.queuedJobs}
              functions={worker.functionCount} heartbeat={worker.lastHeartbeat}><WorkerDetails worker={worker} /></ClusterRow>
          } />;
      })}
    </>}
  </div>;
}
