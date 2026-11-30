import type { JobRequestTarget } from "./dashboard-api";
import { isChainActive } from "@/lib/cron/chain-summary";
import { useEffect } from "react";
import {
  useMutation,
  useQuery,
  useQueryClient,
  type UseQueryOptions,
} from "@tanstack/react-query";
import { refreshAfterNextCheck } from "@/lib/relative-time";
import { dashboardApi } from "./dashboard-api";
import type {
  AddCronTickerRequest,
  ChainDeleteBehavior,
  AddTimeTickerChainRequest,
  AddTimeTickerRequest,
  BulkRetryItem,
  CancelTickerCommand,
  CronOccurrenceQueryFilter,
  CronTickerFlatDto,
  CronTickerQueryFilter,
  DuplicateTimeTickerRequest,
  ExecutionFlatDto,
  ExecutionQueryFilter,
  PaginationResult,
  TimeTickerFlatDto,
  TimeTickerQueryFilter,
  ToggleCronTickerBody,
  UpdateCronTickerRequest,
  UpdateTimeTickerRequest,
  SavedTickerDefinitionKind,
  SavedTickerDefinitionTarget,
  SaveTickerDefinitionRequest,
  UpdateTickerDefinitionRequest,
  SaveExistingTickerDefinitionRequest,
} from "./api-types";

// ===== Query keys =====
export const qk = {
  options: ["options"] as const,
  license: ["license"] as const,
  hostStatus: ["host", "status"] as const,
  nextTicker: ["host", "next-ticker"] as const,
  overallStatuses: ["stats", "overall-statuses"] as const,
  nodeJobs: ["stats", "node-jobs"] as const,
  upcoming: (count: number) => ["overview", "upcoming", count] as const,
  recent: (count: number) => ["overview", "recent", count] as const,
  nodes: ["nodes"] as const,
  functions: ["functions"] as const,
  nodeFunctions: (name: string) => ["nodes", name, "functions"] as const,
  timeTickers: (f: TimeTickerQueryFilter) => ["time-tickers", "list", f] as const,
  timeTicker: (id: string) => ["time-tickers", id] as const,
  timeTickerChildren: (id: string) => ["time-tickers", id, "children"] as const,
  cronTickers: (f: CronTickerQueryFilter) => ["cron-tickers", "list", f] as const,
  cronTicker: (id: string) => ["cron-tickers", id] as const,
  cronOccurrences: (cronId: string, f: CronOccurrenceQueryFilter) =>
    ["cron-occurrences", cronId, f] as const,
  executions: (f: ExecutionQueryFilter) => ["executions", "list", f] as const,
  graphTime: (past: number, future: number) =>
    ["graphs", "time", past, future] as const,
  graphCron: (past: number, future: number) =>
    ["graphs", "cron", past, future] as const,
  graphCronById: (id: string, past: number, future: number) =>
    ["graphs", "cron", id, past, future] as const,
  graphOccurrences: (id: string) => ["graphs", "occurrences", id] as const,
  logTail: (id: string) => ["log-tail", id] as const,
  cronOccurrence: (id: string) => ["cron-occurrences", "one", id] as const,
  timeTickerRequest: (id: string) => ["time-tickers", id, "request"] as const,
  timeTickerResult: (id: string) => ["time-tickers", id, "result"] as const,
  cronOccurrenceRequest: (id: string) =>
    ["cron-occurrences", id, "request"] as const,
  cronOccurrenceResult: (id: string) =>
    ["cron-occurrences", id, "result"] as const,
  chainTickers: (rootId: string) => ["chain-tickers", rootId] as const,
  definitions: (kind?: SavedTickerDefinitionKind, target?: SavedTickerDefinitionTarget) =>
    ["definitions", kind ?? "all", target ?? "all"] as const,
  definition: (id: string) => ["definitions", id] as const,
  schedulePolicies: ["schedule-policies"] as const,
  scheduleDateProviders: ["schedule-policies", "date-providers"] as const,
  schedulePolicyUsage: (id: string) => ["schedule-policies", id, "usage"] as const,
  promises: ["promises"] as const,
  promiseJobs: (id: string) => ["promises", id, "jobs"] as const,
  promiseAnalytics: (id: string | null, days: number, offsetMinutes: number) =>
    ["promises", "analytics", id ?? "all", days, offsetMinutes] as const,
  // All under "scripts" so one ScriptsChanged hint refreshes the list, every open detail and the libraries.
  scripts: ["scripts"] as const,
  script: (id: string) => ["scripts", id] as const,
  scriptLibraries: ["scripts", "libraries"] as const,
};

