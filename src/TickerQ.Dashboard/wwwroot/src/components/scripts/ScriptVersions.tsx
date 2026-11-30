import { History, RotateCcw } from "lucide-react";

import { Badge } from "@/components/ui/badge";
import { Button } from "@/components/ui/button";
import { formatShort } from "@/lib/cron/format";
import { formatBytes, versionRows } from "@/lib/scripts";
import { useTimezone } from "@/lib/timezone";
import type { ScriptDetail } from "@/services/script-types";

/** Every published version, newest first; a version whose source is still kept can be copied back into the draft. */
export function ScriptVersions({ detail, canManage, restoring, onRestore }: {
  detail: ScriptDetail;
  canManage: boolean;
  restoring: boolean;
  onRestore: (versionNumber: number) => void;
}) {
  const { timezone } = useTimezone();
  const rows = versionRows(detail);
  if (rows.length === 0) {
    return (
      <div className="flex flex-col items-center gap-2 py-8 text-center">
        <History className="size-5 text-muted-foreground" aria-hidden />
        <p className="text-xs text-muted-foreground">Nothing published yet. Publishing the draft creates version 1.</p>
      </div>
    );
  }
  return (
    <ol className="space-y-2">
      {rows.map(version => (
        <li key={version.versionNumber} className="rounded-lg border border-border bg-card p-3 text-xs">
          <div className="flex flex-wrap items-center gap-2">
            <span className="font-mono font-semibold">v{version.versionNumber}</span>
            {version.current && <Badge className="border-transparent bg-status-healthy/10 text-status-healthy">Running</Badge>}
            <span className="flex-1" />
            {canManage && version.sourceAvailable && (
              <Button variant="outline" size="sm" className="h-7 text-[11px]" disabled={restoring} onClick={() => onRestore(version.versionNumber)}>
                <RotateCcw className="size-3" aria-hidden /> Restore to draft
              </Button>
            )}
          </div>
          <p className="mt-1.5 text-muted-foreground">
            Published {formatShort(version.publishedAtUtc, timezone)}{version.publishedBy && <> by {version.publishedBy}</>} · {formatBytes(version.sourceBytes)}
          </p>
          <p className="mt-0.5 break-all font-mono text-[10px] text-muted-foreground/70" title="Source hash">
            {version.sourceHash}
            {version.requestContractFingerprint && <> · request {version.requestContractFingerprint}</>}
          </p>
          {!version.sourceAvailable && <p className="mt-1 text-[11px] text-muted-foreground">Its source is no longer kept, so it cannot be restored.</p>}
        </li>
      ))}
    </ol>
  );
}
