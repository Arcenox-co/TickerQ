import type { IntegrationConfiguration, IntegrationSnapshot, IntegrationDeliveryStatus } from "./integration-types";
import type {
  PromiseAnalytics, PromiseFixAllResult, PromiseFixResult, PromiseJobList, PromiseSettingsChange, PromiseSnapshot,
} from "./promise-types";
import type {
  ScriptDetail, ScriptDraft, ScriptLibraryDetail, ScriptLibraryInput, ScriptLibraryListResponse,
  ScriptLibraryValidationResult, ScriptListResponse, ScriptTestRunRequest, ScriptTestRunResult, ScriptValidationResult,
} from "./script-types";
import { resolveDashboardUrl } from "@/lib/runtime-config";
import { formatApiErrorMessage } from "@/lib/api-error-message";
import { tokenStore } from "@/lib/auth/token-store";
import { refresh as refreshToken } from "@/lib/auth/auth-api";
import { fireUnauthenticated } from "@/lib/auth/auth-events";
import type {
  AddCronTickerRequest,
  ChainDeleteBehavior,
  DashboardOptionsResponse,
  AddTickerResponse,
  AddTimeTickerChainRequest,
  AddTimeTickerChainResponse,
  AddTimeTickerRequest,
  CronOccurrenceFlatDto,
  CronOccurrenceQueryFilter,
  CronTickerFlatDto,
  CronTickerQueryFilter,
  DuplicateTimeTickerRequest,
  JobRequestOverride,
  ExecutionFlatDto,
  ExecutionQueryFilter,
  FunctionInfoDto,
  GraphBucketDto,
  HostStatusDto,
  LicenseResponse,
  NextTickerDto,
  NodeDto,
  DashboardCluster,
  NodeJobCount,
  PaginationResult,
  StatusCount,
  TickerLogTailResponse,
  TickerLogBatchItem,
  RuntimeDiagnostics,
  TickerRequestPayloadResponse,
  TickerResultPayloadResponse,
  TimeTickerFlatDto,
  TimeTickerQueryFilter,
  ToggleCronTickerBody,
  UpdateCronTickerRequest,
  UpdateTimeTickerRequest,
  BulkRetryItem,
  BulkActionResponse,
  CancelTickerCommand,
  CancellationResponse,
  TestRunRequest,
  TestRunChainResponse,
  TestRunResponse,
  SavedTickerDefinition,
  SavedTickerDefinitionKind,
  SavedTickerDefinitionTarget,
  SaveTickerDefinitionRequest,
  UpdateTickerDefinitionRequest,
  SaveExistingTickerDefinitionRequest,
  SchedulePolicy,
  ScheduleDateProviders,
  SaveSchedulePolicyRequest,
  SchedulePolicyPreviewItem,
  SchedulePolicyUsage,
} from "./api-types";

const API_BASE = "/api/dashboard";

function withBase(path: string): string {
  return resolveDashboardUrl(`${API_BASE}${path}`);
}

class ApiError extends Error {
  readonly status: number;
  readonly statusText: string;
  constructor(status: number, statusText: string, body: string) {
    super(formatApiErrorMessage(status, statusText, body));
    this.name = "ApiError";
    this.status = status;
    this.statusText = statusText;
  }
}

function buildHeaders(init: RequestInit): HeadersInit {
  const headers: Record<string, string> = {
    "Content-Type": "application/json",
    Accept: "application/json",
    ...((init.headers as Record<string, string>) ?? {}),
  };
  const token = tokenStore.get();
  if (token && !headers.Authorization) headers.Authorization = `Bearer ${token}`;
  return headers;
}