type QO<T> = Omit<UseQueryOptions<T>, "queryKey" | "queryFn">;

// ===== Reads =====

export function useDashboardOptions() {
  return useQuery({
    queryKey: qk.options,
    queryFn: ({ signal }) => dashboardApi.getOptions(signal),
    staleTime: 5 * 60_000,
  });
}

export function useLicense() {
  return useQuery({
    queryKey: qk.license,
    queryFn: ({ signal }) => dashboardApi.getLicense(signal),
    staleTime: 60_000,
    refetchInterval: 60_000,
  });
}

export function useHostStatus(opts?: QO<Awaited<ReturnType<typeof dashboardApi.getHostStatus>>>) {
  return useQuery({
    queryKey: qk.hostStatus,
    queryFn: ({ signal }) => dashboardApi.getHostStatus(signal),
    refetchInterval: 5_000,
    ...opts,
  });
}

export function useOverallStatuses() {
  return useQuery({
    queryKey: qk.overallStatuses,
    queryFn: ({ signal }) => dashboardApi.getOverallStatuses(signal),
  });
}

export function useUpcoming(count = 10) {
  return useQuery({
    queryKey: qk.upcoming(count),
    queryFn: ({ signal }) => dashboardApi.getUpcoming(count, signal),
    refetchInterval: query => query.state.data?.some(x => isChainActive(x.chainSummary)) ? 2_000 : false,
  });
}

export function useRecentActivity(count = 10) {
  return useQuery({
    queryKey: qk.recent(count),
    queryFn: ({ signal }) => dashboardApi.getRecentActivity(count, signal),
    refetchInterval: query => query.state.data?.some(x => isChainActive(x.chainSummary)) ? 2_000 : false,
  });
}

export function useAllFunctions() {
  return useQuery({
    queryKey: qk.functions,
    queryFn: ({ signal }) => dashboardApi.getAllFunctions(signal),
  });
}

export function useDefinitions(
  kind?: SavedTickerDefinitionKind,
  target?: SavedTickerDefinitionTarget
) {
  return useQuery({
    queryKey: qk.definitions(kind, target),
    queryFn: ({ signal }) => dashboardApi.getDefinitions(kind, target, signal),
  });
}

export function useDefinition(id: string | null) {
  return useQuery({
    queryKey: qk.definition(id ?? ""),
    queryFn: ({ signal }) => dashboardApi.getDefinition(id!, signal),
    enabled: !!id,
  });
}

// Checks run on a schedule, maybe on another node. The hub's PromisesChanged hint refreshes on changes; otherwise the
// list refreshes just after the next check is due, so "checked" and "next check" stay current.
export function usePromises() {
  return useQuery({
    queryKey: qk.promises,
    queryFn: ({ signal }) => dashboardApi.getPromises(signal),
    refetchInterval: query => refreshAfterNextCheck(query.state.data ?? [], Date.now()),
  });
}

// Under the promises key, so a promise change or fix refreshes it too; the poll catches jobs finishing.
export function usePromiseJobs(id: string, enabled = true) {
  return useQuery({
    queryKey: qk.promiseJobs(id),
    queryFn: ({ signal }) => dashboardApi.getPromiseJobs(id, signal),
    refetchInterval: 10_000,
    enabled,
  });
}

/** Every promise's jobs per day, or one promise's; days are the viewer's, by its UTC offset. */
export function usePromiseAnalytics(id: string | null, days: number, offsetMinutes: number) {
  return useQuery({
    queryKey: qk.promiseAnalytics(id, days, offsetMinutes),
    queryFn: ({ signal }) => dashboardApi.getPromiseAnalytics(id, days, offsetMinutes, signal),
    refetchInterval: 60_000,
  });
}

/** The scripts list with capabilities and whether this user may change them. Pass `enabled: false` when the host has no scripting. */
export function useScripts(enabled = true) {
  return useQuery({
    queryKey: qk.scripts,
    queryFn: ({ signal }) => dashboardApi.getScripts(signal),
    enabled,
  });
}

export function useScript(id: string | null) {
  return useQuery({
    queryKey: qk.script(id ?? ""),
    queryFn: ({ signal }) => dashboardApi.getScript(id!, signal),
    enabled: !!id,
  });
}

export function useScriptLibraries(enabled = true) {
  return useQuery({
    queryKey: qk.scriptLibraries,
    queryFn: ({ signal }) => dashboardApi.getScriptLibraries(signal),
    enabled,
  });
}

