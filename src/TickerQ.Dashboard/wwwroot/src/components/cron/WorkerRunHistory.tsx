import { useState } from "react";
import { useInfiniteQuery, useMutation } from "@tanstack/react-query";
import { History } from "lucide-react";
import { Button } from "@/components/ui/button";
import { useTimezone } from "@/lib/timezone";
import { formatAbsolute } from "@/lib/cron/format";
import { isReadOnly } from "@/lib/runtime-config";
import { dashboardApi, type WorkerRunPath } from "@/services/dashboard-api";

function showRequest(payload: string) {
  const text = new TextDecoder().decode(Uint8Array.from(atob(payload), char => char.charCodeAt(0)));
  try { return JSON.stringify(JSON.parse(text), null, 2); } catch { return text; }
}

export function WorkerRunHistory({ kind, id }: { kind: WorkerRunPath; id: string }) {
  const { timezone } = useTimezone();
  const [open, setOpen] = useState(false);
  const [note, setNote] = useState("");
  const history = useInfiniteQuery({
    queryKey: ["worker-runs", kind, id],
    initialPageParam: null as string | null,
    queryFn: ({ pageParam, signal }) => dashboardApi.workerRuns(kind, id, pageParam, signal),
    getNextPageParam: page => page.at(-1)?.previousRunId ? page.at(-1)?.runId : undefined,
    enabled: open,
    refetchInterval: open ? 5000 : false,
  });
  const resolve = useMutation({
    mutationFn: (run: string) => dashboardApi.resolveWorkerRun(kind, id, run, note.trim()),
    onSuccess: () => { setNote(""); void history.refetch(); },
  });
  const runs = history.data?.pages.flat() ?? [];
  return (
    <details className="rounded-lg border border-border bg-card text-xs" onToggle={event => setOpen(event.currentTarget.open)}>
      <summary className="cursor-pointer px-3 py-2 font-medium">
        <History className="mr-1 inline size-3.5 text-primary" /> Worker run history
      </summary>
      <div className="divide-y divide-border px-3">
        {history.isError ? <p role="alert">Could not load run history.</p> :
          !runs.length && <p className="py-2 text-muted-foreground">{history.isPending ? "Loading…" : "No recorded runs."}</p>}
        {runs.map(run => (
          <details key={run.runId} className="py-2">
            <summary className="cursor-pointer">
              {formatAbsolute(run.startedAtUtc, timezone)} · {run.state === "OutcomeUnknown" ? "Outcome unknown" : run.state}
              {run.retryCount > 0 && ` · ${run.retryCount}/${run.retryBudget} retries`}
            </summary>
            <div className="space-y-2 pt-2">
              <p className="break-all font-mono text-muted-foreground">{run.runId}</p>
              {run.scheduledRetries?.map(retry => (
                <p key={retry.attempt}>Retry {retry.attempt} scheduled at {formatAbsolute(retry.scheduledAtUtc, timezone)} with a {retry.delaySeconds}s delay</p>
              ))}
              {!run.retryCountReported && run.retryBudget > 0 && ["Done", "Cancelled", "Failed"].includes(run.state) &&
                <p className="text-muted-foreground">The worker did not report a final retry count.</p>}
              {run.detail && <p className="break-words">{run.detail}</p>}
              {run.resolvedBy && <p>Reconciled by {run.resolvedBy}</p>}
              {run.request && <pre className="max-h-44 overflow-auto whitespace-pre-wrap break-all rounded bg-muted p-2">{showRequest(run.request)}</pre>}
              {run.state === "OutcomeUnknown" && !isReadOnly() && (
                <form className="space-y-2" onSubmit={event => { event.preventDefault(); resolve.mutate(run.runId); }}>
                  <label className="block">What did you verify in the downstream system?
                    <textarea className="mt-1 w-full rounded border bg-background p-2" required maxLength={2048}
                      value={note} onChange={event => setNote(event.target.value)} />
                  </label>
                  <Button size="sm" disabled={!note.trim() || resolve.isPending}>Mark reconciled</Button>
                  {resolve.isError && <p role="alert">{resolve.error.message}</p>}
                </form>
              )}
            </div>
          </details>
        ))}
        {history.hasNextPage && <Button variant="ghost" size="sm" disabled={history.isFetchingNextPage}
          onClick={() => void history.fetchNextPage()}>Older runs</Button>}
      </div>
    </details>
  );
}