async function request<T>(
  path: string,
  init: RequestInit = {}
): Promise<T> {
  let res = await fetch(withBase(path), {
    credentials: "include",
    ...init,
    headers: buildHeaders(init),
  });

  // 401 path: try a single refresh + retry. Covers both transports — the
  // /api/auth/refresh endpoint accepts the existing token from either the
  // Authorization header (bearer) or the auth cookie (browser session). A
  // second 401, or no token to refresh in the first place, fires the
  // unauthenticated event so the AuthProvider routes the user to /login.
  if (res.status === 401) {
    let recovered = false;
    try {
      const refreshed = await refreshToken();
      if (refreshed) {
        if (refreshed.accessToken) tokenStore.set(refreshed.accessToken);
        res = await fetch(withBase(path), {
          credentials: "include",
          ...init,
          headers: buildHeaders(init),
        });
        recovered = res.ok;
      }
    } catch {
      /* refresh failed — fall through to fire unauthenticated below */
    }

    if (!recovered) {
      tokenStore.set(null);
      fireUnauthenticated();
    }
  }

  if (!res.ok) {
    const body = await res.text().catch(() => "");
    throw new ApiError(res.status, res.statusText, body);
  }

  if (res.status === 204) return undefined as T;
  const text = await res.text();
  return text ? (JSON.parse(text) as T) : (undefined as T);
}

async function get<T>(path: string, signal?: AbortSignal): Promise<T> {
  return request<T>(path, { method: "GET", signal });
}

async function post<T>(path: string, body?: unknown, signal?: AbortSignal): Promise<T> {
  return request<T>(path, {
    method: "POST",
    body: body == null ? undefined : JSON.stringify(body),
    signal,
  });
}

async function patch<T>(path: string, body?: unknown, signal?: AbortSignal): Promise<T> {
  return request<T>(path, {
    method: "PATCH",
    body: body == null ? undefined : JSON.stringify(body),
    signal,
  });
}

async function put<T>(path: string, body?: unknown, signal?: AbortSignal): Promise<T> {
  return request<T>(path, {
    method: "PUT",
    body: body == null ? undefined : JSON.stringify(body),
    signal,
  });
}

async function del<T>(path: string, signal?: AbortSignal): Promise<T> {
  return request<T>(path, { method: "DELETE", signal });
}

// Some routes live directly under `/api/` (not `/api/dashboard/`) — e.g. /api/options.
async function rootRequest<T>(path: string, signal?: AbortSignal): Promise<T> {
  const token = tokenStore.get();
  const headers: Record<string, string> = { Accept: "application/json" };
  if (token) headers.Authorization = `Bearer ${token}`;
  const res = await fetch(resolveDashboardUrl(path), { credentials: "include", signal, headers });
  if (!res.ok) {
    const body = await res.text().catch(() => "");
    throw new ApiError(res.status, res.statusText, body);
  }
  if (res.status === 204) return undefined as T;
  const text = await res.text();
  return text ? (JSON.parse(text) as T) : (undefined as T);
}

// ===== Reads =====

export type JobRequestTarget = string | { id: string; body: JobRequestOverride };

export type WorkerRunPath = "time-tickers" | "cron-occurrences";
export interface WorkerRun {
  runId: string;
  startedAtUtc: string;
  state: string;
  detail?: string;
  request?: string;
  previousRunId?: string;
  retryCount: number;
  retryBudget: number;
  retryCountReported: boolean;
  resolvedBy?: string;
  scheduledRetries?: { attempt: number; delaySeconds: number; scheduledAtUtc: string }[];
}