export function useSchedulePolicies() {
  return useQuery({
    queryKey: qk.schedulePolicies,
    queryFn: ({ signal }) => dashboardApi.getSchedulePolicies(signal),
  });
}

export function useScheduleDateProviders() {
  return useQuery({
    queryKey: qk.scheduleDateProviders,
    queryFn: ({ signal }) => dashboardApi.getScheduleDateProviders(signal),
  });
}

export function useSchedulePolicyUsage(id: string | null) {
  return useQuery({
    queryKey: qk.schedulePolicyUsage(id ?? ""),
    queryFn: ({ signal }) => dashboardApi.getSchedulePolicyUsage(id!, signal),
    enabled: !!id,
  });
}

export function useTimeTickers(filter: TimeTickerQueryFilter) {
  return useQuery<PaginationResult<TimeTickerFlatDto>>({
    queryKey: qk.timeTickers(filter),
    queryFn: ({ signal }) => dashboardApi.queryTimeTickers(filter, signal),
    refetchInterval: query => query.state.data?.items.some(x => isChainActive(x.chainSummary)) ? 2_000 : false,
  });
}

export function useTimeTickerChildren(id: string | null) {
  return useQuery({
    queryKey: qk.timeTickerChildren(id ?? ""),
    queryFn: ({ signal }) => dashboardApi.getTimeTickerChildren(id!, signal),
    enabled: !!id,
  });
}

export function useCronTickers(filter: CronTickerQueryFilter) {
  return useQuery<PaginationResult<CronTickerFlatDto>>({
    queryKey: qk.cronTickers(filter),
    queryFn: ({ signal }) => dashboardApi.queryCronTickers(filter, signal),
    refetchInterval: query => query.state.data?.items.some(x => isChainActive(x.lastRunChainSummary)) ? 2_000 : false,
  });
}

export function useCronOccurrences(
  cronTickerId: string | null,
  filter: CronOccurrenceQueryFilter
) {
  return useQuery({
    queryKey: qk.cronOccurrences(cronTickerId ?? "", filter),
    queryFn: ({ signal }) =>
      dashboardApi.queryCronOccurrences(cronTickerId!, filter, signal),
    refetchInterval: query => query.state.data?.items.some(x => isChainActive(x.chainSummary)) ? 2_000 : false,
    enabled: !!cronTickerId,
  });
}

export function useExecutions(filter: ExecutionQueryFilter, followActiveRow = false) {
  return useQuery<PaginationResult<ExecutionFlatDto>>({
    queryKey: qk.executions(filter),
    queryFn: ({ signal }) => dashboardApi.queryExecutions(filter, signal),
    refetchInterval: query => followActiveRow || query.state.data?.items.some(x => isChainActive(x.chainSummary)) ? 2_000 : false,
  });
}

export function useTimeTickersGraph(pastDays = 7, futureDays = 0) {
  return useQuery({
    queryKey: qk.graphTime(pastDays, futureDays),
    queryFn: ({ signal }) =>
      dashboardApi.getTimeTickersGraph(pastDays, futureDays, signal),
  });
}

export function useCronTickersGraph(pastDays = 7, futureDays = 0) {
  return useQuery({
    queryKey: qk.graphCron(pastDays, futureDays),
    queryFn: ({ signal }) =>
      dashboardApi.getCronTickersGraph(pastDays, futureDays, signal),
  });
}

/**
 * Log tail for one execution. Pass `live: true` while the ticker is still
 * pending/running — the tail then polls so captured lines stream into the
 * panel near-real-time. Follow-up reads after completion allow buffered writes to finish.
 */
export function useLogTail(tickerId: string | null, live = false, visible = true) {
  const query = useQuery({
    queryKey: qk.logTail(tickerId ?? ""),
    queryFn: ({ signal }) => dashboardApi.getLogTail(tickerId!, signal),
    enabled: !!tickerId && visible,
    refetchInterval: live && visible ? 1_500 : false,
  });
  const { refetch } = query;
  useEffect(() => {
    if (!tickerId || live || !visible) return;
    // Fetch the terminal tail, then allow the default batched database writer to catch up.
    const timers = [0, 1500, 3000, 6000].map(delay => setTimeout(() => { void refetch({ cancelRefetch: false }); }, delay));
    return () => timers.forEach(clearTimeout);
  }, [tickerId, live, visible, refetch]);
  return query;
}

