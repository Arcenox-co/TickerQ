import { useState } from "react";
import type { UseMutationResult } from "@tanstack/react-query";
import { Loader2, Play, TestTube2 } from "lucide-react";

import { LogsPanel } from "@/components/cron/LogsPanel";
import { StatusBadge } from "@/components/cron/StatusBadges";
import { Button } from "@/components/ui/button";
import { Dialog, DialogContent, DialogDescription, DialogHeader, DialogTitle } from "@/components/ui/dialog";
import { Input } from "@/components/ui/input";
import { Label } from "@/components/ui/label";
import { Textarea } from "@/components/ui/textarea";
import { scriptRequestPayload } from "@/lib/script-request-fields";
import { encodeRequestPayload } from "@/lib/request-payload";
import { prettyJson, requestPayloadError } from "@/lib/scripts";
import type { ScriptCapabilities, ScriptDraft, ScriptTestRunRequest, ScriptTestRunResult } from "@/services/script-types";
import { Notice } from "./script-ui";

// The app registers React Query's default error type as unknown (see lib/query-client.ts).
type TestRun = UseMutationResult<ScriptTestRunResult, unknown, ScriptTestRunRequest>;

/**
 * Runs the draft as it is in the editor, saved or not, with an optional request payload. The result shows the status,
 * the returned JSON and the execution's log tail.
 */
export function ScriptTestRunDialog({ open, onOpenChange, scriptName, draft, capabilities, run }: {
  open: boolean;
  onOpenChange: (open: boolean) => void;
  scriptName: string;
  draft: ScriptDraft;
  capabilities: ScriptCapabilities | null;
  run: TestRun;
}) {
  return (
    <Dialog open={open} onOpenChange={next => { if (!next && run.isPending) return; onOpenChange(next); if (!next) run.reset(); }}>
      <DialogContent className="max-h-[calc(100dvh-2rem)] overflow-y-auto sm:max-w-2xl">
        <DialogHeader>
          <DialogTitle className="flex items-center gap-2 text-base">
            <TestTube2 className="size-4 text-primary" aria-hidden /> Test run
          </DialogTitle>
          <DialogDescription className="text-xs leading-relaxed">
            Runs <span className="font-mono text-foreground">{scriptName}</span> as it is in the editor, without saving or
            scheduling anything. The script really executes and may change data or call other systems.
          </DialogDescription>
        </DialogHeader>
        {/* Mounted per open, so the request starts fresh each time. */}
        <TestRunBody scriptName={scriptName} draft={draft} capabilities={capabilities} run={run} onClose={() => onOpenChange(false)} />
      </DialogContent>
    </Dialog>
  );
}

function TestRunBody({ scriptName, draft, capabilities, run, onClose }: {
  scriptName: string;
  draft: ScriptDraft;
  capabilities: ScriptCapabilities | null;
  run: TestRun;
  onClose: () => void;
}) {
  const [request, setRequest] = useState(() => scriptRequestPayload(draft.requestSchemaJson));
  const [timeout, setTimeoutSeconds] = useState<number | null>(null);
  const requestError = requestPayloadError(request);
  const timeoutError = timeout != null && (!Number.isInteger(timeout) || timeout < 1) ? "Use a whole number of seconds, at least 1." : null;
  const result = run.data ?? null;
  const output = prettyJson(result?.resultJson);

  function start() {
    if (requestError || timeoutError || run.isPending) return;
    run.mutate({ draft, request: encodeRequestPayload(request), timeoutSeconds: timeout });
  }

  return (
    <div className="space-y-4">
      <div className="grid gap-3 sm:grid-cols-[1fr_8rem]">
        <div className="space-y-1">
          <Label htmlFor="test-run-request" className="text-xs">Request <span className="text-muted-foreground">(JSON{draft.requestRequired ? ", required" : ", optional"})</span></Label>
          <Textarea id="test-run-request" value={request} rows={5} spellCheck={false} disabled={run.isPending}
            placeholder={draft.requestRequired ? "The script requires a request payload." : "{ }"}
            className="font-mono text-[11px]" aria-invalid={!!requestError} onChange={e => setRequest(e.target.value)} />
          {requestError && <p className="text-[11px] text-status-error">{requestError}</p>}
        </div>
        <div className="space-y-1">
          <Label htmlFor="test-run-timeout" className="text-xs">Timeout (s)</Label>
          <Input id="test-run-timeout" type="number" min={1} step={1} value={timeout ?? ""} disabled={run.isPending}
            placeholder={String(draft.timeoutSeconds ?? capabilities?.defaultTimeoutSeconds ?? "")} className="h-8 text-xs tabular-nums"
            aria-invalid={!!timeoutError} onChange={e => setTimeoutSeconds(e.target.value === "" ? null : Number(e.target.value))} />
          {timeoutError && <p className="text-[11px] text-status-error">{timeoutError}</p>}
        </div>
      </div>

      {run.isPending && (
        <div className="flex min-h-28 flex-col items-center justify-center gap-3 rounded-lg border border-border bg-card text-sm text-muted-foreground">
          <Loader2 className="size-5 animate-spin text-primary" aria-hidden />
          Running the draft…
        </div>
      )}

      {!run.isPending && result && (
        <div className="space-y-3">
          <div className="flex items-center justify-between rounded-lg border border-border bg-card px-3 py-2">
            <StatusBadge status={result.status} />
            <span className="text-xs tabular-nums text-muted-foreground">{result.elapsedMilliseconds.toLocaleString()} ms</span>
          </div>
          {result.error && !result.success && <Notice tone="error">{result.error}</Notice>}
          {output && (
            <div className="overflow-hidden rounded-lg border border-border bg-card">
              <div className="border-b border-border px-3 py-1.5 text-[11px] font-medium text-muted-foreground">Result</div>
              <pre className="max-h-56 overflow-auto whitespace-pre-wrap break-words p-3 font-mono text-[11px]">{output}</pre>
            </div>
          )}
          <LogsPanel functionName={scriptName} status={result.status} tickerId={result.executionId} exceptionMessage={result.error} />
        </div>
      )}

      <div className="flex justify-end gap-2">
        <Button type="button" variant="outline" size="sm" disabled={run.isPending} onClick={onClose}>Close</Button>
        <Button type="button" variant="gradient" size="sm" disabled={run.isPending || !!requestError || !!timeoutError} onClick={start}>
          <Play className="size-3.5" aria-hidden /> {result ? "Run again" : "Run"}
        </Button>
      </div>
    </div>
  );
}