export const dashboardApi = {
  workerRuns: (kind: WorkerRunPath, id: string, before: string | null, signal?: AbortSignal) =>
    get<WorkerRun[]>(`/${kind}/${id}/runs${before ? "?before=" + before : ""}`, signal),
  resolveWorkerRun: (kind: WorkerRunPath, id: string, run: string, note: string) =>
    post<void>(`/${kind}/${id}/runs/${run}/resolve`, { note }),
  getIntegrations: (signal?: AbortSignal) => get<IntegrationSnapshot>("/integrations", signal),
  saveIntegrations: (body: IntegrationConfiguration) => put<void>("/integrations", body),
  previewIntegration: (provider: string, payloadTemplate: string | null, messageKind = "job_alert", monitorKind = "long_running") =>
    post<import("./integration-types").IntegrationPreviewResponse>("/integrations/preview", { provider, payloadTemplate, messageKind, monitorKind }),
  testIntegration: (id: string) => post<IntegrationDeliveryStatus>(`/integrations/destinations/${id}/test`),
  // Scheduler options (root-level under /api/, not /api/dashboard/)
  getOptions: (signal?: AbortSignal) =>
    rootRequest<DashboardOptionsResponse>("/api/options", signal),

  // Offline license status (root-level under /api/, not /api/dashboard/)
  getLicense: (signal?: AbortSignal) =>
    rootRequest<LicenseResponse>("/api/license", signal),

  // Time tickers
  queryTimeTickers: (f: TimeTickerQueryFilter, signal?: AbortSignal) =>
    post<PaginationResult<TimeTickerFlatDto>>("/time-tickers/query", f, signal),
  getTimeTicker: (id: string, signal?: AbortSignal) =>
    get<TimeTickerFlatDto>(`/time-tickers/${id}`, signal),
  getTimeTickerChildren: (id: string, signal?: AbortSignal) =>
    get<TimeTickerFlatDto[]>(`/time-tickers/${id}/children`, signal),
  getTimeTickerRequest: (id: string, signal?: AbortSignal) =>
    get<TickerRequestPayloadResponse>(`/time-tickers/${id}/request`, signal),
  getTimeTickerResult: (id: string, signal?: AbortSignal) =>
    get<TickerResultPayloadResponse>(`/time-tickers/${id}/result`, signal),

  // Cron tickers
  queryCronTickers: (f: CronTickerQueryFilter, signal?: AbortSignal) =>
    post<PaginationResult<CronTickerFlatDto>>("/cron-tickers/query", f, signal),
  getCronTicker: (id: string, signal?: AbortSignal) =>
    get<CronTickerFlatDto>(`/cron-tickers/${id}`, signal),

  // Cron occurrences
  queryCronOccurrences: (
    cronTickerId: string,
    f: CronOccurrenceQueryFilter,
    signal?: AbortSignal
  ) =>
    post<PaginationResult<CronOccurrenceFlatDto>>(
      `/cron-occurrences/${cronTickerId}/query`,
      f,
      signal
    ),
  getCronOccurrence: (id: string, signal?: AbortSignal) =>
    get<CronOccurrenceFlatDto>(`/cron-occurrences/${id}`, signal),
  getCronTickerRequest: (id: string, signal?: AbortSignal) =>
    get<TickerRequestPayloadResponse>(`/cron-tickers/${id}/request`, signal),
  getCronOccurrenceRequest: (id: string, signal?: AbortSignal) =>
    get<TickerRequestPayloadResponse>(`/cron-occurrences/${id}/request`, signal),
  getCronOccurrenceResult: (id: string, signal?: AbortSignal) =>
    get<TickerResultPayloadResponse>(`/cron-occurrences/${id}/result`, signal),

  // Executions
  queryExecutions: (f: ExecutionQueryFilter, signal?: AbortSignal) =>
    post<PaginationResult<ExecutionFlatDto>>("/executions/query", f, signal),

  // Stats
  getOverallStatuses: (signal?: AbortSignal) =>
    get<StatusCount[]>("/stats/overall-statuses", signal),
  getNodeJobs: (signal?: AbortSignal) =>
    get<NodeJobCount[]>("/stats/node-jobs", signal),

  // Overview
  getUpcoming: (count = 10, signal?: AbortSignal) =>
    get<TimeTickerFlatDto[]>(`/overview/upcoming?count=${count}`, signal),
  getRecentActivity: (count = 10, signal?: AbortSignal) =>
    get<ExecutionFlatDto[]>(`/overview/recent-activity?count=${count}`, signal),

  // Nodes / Functions
  getCluster: (signal?: AbortSignal) => get<DashboardCluster>("/cluster", signal),
  getWorkerFunctions: (name: string, signal?: AbortSignal) =>
    get<string[]>(`/cluster/worker-functions?name=${encodeURIComponent(name)}`, signal),
  getNodes: (signal?: AbortSignal) => get<NodeDto[]>("/nodes", signal),
  getNodeFunctions: (nodeName: string, signal?: AbortSignal) =>
    get<FunctionInfoDto[]>(
      `/nodes/${encodeURIComponent(nodeName)}/functions`,
      signal
    ),
  getAllFunctions: (signal?: AbortSignal) =>
    get<FunctionInfoDto[]>("/functions", signal),

  // Scripts: jobs written in the dashboard (optional TickerQ.Scripting package). Reads answer 200 with
  // `available: false` when the package is missing; writes send `expectedVersion` and answer 409 when stale.
  getScripts: (signal?: AbortSignal) => get<ScriptListResponse>("/scripts", signal),
  getScript: (id: string, signal?: AbortSignal) => get<ScriptDetail>(`/scripts/${id}`, signal),
  createScript: (name: string, draft?: ScriptDraft | null) =>
    post<ScriptDetail>("/scripts", { name, draft: draft ?? undefined }),
  saveScriptDraft: (id: string, draft: ScriptDraft, expectedVersion: number) =>
    put<ScriptDetail>(`/scripts/${id}/draft`, { draft, expectedVersion }),
  validateScript: (draft: ScriptDraft, signal?: AbortSignal) =>
    post<ScriptValidationResult>("/scripts/validate", draft, signal),
  publishScript: (id: string, expectedVersion: number) =>
    post<ScriptDetail>(`/scripts/${id}/publish`, { expectedVersion }),
  restoreScriptVersion: (id: string, versionNumber: number, expectedVersion: number) =>
    post<ScriptDetail>(`/scripts/${id}/restore`, { versionNumber, expectedVersion }),
  setScriptEnabled: (id: string, enabled: boolean, expectedVersion: number) =>
    put<ScriptDetail>(`/scripts/${id}/enabled`, { enabled, expectedVersion }),
  deleteScript: (id: string) => del<void>(`/scripts/${id}`),
  testRunScript: (id: string, body: ScriptTestRunRequest) =>
    post<ScriptTestRunResult>(`/scripts/${id}/test-run`, body),
  getScriptLibraries: (signal?: AbortSignal) => get<ScriptLibraryListResponse>("/scripts/libraries", signal),
  getScriptLibrary: (id: string, signal?: AbortSignal) => get<ScriptLibraryDetail>(`/scripts/libraries/${id}`, signal),
  validateScriptLibrary: (input: ScriptLibraryInput, signal?: AbortSignal) =>
    post<ScriptLibraryValidationResult>("/scripts/libraries/validate", input, signal),
  addScriptLibrary: (input: ScriptLibraryInput) => post<ScriptLibraryDetail>("/scripts/libraries", input),
  deleteScriptLibrary: (id: string) => del<void>(`/scripts/libraries/${id}`),

  // Reusable templates and non-executable time-ticker drafts
  getDefinitions: (
    kind?: SavedTickerDefinitionKind,
    target?: SavedTickerDefinitionTarget,
    signal?: AbortSignal
  ) => {
    const query = new URLSearchParams();
    if (kind) query.set("kind", kind);
    if (target) query.set("target", target);
    const suffix = query.size > 0 ? `?${query.toString()}` : "";
    return get<SavedTickerDefinition[]>(`/definitions${suffix}`, signal);
  },
  getDefinition: (id: string, signal?: AbortSignal) =>
    get<SavedTickerDefinition>(`/definitions/${id}`, signal),

  getSchedulePolicies: (signal?: AbortSignal) =>
    get<SchedulePolicy[]>("/schedule-policies", signal),
  getScheduleDateProviders: (signal?: AbortSignal) =>
    get<ScheduleDateProviders>("/schedule-policies/date-providers", signal),
  getSchedulePolicy: (id: string, signal?: AbortSignal) =>
    get<SchedulePolicy>(`/schedule-policies/${id}`, signal),
  previewSchedulePolicy: (id: string, body: { expression: string; fromUtc: string; count: number; timeZoneId?: string | null }, signal?: AbortSignal) =>
    post<SchedulePolicyPreviewItem[]>(`/schedule-policies/${id}/preview`, body, signal),
  getSchedulePolicyUsage: (id: string, signal?: AbortSignal) =>
    get<SchedulePolicyUsage>(`/schedule-policies/${id}/usage`, signal),

  // Promises (declared in code; the dashboard checks, fixes, dismisses and tunes them)
  getPromises: (signal?: AbortSignal) =>
    get<PromiseSnapshot[]>("/promises", signal),
  getPromiseAnalytics: (id: string | null, days: number, offsetMinutes: number, signal?: AbortSignal) =>
    get<PromiseAnalytics[]>(`/promises/${id ? `${encodeURIComponent(id)}/` : ""}analytics?days=${days}&offsetMinutes=${offsetMinutes}`, signal),
  getPromiseJobs: (id: string, signal?: AbortSignal) =>
    get<PromiseJobList>(`/promises/${encodeURIComponent(id)}/jobs`, signal),
  checkPromise: (id: string) =>
    post<PromiseSnapshot>(`/promises/${encodeURIComponent(id)}/check`),
  updatePromiseSettings: (id: string, change: PromiseSettingsChange) =>
    put<PromiseSnapshot>(`/promises/${encodeURIComponent(id)}/settings`, change),
  fixPromiseFinding: (id: string, findingId: string) =>
    post<PromiseFixResult>(`/promises/${encodeURIComponent(id)}/findings/${encodeURIComponent(findingId)}/fix`),
  fixAllPromiseFindings: (id: string) =>
    post<PromiseFixAllResult>(`/promises/${encodeURIComponent(id)}/fix-all`),
  dismissPromiseFinding: (id: string, findingId: string, reason?: string) =>
    post<PromiseSnapshot>(`/promises/${encodeURIComponent(id)}/findings/${encodeURIComponent(findingId)}/dismiss`,
      reason ? { reason } : undefined),

  // Host
  getHostStatus: (signal?: AbortSignal) =>
    get<HostStatusDto>("/host/status", signal),
  getNextTicker: (signal?: AbortSignal) =>
    get<NextTickerDto>("/host/next-ticker", signal),

  // Graphs
  getTimeTickersGraph: (
    pastDays = 7,
    futureDays = 0,
    signal?: AbortSignal
  ) =>
    get<GraphBucketDto[]>(
      `/graphs/time-tickers?pastDays=${pastDays}&futureDays=${futureDays}`,
      signal
    ),
  getCronTickersGraph: (
    pastDays = 7,
    futureDays = 0,
    signal?: AbortSignal
  ) =>
    get<GraphBucketDto[]>(
      `/graphs/cron-tickers?pastDays=${pastDays}&futureDays=${futureDays}`,
      signal
    ),
  getCronTickerGraphById: (
    cronTickerId: string,
    pastDays = 7,
    futureDays = 0,
    signal?: AbortSignal
  ) =>
    get<GraphBucketDto[]>(
      `/graphs/cron-tickers/${cronTickerId}?pastDays=${pastDays}&futureDays=${futureDays}`,
      signal
    ),
  getCronOccurrencesGraph: (cronTickerId: string, signal?: AbortSignal) =>
    get<GraphBucketDto[]>(`/graphs/cron-occurrences/${cronTickerId}`, signal),

  getTimeTickerChain: (id: string, signal?: AbortSignal) => get<TimeTickerFlatDto[]>(`/time-tickers/${id}/chain`, signal),
  getRuntimeDiagnostics: (signal?: AbortSignal) => get<RuntimeDiagnostics>("/diagnostics", signal),
  getLogBatch: (items: { tickerId: string; cursor?: string }[], signal?: AbortSignal) =>
    post<{ items: TickerLogBatchItem[] }>("/log-tail/query", { items }, signal),

  // Logs
  getLogTail: (tickerId: string, signal?: AbortSignal) =>
    get<TickerLogTailResponse>(`/log-tail/${tickerId}`, signal),

  // ===== Writes =====

  startHost: () => post<void>("/host/start"),
  stopHost: () => post<void>("/host/stop"),
  restartHost: () => post<void>("/host/restart"),

  createSchedulePolicy: (body: SaveSchedulePolicyRequest) =>
    post<SchedulePolicy>("/schedule-policies", body),
  updateSchedulePolicy: (id: string, version: number, body: SaveSchedulePolicyRequest) =>
    put<SchedulePolicy>(`/schedule-policies/${id}`, { ...body, version }),
  deleteSchedulePolicy: (id: string, version: number) =>
    del<void>(`/schedule-policies/${id}?version=${version}`),

  createDefinition: (body: SaveTickerDefinitionRequest) =>
    post<SavedTickerDefinition>("/definitions", body),
  updateDefinition: (id: string, body: UpdateTickerDefinitionRequest) =>
    put<SavedTickerDefinition>(`/definitions/${id}`, body),
  deleteDefinition: (id: string, version: number) => del<void>(`/definitions/${id}?version=${version}`),
  saveTimeTickerAsTemplate: (id: string, body: SaveExistingTickerDefinitionRequest) =>
    post<SavedTickerDefinition>(`/definitions/from-time-ticker/${id}`, body),
  saveCronTickerAsTemplate: (id: string, body: SaveExistingTickerDefinitionRequest) =>
    post<SavedTickerDefinition>(`/definitions/from-cron-ticker/${id}`, body),
  activateDraft: (id: string, version: number, executionTime?: string | null) =>
    post<AddTimeTickerChainResponse>(`/definitions/${id}/activate`, { version, executionTime }),

  cancelTicker: ({ id, type, running }: CancelTickerCommand) =>
    post<CancellationResponse>(
      `/${type === "TimeTicker" ? "time-tickers" : "cron-occurrences"}/${id}/${running ? "request-cancellation" : "cancel"}`
    ),

  addTimeTicker: (body: AddTimeTickerRequest) =>
    post<AddTickerResponse>("/time-tickers", body),
  deleteTimeTicker: (id: string) => del<void>(`/time-tickers/${id}`),
  setChainDeleteBehavior: (id: string, deleteBehavior: ChainDeleteBehavior) =>
    patch<void>(`/time-tickers/${id}/delete-behavior`, { deleteBehavior }),
  bulkDeleteTimeTickers: (ids: string[]) =>
    post<BulkActionResponse>("/time-tickers/bulk-delete", { ids }),
  bulkDeleteCronTickers: (ids: string[]) =>
    post<BulkActionResponse>("/cron-tickers/bulk-delete", { ids }),
  bulkCancelTickers: (ids: string[]) =>
    post<BulkActionResponse>("/tickers/bulk-cancel", { ids }),
  bulkRetryExecutions: (items: BulkRetryItem[]) =>
    post<BulkActionResponse>("/executions/bulk-retry", { items }),
  runTimeTicker: (id: string, body?: JobRequestOverride) => post<void>(`/time-tickers/${id}/run`, body),
  retryTimeTickerFromHere: (id: string, body?: JobRequestOverride) =>
    post<AddTickerResponse>(`/time-tickers/${id}/retry-from-here`, body),
  testRunFunction: (body: TestRunRequest) =>
    post<TestRunResponse>("/functions/test-run", body),
  testRunChain: (body: AddTimeTickerChainRequest) =>
    post<TestRunChainResponse>("/functions/test-run-chain", body),
  getTestRunChain: (id: string, signal?: AbortSignal) =>
    get<TestRunChainResponse>(`/functions/test-run-chain/${id}`, signal),
  duplicateTimeTicker: (id: string, body?: DuplicateTimeTickerRequest) =>
    post<AddTickerResponse>(`/time-tickers/${id}/duplicate`, body),
  updateTimeTicker: (id: string, body: UpdateTimeTickerRequest) =>
    patch<void>(`/time-tickers/${id}`, body),
  addTimeTickerChain: (body: AddTimeTickerChainRequest) =>
    post<AddTimeTickerChainResponse>("/time-tickers/chain", body),
  replaceTimeTickerChain: (rootId: string, body: AddTimeTickerChainRequest) =>
    put<AddTimeTickerChainResponse>(`/time-tickers/chain/${rootId}`, body),

  addCronTicker: (body: AddCronTickerRequest) =>
    post<AddTickerResponse>("/cron-tickers", body),
  updateCronTicker: (id: string, body: UpdateCronTickerRequest) =>
    patch<void>(`/cron-tickers/${id}`, body),
  toggleCronTicker: (id: string, body: ToggleCronTickerBody) =>
    post<void>(`/cron-tickers/${id}/toggle`, body),
  runCronTicker: (id: string) => post<void>(`/cron-tickers/${id}/run`),
  rerunCronOccurrence: (id: string, body?: JobRequestOverride) => post<void>(`/cron-occurrences/${id}/run`, body),
  deleteCronTicker: (id: string) => del<void>(`/cron-tickers/${id}`),

  deleteCronOccurrence: (id: string) => del<void>(`/cron-occurrences/${id}`),
};

export { ApiError };