/** Single time ticker by id, with optional polling for live status updates. */
export function useTimeTicker(id: string | null, opts?: QO<TimeTickerFlatDto>) {
  return useQuery({
    queryKey: qk.timeTicker(id ?? ""),
    queryFn: ({ signal }) => dashboardApi.getTimeTicker(id!, signal),
    enabled: !!id,
    ...opts,
  });
}

export function useCronTicker(id: string | null) {
  return useQuery({
    queryKey: qk.cronTicker(id ?? ""),
    queryFn: ({ signal }) => dashboardApi.getCronTicker(id!, signal),
    refetchInterval: query => isChainActive(query.state.data?.lastRunChainSummary) ? 2_000 : false,
    enabled: !!id,
  });
}

export function useCronOccurrence(id: string | null) {
  return useQuery({
    queryKey: qk.cronOccurrence(id ?? ""),
    queryFn: ({ signal }) => dashboardApi.getCronOccurrence(id!, signal),
    enabled: !!id,
    refetchInterval: query => isChainActive(query.state.data?.chainSummary) ||
      (query.state.data && ACTIVE_STATUSES.includes(query.state.data.status)) ? 2_000 : false,
  });
}

export function useCronTickerGraphById(
  cronTickerId: string | null,
  pastDays = 7,
  futureDays = 0
) {
  return useQuery({
    queryKey: qk.graphCronById(cronTickerId ?? "", pastDays, futureDays),
    queryFn: ({ signal }) =>
      dashboardApi.getCronTickerGraphById(cronTickerId!, pastDays, futureDays, signal),
    enabled: !!cronTickerId,
  });
}

export function useTimeTickerRequest(id: string | null, enabled = true) {
  return useQuery({
    queryKey: qk.timeTickerRequest(id ?? ""),
    queryFn: ({ signal }) => dashboardApi.getTimeTickerRequest(id!, signal),
    enabled: !!id && enabled,
  });
}

export function useTimeTickerResult(id: string | null, enabled = true) {
  return useQuery({
    queryKey: qk.timeTickerResult(id ?? ""),
    queryFn: ({ signal }) => dashboardApi.getTimeTickerResult(id!, signal),
    enabled: !!id && enabled,
  });
}

export function useCronOccurrenceRequest(id: string | null, enabled = true) {
  return useQuery({
    queryKey: qk.cronOccurrenceRequest(id ?? ""),
    queryFn: ({ signal }) => dashboardApi.getCronOccurrenceRequest(id!, signal),
    enabled: !!id && enabled,
  });
}

export function useCronOccurrenceResult(id: string | null, enabled = true) {
  return useQuery({
    queryKey: qk.cronOccurrenceResult(id ?? ""),
    queryFn: ({ signal }) => dashboardApi.getCronOccurrenceResult(id!, signal),
    enabled: !!id && enabled,
  });
}

export function useWorkerFunctions(name: string, instanceId: string) {
  return useQuery({
    queryKey: ["cluster-worker-functions", name, instanceId],
    queryFn: ({ signal }) => dashboardApi.getWorkerFunctions(name, signal),
  });
}

export function useCluster() {
  return useQuery({
    queryKey: qk.nodes,
    queryFn: ({ signal }) => dashboardApi.getCluster(signal),
    refetchInterval: 5_000,
  });
}

// One bounded server snapshot per refresh, shared by the flowchart and log panel.
const ACTIVE_STATUSES = ["Idle", "Queued", "InProgress"];
export function useChainTickers(rootId: string | null) {
  return useQuery<TimeTickerFlatDto[]>({
    queryKey: qk.chainTickers(rootId ?? ""),
    enabled: !!rootId,
    refetchInterval: (query) => query.state.data?.some(t => ACTIVE_STATUSES.includes(t.status)) ? 2_000 : false,
    queryFn: ({ signal }) => dashboardApi.getTimeTickerChain(rootId!, signal),
  });
}

// ===== Mutations =====

function invalidateAll(qc: ReturnType<typeof useQueryClient>) {
  qc.invalidateQueries({ queryKey: ["cron-occurrences"] });
  qc.invalidateQueries({ queryKey: ["chain-tickers"] });
  qc.invalidateQueries({ queryKey: ["time-tickers"] });
  qc.invalidateQueries({ queryKey: ["cron-tickers"] });
  qc.invalidateQueries({ queryKey: ["cron-occurrences"] });
  qc.invalidateQueries({ queryKey: ["executions"] });
  qc.invalidateQueries({ queryKey: ["overview"] });
  qc.invalidateQueries({ queryKey: ["stats"] });
  qc.invalidateQueries({ queryKey: ["graphs"] });
}

