import { useState } from "react";
import { ChevronDown, FileJson, FileOutput } from "lucide-react";
import {
  useCronOccurrenceRequest,
  useCronOccurrenceResult,
  useTimeTickerRequest,
  useTimeTickerResult,
} from "@/services/hooks";
import type { TickerStatus } from "@/lib/cron/status-config";
import { cn } from "@/lib/utils";

function safeAtob(b64: string): string {
  try {
    return decodeURIComponent(escape(atob(b64)));
  } catch {
    try {
      return atob(b64);
    } catch {
      return b64;
    }
  }
}

function pretty(text: string): string {
  try {
    return JSON.stringify(JSON.parse(text), null, 2);
  } catch {
    return text;
  }
}

/**
 * Collapsible read-only view of the result a successful run published with SetResult (or a
 * script's ctx.setResult): the same JSON the next chain step reads. Shown next to the request so a
 * job page tells the whole story. Only successful runs have one, so nothing is fetched otherwise.
 */
export function ResultPreview({
  kind,
  id,
  status,
}: {
  kind: "time" | "cron-occurrence";
  id: string;
  status: TickerStatus;
}) {
  const [open, setOpen] = useState(true);
  const succeeded = status === "Done" || status === "DueDone";
  const timeQ = useTimeTickerResult(kind === "time" ? id : null, succeeded && open);
  const cronQ = useCronOccurrenceResult(kind === "cron-occurrence" ? id : null, succeeded && open);
  if (!succeeded) return null;

  const data = kind === "time" ? timeQ.data : cronQ.data;
  const isLoading = kind === "time" ? timeQ.isLoading : cronQ.isLoading;
  const raw = data?.payload ?? null;
  const text = raw ? pretty(safeAtob(raw)) : "";
  const metadata = data?.contractType ?? data?.mediaType ?? null;

  return (
    <div className="rounded-lg border border-border bg-card overflow-hidden">
      <button
        type="button"
        onClick={() => setOpen((o) => !o)}
        className="w-full flex items-center justify-between px-3 py-1.5 border-b border-border/50 text-[11px] text-muted-foreground"
      >
        <span className="flex min-w-0 items-center gap-1.5">
          <FileOutput className="h-3 w-3 text-primary" />
          Result payload
          {text && <span className="text-muted-foreground/50 tabular-nums">{text.length} chars</span>}
          {text && metadata && (
            <span className="min-w-0 truncate font-mono text-[9px] text-muted-foreground/50" title={metadata}>
              {metadata}
            </span>
          )}
        </span>
        <ChevronDown className={cn("h-3 w-3 shrink-0 transition-transform", !open && "-rotate-90")} />
      </button>
      {open && (
        <div className="p-2">
          {isLoading ? (
            <p className="px-1 text-[11px] text-muted-foreground/60">Loading…</p>
          ) : text ? (
            <pre className="font-mono text-[11px] leading-[18px] max-h-[180px] overflow-auto scrollbar-thin whitespace-pre-wrap break-all text-foreground/80">
              {text}
            </pre>
          ) : (
            <p className="px-1 text-[11px] text-muted-foreground/60">No result was published.</p>
          )}
        </div>
      )}
    </div>
  );
}

/**
 * Collapsible read-only view of a ticker/occurrence request payload. The API
 * returns the payload as a raw JSON string; safeAtob keeps compatibility with
 * rows written by older clients that stored it base64-encoded.
 */
export function PayloadPreview({
  kind,
  id,
}: {
  kind: "time" | "cron-occurrence";
  id: string;
}) {
  const [open, setOpen] = useState(true);
  const timeQ = useTimeTickerRequest(kind === "time" ? id : null, open);
  const cronQ = useCronOccurrenceRequest(kind === "cron-occurrence" ? id : null, open);

  const data = kind === "time" ? timeQ.data : cronQ.data;
  const isLoading = kind === "time" ? timeQ.isLoading : cronQ.isLoading;
  const raw = data?.payload ?? null;
  const text = raw ? safeAtob(raw) : "";

  return (
    <div className="rounded-lg border border-border bg-card overflow-hidden">
      <button
        type="button"
        onClick={() => setOpen((o) => !o)}
        className="w-full flex items-center justify-between px-3 py-1.5 border-b border-border/50 text-[11px] text-muted-foreground"
      >
        <span className="flex items-center gap-1.5">
          <FileJson className="h-3 w-3 text-primary" />
          Request payload
          {text && <span className="text-muted-foreground/50 tabular-nums">{text.length} chars</span>}
        </span>
        <ChevronDown className={cn("h-3 w-3 transition-transform", !open && "-rotate-90")} />
      </button>
      {open && (
        <div className="p-2">
          {isLoading ? (
            <p className="px-1 text-[11px] text-muted-foreground/60">Loading…</p>
          ) : text ? (
            <pre className="font-mono text-[11px] leading-[18px] max-h-[180px] overflow-auto scrollbar-thin whitespace-pre-wrap break-all text-foreground/80">
              {text}
            </pre>
          ) : (
            <p className="px-1 text-[11px] text-muted-foreground/60">No payload.</p>
          )}
        </div>
      )}
    </div>
  );
}
