import { WorkerRunHistory } from "@/components/cron/WorkerRunHistory";
import { useFunctionText } from "@/lib/function-presentation";
import { ChainWorkerOrigins, FunctionLabel } from "@/components/cron/FunctionLabel";
import { ExecutionStatus } from "@/components/cron/ExecutionStatus";
import { SeededCronBadge } from "@/components/cron/SeededCronBadge";
import { useEffect, useMemo, useState, type ReactNode } from "react";
import { Link, useNavigate, useParams, useSearchParams } from "react-router-dom";
import type { ColumnDef } from "@tanstack/react-table";
import { ArrowLeft, GitBranch, LayoutTemplate, Loader2, Pencil, Play, RotateCcw, Sparkles, Trash2, X } from "lucide-react";
import { toast } from "sonner";

import { DataTable } from "@/components/cron/DataTable";
import { ChainTypeBadge, StatusBadge, PriorityBadge } from "@/components/cron/StatusBadges";
import { ExecutionVolumeChart } from "@/components/cron/ExecutionVolumeChart";
import {
  bucketsToVolume,
  emptyVolumeData,
} from "@/lib/cron/execution-volume";
import { CronExpressionPreview } from "@/components/cron/CronExpressionPreview";
import { EditCronTickerDialog } from "@/components/cron/EditCronTickerDialog";
import { parseIntervalsList } from "@/lib/cron/status-config";
import { encodeRequestPayload } from "@/lib/request-payload";
import { canViewOccurrenceChain } from "@/lib/cron/cron-chain";
import { isChainActive } from "@/lib/cron/chain-summary";
import { findDuplicateTemplateName } from "@/lib/cron/saved-definitions";
import { JobRequestDialog } from "@/components/cron/JobRequestDialog";
import type { JobRequestTarget } from "@/services/dashboard-api";
import { ConfirmDialog } from "@/components/cron/ConfirmDialog";
import { SaveDefinitionDialog } from "@/components/cron/SaveDefinitionDialog";
import { CancelTickerButton } from "@/components/cron/CancelTickerButton";
import { ResizableSidePanel } from "@/components/cron/ResizableSidePanel";
import { PayloadPreview, ResultPreview } from "@/components/cron/PayloadPreview";
import { LogsPanel } from "@/components/cron/LogsPanel";
import { ChainLogsPanel } from "@/components/cron/ChainLogsPanel";
import { LockHolderValue } from "@/components/cron/LockHolderValue";
import { Button } from "@/components/ui/button";
import { Checkbox } from "@/components/ui/checkbox";
import {
  useChainTickers,
  useCronOccurrence,
  useCronOccurrences,
  useCronTicker,
  useCronTickerGraphById,
  useDeleteCronOccurrence,
  useRerunCronOccurrence,
  useRunCronTicker,
  useUpdateCronTicker,
  useSaveExistingTickerAsTemplate,
  useDefinitions,
} from "@/services/hooks";
import { useRowHighlight } from "@/lib/cron/useRowHighlight";
import { joinCronGroup, leaveCronGroup } from "@/services/ticker-hub";
import { formatDuration, relativeTime } from "@/lib/cron/format";
import { TimeCell } from "@/components/cron/TimeCell";
import { QueryErrorNotice } from "@/components/cron/QueryErrorNotice";
import { investigationExecutionId } from "@/lib/assistant-investigation";
import { isAssistantEnabled, isReadOnly } from "@/lib/runtime-config";
import type { CronOccurrenceFlatDto, CronTickerFlatDto } from "@/services/api-types";

const PAGE_SIZE = 25;

export default function CronTickerDetailPage() {
  const { id = "" } = useParams<{ id: string }>();
  return <CronTickerDetail key={id} id={id} />;
}