function invalidateDefinitions(qc: ReturnType<typeof useQueryClient>) {
  return qc.invalidateQueries({ queryKey: ["definitions"] });
}

export function useCreateDefinition() {
  const qc = useQueryClient();
  return useMutation({
    mutationFn: (body: SaveTickerDefinitionRequest) => dashboardApi.createDefinition(body),
    onSuccess: () => invalidateDefinitions(qc),
  });
}

export function useUpdateDefinition() {
  const qc = useQueryClient();
  return useMutation({
    mutationFn: ({ id, body }: { id: string; body: UpdateTickerDefinitionRequest }) =>
      dashboardApi.updateDefinition(id, body),
    onSuccess: () => invalidateDefinitions(qc),
  });
}

export function useDeleteDefinition() {
  const qc = useQueryClient();
  return useMutation({
    mutationFn: ({ id, version }: { id: string; version: number }) => dashboardApi.deleteDefinition(id, version),
    onSuccess: () => invalidateDefinitions(qc),
  });
}

export function useActivateDraft() {
  const qc = useQueryClient();
  return useMutation({
    mutationFn: ({ id, version, executionTime }: { id: string; version: number; executionTime?: string | null }) =>
      dashboardApi.activateDraft(id, version, executionTime),
    onSuccess: () => { invalidateDefinitions(qc); invalidateAll(qc); },
  });
}

export function useSaveExistingTickerAsTemplate() {
  const qc = useQueryClient();
  return useMutation({
    mutationFn: ({ id, target, body }: { id: string; target: SavedTickerDefinitionTarget; body: SaveExistingTickerDefinitionRequest }) =>
      target === "CronTicker"
        ? dashboardApi.saveCronTickerAsTemplate(id, body)
        : dashboardApi.saveTimeTickerAsTemplate(id, body),
    onSuccess: () => invalidateDefinitions(qc),
  });
}

export function useStartHost() {
  const qc = useQueryClient();
  return useMutation({
    mutationFn: () => dashboardApi.startHost(),
    onSuccess: () => qc.invalidateQueries({ queryKey: qk.hostStatus }),
  });
}
export function useStopHost() {
  const qc = useQueryClient();
  return useMutation({
    mutationFn: () => dashboardApi.stopHost(),
    onSuccess: () => qc.invalidateQueries({ queryKey: qk.hostStatus }),
  });
}
export function useRestartHost() {
  const qc = useQueryClient();
  return useMutation({
    mutationFn: () => dashboardApi.restartHost(),
    onSuccess: () => qc.invalidateQueries({ queryKey: qk.hostStatus }),
  });
}

export function useCancelTicker() {
  const qc = useQueryClient();
  return useMutation({
    mutationFn: (command: CancelTickerCommand) => dashboardApi.cancelTicker(command),
    onSettled: () => invalidateAll(qc),
  });
}

export function useAddTimeTicker() {
  const qc = useQueryClient();
  return useMutation({
    mutationFn: (body: AddTimeTickerRequest) => dashboardApi.addTimeTicker(body),
    onSuccess: () => invalidateAll(qc),
  });
}
export function useBulkDeleteTimeTickers() {
  const qc = useQueryClient();
  return useMutation({
    mutationFn: (ids: string[]) => dashboardApi.bulkDeleteTimeTickers(ids),
    onSuccess: () => invalidateAll(qc),
  });
}
export function useBulkDeleteCronTickers() {
  const qc = useQueryClient();
  return useMutation({
    mutationFn: (ids: string[]) => dashboardApi.bulkDeleteCronTickers(ids),
    onSuccess: () => invalidateAll(qc),
  });
}
export function useBulkCancelTickers() {
  const qc = useQueryClient();
  return useMutation({
    mutationFn: (ids: string[]) => dashboardApi.bulkCancelTickers(ids),
    onSuccess: () => invalidateAll(qc),
  });
}
export function useBulkRetryExecutions() {
  const qc = useQueryClient();
  return useMutation({
    mutationFn: (items: BulkRetryItem[]) => dashboardApi.bulkRetryExecutions(items),
    onSuccess: () => invalidateAll(qc),
  });
}
export function useSetChainDeleteBehavior() {
  const qc = useQueryClient();
  return useMutation({
    mutationFn: ({ id, behavior }: { id: string; behavior: ChainDeleteBehavior }) => dashboardApi.setChainDeleteBehavior(id, behavior),
    onSuccess: () => {
      invalidateAll(qc);
      return qc.invalidateQueries({ queryKey: ["chain-tickers"] });
    },
  });
}

export function useDeleteTimeTicker() {
  const qc = useQueryClient();
  return useMutation({
    mutationFn: (id: string) => dashboardApi.deleteTimeTicker(id),
    onSuccess: () => invalidateAll(qc),
  });
}
export function useRunTimeTicker() {
  const qc = useQueryClient();
  return useMutation({
    mutationFn: (target: JobRequestTarget) => typeof target === "string"
      ? dashboardApi.runTimeTicker(target)
      : dashboardApi.runTimeTicker(target.id, target.body),
    onSuccess: () => invalidateAll(qc),
  });
}
export function useRetryTimeTickerFromHere() {
  const qc = useQueryClient();
  return useMutation({
    mutationFn: (target: JobRequestTarget) => typeof target === "string"
      ? dashboardApi.retryTimeTickerFromHere(target)
      : dashboardApi.retryTimeTickerFromHere(target.id, target.body),
    onSuccess: () => invalidateAll(qc),
  });
}
export function useDuplicateTimeTicker() {
  const qc = useQueryClient();
  return useMutation({
    mutationFn: ({ id, body }: { id: string; body?: DuplicateTimeTickerRequest }) =>
      dashboardApi.duplicateTimeTicker(id, body),
    onSuccess: () => invalidateAll(qc),
  });
}
export function useUpdateTimeTicker() {
  const qc = useQueryClient();
  return useMutation({
    mutationFn: ({ id, body }: { id: string; body: UpdateTimeTickerRequest }) =>
      dashboardApi.updateTimeTicker(id, body),
    onSuccess: () => invalidateAll(qc),
  });
}
export function useAddTimeTickerChain() {
  const qc = useQueryClient();
  return useMutation({
    mutationFn: (body: AddTimeTickerChainRequest) =>
      dashboardApi.addTimeTickerChain(body),
    onSuccess: () => invalidateAll(qc),
  });
}
export function useReplaceTimeTickerChain() {
  const qc = useQueryClient();
  return useMutation({
    mutationFn: ({ rootId, body }: { rootId: string; body: AddTimeTickerChainRequest }) =>
      dashboardApi.replaceTimeTickerChain(rootId, body),
    onSuccess: () => invalidateAll(qc),
  });
}

export function useAddCronTicker() {
  const qc = useQueryClient();
  return useMutation({
    mutationFn: (body: AddCronTickerRequest) => dashboardApi.addCronTicker(body),
    onSuccess: () => invalidateAll(qc),
  });
}
export function useUpdateCronTicker() {
  const qc = useQueryClient();
  return useMutation({
    mutationFn: ({ id, body }: { id: string; body: UpdateCronTickerRequest }) =>
      dashboardApi.updateCronTicker(id, body),
    onSuccess: () => invalidateAll(qc),
  });
}
export function useToggleCronTicker() {
  const qc = useQueryClient();
  return useMutation({
    mutationFn: ({ id, body }: { id: string; body: ToggleCronTickerBody }) =>
      dashboardApi.toggleCronTicker(id, body),
    onSuccess: () => invalidateAll(qc),
  });
}
export function useRunCronTicker() {
  const qc = useQueryClient();
  return useMutation({
    mutationFn: (id: string) => dashboardApi.runCronTicker(id),
    onSuccess: () => invalidateAll(qc),
  });
}
export function useRerunCronOccurrence() {
  const qc = useQueryClient();
  return useMutation({
    mutationFn: (target: JobRequestTarget) => typeof target === "string"
      ? dashboardApi.rerunCronOccurrence(target)
      : dashboardApi.rerunCronOccurrence(target.id, target.body),
    onSuccess: () => invalidateAll(qc),
  });
}
export function useDeleteCronTicker() {
  const qc = useQueryClient();
  return useMutation({
    mutationFn: (id: string) => dashboardApi.deleteCronTicker(id),
    onSuccess: () => invalidateAll(qc),
  });
}

export function useDeleteCronOccurrence() {
  const qc = useQueryClient();
  return useMutation({
    mutationFn: (id: string) => dashboardApi.deleteCronOccurrence(id),
    onSuccess: () => invalidateAll(qc),
  });
}

export function useRuntimeDiagnostics() {
  return useQuery({
    queryKey: ["runtime-diagnostics"],
    queryFn: ({ signal }) => dashboardApi.getRuntimeDiagnostics(signal),
    refetchInterval: 5_000,
    refetchIntervalInBackground: false,
  });
}