function CronTickerDetail({ id }: { id: string }) {
  const display = useFunctionText();
  const navigate = useNavigate();
  const [searchParams, setSearchParams] = useSearchParams();
  const occurrenceId = searchParams.get("occurrence");

  const [occPage, setOccPage] = useState(1);
  const [selected, setSelected] = useState<Set<string>>(new Set());
  const [deletingIds, setDeletingIds] = useState<Set<string>>(new Set());
  const [editingCron, setEditingCron] = useState<CronTickerFlatDto | null>(null);
  const [runConfirm, setRunConfirm] = useState(false);
  const [removeChainConfirm, setRemoveChainConfirm] = useState(false);
  const [bulkConfirm, setBulkConfirm] = useState(false);
  const [pendingDelete, setPendingDelete] = useState<CronOccurrenceFlatDto | null>(null);
  const [saveTemplateOpen, setSaveTemplateOpen] = useState(false);
  const [rerunOccurrence, setRerunOccurrence] = useState<CronOccurrenceFlatDto | null>(null);

  const readOnly = isReadOnly();
  const cronQuery = useCronTicker(id);
  const cron = cronQuery.data;
  const occFilter = useMemo(
    () => ({ pageNumber: occPage, pageSize: PAGE_SIZE, sortBy: "createdAt", sortDescending: true }),
    [occPage]
  );
  const occQuery = useCronOccurrences(id, occFilter);
  const activeOccQuery = useCronOccurrence(occurrenceId);
  const currentOcc = activeOccQuery.data ?? occQuery.data?.items.find(o => o.id === occurrenceId);
  const wrongCron = currentOcc != null && currentOcc.cronTickerId !== id;
  const activeOcc = occurrenceId && currentOcc?.id === occurrenceId && !wrongCron ? currentOcc : null;
  const activeOccurrenceIsRunning = !!activeOcc &&
    (["Idle", "Queued", "InProgress"].includes(activeOcc.status) ||
      isChainActive(activeOcc.chainSummary));
  // Share the live snapshot already used by the occurrence's chain log panel.
  const activeChainQuery = useChainTickers(activeOcc?.chainRootId ?? null);
  const activeRoot = activeChainQuery.data?.find(job => job.id === activeOcc?.chainRootId);
  const activeChainLockHolder = activeChainQuery.data ? activeRoot?.lockHolder : activeOcc?.chainLockHolder;
  const activeInvestigationId = activeOcc
    ? activeOcc.chainRootId
      ? investigationExecutionId(activeChainQuery.data ?? [])
        ?? investigationExecutionId([activeOcc])
      : investigationExecutionId([activeOcc])
    : null;
  const canInvestigateActiveOccurrence = activeInvestigationId !== null && isAssistantEnabled();
  const { data: graph } = useCronTickerGraphById(id, 7, 0);

  const runMutation = useRunCronTicker();
  const updateCronMutation = useUpdateCronTicker();
  const deleteOccMutation = useDeleteCronOccurrence();
  const rerunOccMutation = useRerunCronOccurrence();
  const saveTemplateMutation = useSaveExistingTickerAsTemplate();
  const templateDefinitions = useDefinitions("Template", "CronTicker");

  const occItems = occQuery.data?.items ?? [];
  function setActiveOcc(occurrence: CronOccurrenceFlatDto | null) {
    setSearchParams(previous => {
      const next = new URLSearchParams(previous);
      if (occurrence) next.set("occurrence", occurrence.id);
      else next.delete("occurrence");
      return next;
    });
  }
  const occHighlight = useRowHighlight(
    occQuery.data?.items,
    (o) => o.id,
    (o) => o.createdAt,
    id
  );
  const volumeData = useMemo(
    () => (graph ? bucketsToVolume(graph) : emptyVolumeData()),
    [graph]
  );

  // Subscribe to this cron's occurrence broadcasts (server fires to a Group
  // keyed by cronTickerId). Live row arrivals + status changes flow through
  // the central invalidation in ticker-hub.ts.
  useEffect(() => {
    if (!id) return;
    joinCronGroup(id);
    return () => {
      leaveCronGroup(id);
    };
  }, [id]);

  // Redirect if the cron no longer exists.
  useEffect(() => {
    if (!cronQuery.isLoading && cronQuery.isFetched && !cron) {
      navigate("/cron-tickers");
    }
  }, [cronQuery.isLoading, cronQuery.isFetched, cron, navigate]);

  function toggleOne(occId: string) {
    setSelected((prev) => {
      const next = new Set(prev);
      if (next.has(occId)) next.delete(occId);
      else next.add(occId);
      return next;
    });
  }
  function toggleAll() {
    setSelected((prev) =>
      prev.size === occItems.length ? new Set() : new Set(occItems.map((o) => o.id))
    );
  }

  async function handleRun() {
    try {
      await runMutation.mutateAsync(id);
      setOccPage(1);
      setSelected(new Set());
      toast.success("Cron queued for immediate run");
      setRunConfirm(false);
    } catch (err) {
      toast.error("Failed to run", { description: errMsg(err) });
    }
  }

  async function handleRerunOccurrence(target: JobRequestTarget) {
    if (!rerunOccurrence) return;
    try {
      await rerunOccMutation.mutateAsync(target);
      toast.success(
        rerunOccurrence.chainRootId ? "Occurrence chain re-run started" : "Occurrence re-run started",
        { description: "The existing occurrence ID is being reused." }
      );
      setRerunOccurrence(null);
    } catch (err) {
      toast.error("Failed to re-run occurrence", { description: errMsg(err) });
    }
  }


  async function handleDeleteOne() {
    if (!pendingDelete || readOnly || deleteOccMutation.isPending) return;
    const occId = pendingDelete.id;
    setDeletingIds((prev) => new Set(prev).add(occId));
    try {
      await deleteOccMutation.mutateAsync(occId);
      toast.success("Occurrence deleted");
      setPendingDelete(null);
      setSelected((prev) => {
        const next = new Set(prev);
        next.delete(occId);
        return next;
      });
      if (activeOcc?.id === occId) setActiveOcc(null);
    } catch (err) {
      toast.error("Failed to delete", { description: errMsg(err) });
    } finally {
      setDeletingIds((prev) => {
        const next = new Set(prev);
        next.delete(occId);
        return next;
      });
    }
  }

  async function handleBulkDelete() {
    if (readOnly || deleteOccMutation.isPending) return;
    const ids = Array.from(selected);
    if (ids.length === 0) return;
    setDeletingIds((prev) => new Set([...prev, ...ids]));
    try {
      await Promise.all(ids.map((occId) => deleteOccMutation.mutateAsync(occId)));
      toast.success(ids.length === 1 ? "Occurrence deleted" : `${ids.length} occurrences deleted`);
      setSelected(new Set());
      setBulkConfirm(false);
      if (activeOcc && ids.includes(activeOcc.id)) setActiveOcc(null);
    } catch (err) {
      toast.error("Failed to delete", { description: errMsg(err) });
    } finally {
      setDeletingIds((prev) => {
        const next = new Set(prev);
        for (const occId of ids) next.delete(occId);
        return next;
      });
    }
  }


  const allSelected = occItems.length > 0 && selected.size === occItems.length;

  const columns = useMemo<ColumnDef<CronOccurrenceFlatDto>[]>(
    () => [
      // Selection only feeds bulk delete — hidden in read-only mode.
      ...(!readOnly
        ? [
            {
              id: "select",
              header: () => (
                <Checkbox
                  checked={allSelected}
                  onCheckedChange={toggleAll}
                  onClick={(e) => e.stopPropagation()}
                  className="h-3.5 w-3.5"
                />
              ),
              cell: ({ row }: { row: { original: CronOccurrenceFlatDto } }) => (
                <Checkbox
                  checked={selected.has(row.original.id)}
                  onCheckedChange={() => toggleOne(row.original.id)}
                  onClick={(e) => e.stopPropagation()}
                  className="h-3.5 w-3.5"
                />
              ),
            } satisfies ColumnDef<CronOccurrenceFlatDto>,
          ]
        : []),
      {
        id: "type",
        header: "Type",
        cell: ({ row }) => <span className="inline-flex items-center gap-1.5">
          <ChainTypeBadge
            isChain={canViewOccurrenceChain(cron, row.original)}
            onClick={canViewOccurrenceChain(cron, row.original)
              ? () => navigate(`/cron-tickers/${id}/occurrences/${row.original.id}/flowchart`)
              : undefined}
          />
          {!!row.original.chainWorkerFunctions?.length && <ChainWorkerOrigins functions={row.original.chainWorkerFunctions} />}
        </span>,
      },
      {
        accessorKey: "status",
        header: "Status",
        cell: ({ row }) => (
          <ExecutionStatus status={row.original.status} summary={row.original.chainSummary}
            isChain={!!row.original.chainRootId}
            progressPercent={row.original.progressPercent}
            progressMessage={row.original.progressMessage}
            displayIdleAsWaiting />
        ),
      },
      {
        accessorKey: "scheduledFor",
        header: "Scheduled For",
        cell: ({ row }) => <TimeCell value={row.original.scheduledFor} />,
      },
      {
        accessorKey: "executedAt",
        header: "Executed At",
        cell: ({ row }) => <TimeCell value={row.original.executedAt} />,
      },
      {
        accessorKey: "elapsedTime",
        header: "Duration",
        cell: ({ row }) => (
          <span className="tabular-nums text-[11px]">
            {row.original.executedAt ? formatDuration(row.original.elapsedTime) : "—"}
          </span>
        ),
      },
      {
        accessorKey: "retryCount",
        header: "Retries",
        cell: ({ row }) => (
          <span className="tabular-nums text-[11px] text-muted-foreground">
            {row.original.retryCount}
          </span>
        ),
      },
      {
        id: "lockHolder",
        header: "Lock Holder",
        cell: ({ row }) => (
          <span className="text-[11px] font-mono text-muted-foreground">
            <LockHolderValue value={row.original.lockHolder ?? row.original.chainLockHolder}
              inheritedFrom={!row.original.lockHolder && row.original.chainLockHolder ? "chain root" : undefined} />
          </span>
        ),
      },
      {
        accessorKey: "createdAt",
        header: "Created",
        cell: ({ row }) => <TimeCell value={row.original.createdAt} muted />,
      },
    ],
    // eslint-disable-next-line react-hooks/exhaustive-deps
    [selected, occItems, allSelected, readOnly, navigate, id, cron]
  );

  if (cronQuery.isLoading || !cron) {
    return (
      <div className="flex items-center justify-center py-24 text-muted-foreground">
        <Loader2 className="h-4 w-4 animate-spin mr-2" /> Loading…
      </div>
    );
  }

  const bare = cron.functionName;
  const hasChain = (cron.chain?.children.length ?? 0) > 0;
  const stateLabel = !cron.isEnabled
    ? "Disabled"
    : cron.isSystemPaused
      ? "Paused (SDK offline)"
      : "Enabled";

  const bulkBar =
    selected.size > 0 ? (
      <div className="flex items-center justify-between">
        <span className="text-[11px] text-muted-foreground">{selected.size} selected</span>
        <Button
          variant="outline"
          size="sm"
          className="h-8 text-xs rounded-lg gap-1.5 border-status-error/40 text-status-error hover:bg-status-error/10"
          disabled={deleteOccMutation.isPending}
          onClick={() => setBulkConfirm(true)}
        >
          <Trash2 className="h-3 w-3" />
          Delete ({selected.size})
        </Button>
      </div>
    ) : null;

  return (
    <div className="space-y-5">
      {/* Header strip */}
      <div className="rounded-xl border border-border bg-card px-4 py-3 flex flex-wrap items-center gap-x-4 gap-y-2">
        <Button
          variant="ghost"
          size="sm"
          className="h-7 text-xs gap-1"
          onClick={() => navigate("/cron-tickers")}
        >
          <ArrowLeft className="h-3 w-3" /> Cron Tickers
        </Button>
        <div className="h-4 w-px bg-border" />
        <div className="flex flex-col">
          <span className="font-mono text-sm font-semibold"><FunctionLabel name={bare} /></span>
        </div>
        <ChainTypeBadge isChain={!!cron.chain} childCount={cron.chain?.children.length} />
        {cron.isSeeded ? <SeededCronBadge /> : null}
        <div className="h-4 w-px bg-border" />
        <span className="text-[11px] text-muted-foreground">{stateLabel}</span>
        <PriorityBadge priority={cron.priority} />
        <span className="text-[11px] text-muted-foreground tabular-nums">
          {cron.occurrenceCount} occurrences
        </span>
        <div className="h-4 w-px bg-border" />
        <div className="flex items-center gap-2">
          <span className="font-mono text-[11px] text-foreground">{cron.expression}</span>
          <CronExpressionPreview expression={cron.expression} />
        </div>
        <span className="text-[11px] text-muted-foreground">{cron.timeZoneId || "Scheduler default time zone"}</span>
        {cron.schedulePolicyName && (
          <span className="rounded-md border border-border bg-surface-1 px-2 py-1 text-[11px] text-muted-foreground">
            {cron.schedulePolicyName}{cron.schedulePolicyVersion ? ` · v${cron.schedulePolicyVersion}` : ""}
          </span>
        )}
        <span className="rounded-md border border-border bg-surface-1 px-2 py-1 text-[11px] text-muted-foreground">
          {cron.missedExecutionAction === "Skip"
            ? `Late: skip after ${cron.maximumLatenessSeconds ?? 0}s`
            : "Late: run once"}
        </span>
        <span className="rounded-md border border-border bg-surface-1 px-2 py-1 text-[11px] text-muted-foreground">
          Downtime: {cron.catchUpMode === "RunLatest" ? "run latest" : "skip missed"}
        </span>
        {!readOnly && <Button variant="outline" size="sm" className="h-8 text-xs" onClick={() => setEditingCron(cron)}>
          <Pencil className="mr-1.5 h-3 w-3" />Edit cron
        </Button>}
        {!readOnly && (
          <Button variant="outline" size="sm" className="h-8 text-xs" onClick={() => navigate(`/cron-tickers/new-chain?cron=${id}`)}>
            <GitBranch className="mr-1.5 h-3 w-3" />{cron.chain ? "Edit chain" : "Add chain"}
          </Button>
        )}
        {!readOnly && hasChain && (
          <Button variant="outline" size="sm" className="h-8 text-xs" onClick={() => setSaveTemplateOpen(true)}>
            <LayoutTemplate className="mr-1.5 h-3 w-3" />Save template
          </Button>
        )}
        {!readOnly && cron.chain && <Button variant="ghost" size="sm" className="h-8 text-xs" onClick={() => setRemoveChainConfirm(true)}>Remove chain</Button>}
        {!readOnly && (
          <Button
            variant="gradient"
            size="sm"
            className="h-8 text-xs rounded-lg ml-auto"
            onClick={() => setRunConfirm(true)}
          >
            <Play className="h-3 w-3 mr-1.5" /> Run now
          </Button>
        )}
      </div>
      {cron.chain && <p className="text-xs text-muted-foreground px-1">Each trigger launches a separate chain. {cron.skipIfAlreadyRunning ? "New runs are skipped while any previous chain has unfinished jobs." : "Separate chain runs may overlap."} Open a chain to see every job’s status, results and logs.</p>}
      {!cron.chain && <p className="text-xs text-muted-foreground px-1">{cron.skipIfAlreadyRunning
        ? "Skip if already running: new runs are skipped while this cron job is active on this scheduler host."
        : "Overlapping runs are allowed for this cron job."}</p>}
      {cron.description && (
        <p className="text-[12px] text-muted-foreground -mt-2 px-1">{cron.description}</p>
      )}

      <ExecutionVolumeChart
        data={volumeData}
        title={`${display(bare)} ${cron.chain ? "Chain triggers" : "Executions"} (7d)`}
        gradientPrefix="cronDetail"
      />

      {bulkBar}

      {occurrenceId && activeOccQuery.isPending && !activeOcc && (
        <p role="status" className="text-sm text-muted-foreground">Loading occurrence details…</p>
      )}
      {occurrenceId && activeOccQuery.isError && (
        <QueryErrorNotice
          message="Could not load this occurrence. It may have been deleted or is temporarily unavailable."
          onRetry={() => void activeOccQuery.refetch()}
        />
      )}
      {occurrenceId && wrongCron && (
        <QueryErrorNotice message="This occurrence belongs to a different cron ticker." />
      )}

      {occQuery.isError && (
        <QueryErrorNotice
          message="Failed to load occurrences."
          onRetry={() => void occQuery.refetch()}
        />
      )}

      <DataTable
        columns={columns}
        data={occItems}
        emptyMessage="No occurrences yet."
        onRowClick={(row) => setActiveOcc(row)}
        page={occPage}
        totalPages={occQuery.data?.totalPages ?? 1}
        totalCount={occQuery.data?.totalCount ?? occItems.length}
        onPageChange={setOccPage}
        isLoading={occQuery.isLoading}
        isFetching={occQuery.isFetching}
        skeletonRows={6}
        highlightedIds={occHighlight}
        deletingIds={deletingIds}
      />

      <ConfirmDialog
        open={runConfirm}
        onOpenChange={setRunConfirm}
        title="Run cron now?"
        description={
          <>
            This queues an immediate run of{" "}
            <span className="font-mono font-semibold text-foreground"><FunctionLabel name={bare} /></span> in
            addition to the next scheduled tick (
            <span className="font-mono text-foreground">{cron.expression}</span>). It
            appears as a new occurrence — it does not replace the next scheduled run.
          </>
        }
        confirmLabel="Run now"
        isPending={runMutation.isPending}
        onConfirm={handleRun}
      />

      <ConfirmDialog
        open={bulkConfirm}
        onOpenChange={setBulkConfirm}
        title={`Delete ${selected.size} occurrence${selected.size === 1 ? "" : "s"}?`}
        description="This permanently removes the selected occurrence records. It does not affect the cron schedule itself."
        confirmLabel="Delete"
        confirmVariant="destructive"
        isPending={deleteOccMutation.isPending}
        onConfirm={handleBulkDelete}
      />

      <ConfirmDialog
        open={!!pendingDelete}
        onOpenChange={(open) => { if (!open) setPendingDelete(null); }}
        title="Delete occurrence?"
        description="Permanently removes this occurrence record. The cron schedule stays in place. This cannot be undone."
        confirmLabel="Delete occurrence"
        confirmVariant="destructive"
        isPending={deleteOccMutation.isPending}
        onConfirm={handleDeleteOne}
      >
        {pendingDelete && (
          <dl className="space-y-2 rounded-lg border border-border bg-card p-3 text-xs">
            <div className="space-y-1">
              <dt className="text-muted-foreground">Function</dt>
              <dd className="break-all font-mono font-medium"><FunctionLabel name={pendingDelete.functionName} /></dd>
            </div>
            <div className="space-y-1">
              <dt className="text-muted-foreground">Occurrence ID</dt>
              <dd className="break-all font-mono text-muted-foreground">{pendingDelete.id}</dd>
            </div>
          </dl>
        )}
      </ConfirmDialog>

      <ConfirmDialog open={removeChainConfirm} onOpenChange={setRemoveChainConfirm}
        title="Remove recurring chain?"
        description="Future occurrences will run only the cron’s root function. Existing chains keep their jobs and history."
        confirmLabel="Remove chain" confirmVariant="destructive" isPending={updateCronMutation.isPending}
        onConfirm={async () => {
          try {
            await updateCronMutation.mutateAsync({ id, body: { replaceChain: true, chain: null } });
            setRemoveChainConfirm(false); toast.success("Future runs will execute the root function only.");
          } catch (error) { toast.error(error instanceof Error ? error.message : "Could not remove chain"); }
        }} />

      {/* Occurrence detail panel */}
      <EditCronTickerDialog cron={editingCron} open={editingCron !== null} onOpenChange={open => { if (!open) setEditingCron(null); }}
        onSubmit={async values => {
          await updateCronMutation.mutateAsync({ id, body: {
            function: values.function,
            expression: values.expression, description: values.description ?? "",
            retries: values.retries ?? 0, retryIntervalsSeconds: parseIntervalsList(values.retryIntervalsSeconds ?? "") ?? [],
            request: values.requestJson?.trim()
              ? encodeRequestPayload(values.requestJson)
              : "",
            isEnabled: values.isEnabled, skipIfAlreadyRunning: values.skipIfAlreadyRunning,
            onStale: values.onStale, timeoutSeconds: values.timeoutSeconds ?? 0,
            timeZoneId: values.timeZoneId,
            schedulePolicyName: values.schedulePolicyName || null,
            replaceSchedulePolicy: true,
            missedExecutionAction: values.missedExecutionAction,
            maximumLatenessSeconds: values.missedExecutionAction === "Skip"
              ? values.maximumLatenessSeconds ?? 0
              : null,
            catchUpMode: values.catchUpMode,
          } });
        }} />
      {hasChain && <SaveDefinitionDialog
        open={saveTemplateOpen}
        kind="Template"
        initialName={`${display(bare)} recurring workflow`}
        pending={saveTemplateMutation.isPending}
        validateName={name => findDuplicateTemplateName(templateDefinitions.data ?? [], name)
          ? "A template with this name already exists."
          : null}
        onOpenChange={setSaveTemplateOpen}
        onSave={async values => {
          try {
            await saveTemplateMutation.mutateAsync({
              id,
              target: "CronTicker",
              body: {
                name: values.name,
                description: values.description || null,
                includeRequestData: values.includeRequestData,
              },
            });
            setSaveTemplateOpen(false);
            toast.success("Template saved");
          } catch (error) {
            toast.error("Could not save the template", { description: errMsg(error) });
          }
        }}
      />}

      <JobRequestDialog
        id={rerunOccurrence?.id ?? ""} functionName={rerunOccurrence?.functionName ?? ""}
        occurrence chainRootId={rerunOccurrence?.chainRootId}
        open={!!rerunOccurrence}
        onOpenChange={open => { if (!open) setRerunOccurrence(null); }}
        title={rerunOccurrence?.chainRootId ? "Re-run this occurrence chain?" : "Re-run this occurrence?"}
        description={rerunOccurrence?.chainRootId
          ? "Retries the existing durable chain graph from its root. The affected job statuses and results are reset on the same records; no new cron occurrence is created."
          : "Runs this occurrence again using the same occurrence ID. Its previous status, result and progress are replaced; no new cron occurrence is created."}
        confirmLabel={rerunOccurrence?.chainRootId ? "Re-run chain" : "Re-run"}
        isPending={rerunOccMutation.isPending}
        onConfirm={handleRerunOccurrence}
      />

      <ResizableSidePanel open={!!activeOcc} onClose={() => { if (!pendingDelete) setActiveOcc(null); }}>
        {activeOcc && (
          <div className="flex flex-col">
            <div className="px-5 py-4 border-b border-border flex items-start justify-between gap-3">
              <div className="min-w-0 space-y-1">
                <div className="font-mono text-sm font-semibold truncate"><FunctionLabel name={activeOcc.functionName} /></div>
                <div className="font-mono text-[11px] text-muted-foreground/60 break-all">{activeOcc.id}</div>
              </div>
              <div className="flex items-center gap-2 shrink-0">
                {canViewOccurrenceChain(cron, activeOcc) && (
                  <ChainTypeBadge isChain onClick={() => navigate(`/cron-tickers/${id}/occurrences/${activeOcc.id}/flowchart?details=1`)} />
                )}
                <button
                  type="button"
                  aria-label="Close occurrence details"
                  onClick={() => setActiveOcc(null)}
                  className="text-muted-foreground/60 hover:text-foreground"
                >
                  <X className="h-4 w-4" />
                </button>
              </div>
            </div>

            {(!readOnly || canInvestigateActiveOccurrence) && (
              <div className="px-5 py-3 border-b border-border flex items-center gap-2">
                {!readOnly && !activeOccurrenceIsRunning && (
                  <Button
                    variant="gradient"
                    size="sm"
                    className="h-7 text-xs"
                    disabled={rerunOccMutation.isPending}
                    onClick={() => setRerunOccurrence(activeOcc)}
                  >
                    <RotateCcw className="h-3 w-3 mr-1" />
                    {activeOcc.chainRootId ? "Re-run chain" : "Re-run"}
                  </Button>
                )}
                {!readOnly && <CancelTickerButton id={activeOcc.id} type="CronOccurrence" status={activeOcc.status} />}
                {!readOnly && <Button
                    variant="ghost"
                    size="sm"
                    className="h-7 text-xs text-muted-foreground hover:text-status-error"
                    disabled={deleteOccMutation.isPending || deletingIds.has(activeOcc.id)}
                    onClick={() => setPendingDelete(activeOcc)}
                  >
                    <Trash2 className="h-3 w-3 mr-1" /> Delete
                  </Button>}
                {canInvestigateActiveOccurrence && (
                  <Button asChild variant="outline" size="sm" className="ml-auto h-7 gap-1 text-xs text-primary">
                    <Link to={`/assistant?investigate=${encodeURIComponent(activeInvestigationId!)}`}>
                      <Sparkles className="h-3 w-3" />
                      Investigate with AI
                    </Link>
                  </Button>
                )}
              </div>
            )}

            <div className="px-5 py-3 border-b border-border grid grid-cols-3 gap-3 text-[11px]">
              {activeOcc.chainRootId && <div className="col-span-2">
                <p className="text-muted-foreground/60 uppercase tracking-wider mb-1">Chain status</p>
                <ExecutionStatus status={activeOcc.status} summary={activeOcc.chainSummary} isChain />
              </div>}
              <div>
                <p className="text-muted-foreground/60 uppercase tracking-wider mb-1">{activeOcc.chainRootId ? "Trigger status" : "Status"}</p>
                <StatusBadge status={activeOcc.status} />
              </div>
              <Meta label="Scheduled" value={relativeTime(activeOcc.scheduledFor)} />
              <Meta
                label={activeOcc.chainRootId ? "Trigger duration" : "Duration"}
                value={activeOcc.executedAt ? formatDuration(activeOcc.elapsedTime) : "—"}
              />
              <Meta label="Retries" value={String(activeOcc.retryCount)} />
              <div>
                <p className="text-muted-foreground/60 uppercase tracking-wider mb-1">Lock Holder</p>
                <LockHolderValue value={activeOcc.lockHolder ?? activeChainLockHolder}
                  inheritedFrom={!activeOcc.lockHolder && activeChainLockHolder ? "chain root" : undefined} />
              </div>
            </div>

            {activeOcc.progressPercent != null && (
              <div className="px-5 py-3 border-b border-border space-y-2 text-[11px]">
                <div className="flex items-center justify-between gap-3">
                  <span className="min-w-0 truncate text-muted-foreground">
                    {activeOcc.progressMessage || "Execution progress"}
                  </span>
                  <span className="shrink-0 font-medium tabular-nums">
                    {Math.round(activeOcc.progressPercent)}%
                  </span>
                </div>
                <div
                  className="h-1.5 overflow-hidden rounded-full bg-muted"
                  role="progressbar"
                  aria-label={activeOcc.progressMessage || "Execution progress"}
                  aria-valuemin={0}
                  aria-valuemax={100}
                  aria-valuenow={Math.max(0, Math.min(100, activeOcc.progressPercent))}
                >
                  <div
                    className="h-full rounded-full bg-primary transition-[width] duration-300"
                    style={{ width: `${Math.max(0, Math.min(100, activeOcc.progressPercent))}%` }}
                  />
                </div>
              </div>
            )}

            <div className="p-4 space-y-3">
              {activeOcc.functionName?.includes("@") && <WorkerRunHistory key={activeOcc.id} kind="cron-occurrences" id={activeOcc.id} />}
              <PayloadPreview kind={activeOcc.chainRootId ? "time" : "cron-occurrence"} id={activeOcc.chainRootId ?? activeOcc.id} />
              {!activeOcc.chainRootId && <ResultPreview kind="cron-occurrence" id={activeOcc.id} status={activeOcc.status} />}
              {activeOcc.chainRootId ? <ChainLogsPanel key={activeOcc.chainRootId} rootId={activeOcc.chainRootId} /> : <LogsPanel
                functionName={activeOcc.functionName}
                status={activeOcc.status}
                tickerId={activeOcc.id}
                exceptionMessage={activeOcc.exceptionMessage}
                skippedReason={activeOcc.skippedReason}
                executedAt={activeOcc.executedAt}
              />}
            </div>
          </div>
        )}
      </ResizableSidePanel>
    </div>
  );
}

function Meta({ label, value }: { label: string; value: ReactNode }) {
  return (
    <div className="min-w-0">
      <p className="text-muted-foreground/60 uppercase tracking-wider mb-1">{label}</p>
      <p className="tabular-nums">{value}</p>
    </div>
  );
}

function errMsg(err: unknown) {
  return err instanceof Error ? err.message : "An error occurred";
}
