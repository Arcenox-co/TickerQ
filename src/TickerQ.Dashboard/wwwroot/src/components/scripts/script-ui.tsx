import type { ReactNode } from "react";
import { CircleX, Info, TriangleAlert } from "lucide-react";

import { Badge } from "@/components/ui/badge";
import { cn } from "@/lib/utils";
import { diagnosticLocation, scriptStateBadges, type ScriptStateTone } from "@/lib/scripts";
import type { ScriptDiagnostic, ScriptDiagnosticSeverity, ScriptSummary } from "@/services/script-types";

const TONES: Record<ScriptStateTone, string> = {
  muted: "bg-muted text-muted-foreground",
  healthy: "bg-status-healthy/10 text-status-healthy",
  warning: "bg-status-warning/10 text-status-warning",
  cancelled: "bg-status-cancelled/10 text-status-cancelled",
  error: "bg-status-error/10 text-status-error",
};

/** Draft / Published vN, then Unpublished changes, Disabled and Invalid draft when they apply. */
export function ScriptStateBadges({ summary, className }: { summary: ScriptSummary; className?: string }) {
  return (
    <span className={cn("inline-flex flex-wrap gap-1", className)}>
      {scriptStateBadges(summary).map(badge => (
        <Badge key={badge.label} className={cn("whitespace-nowrap border-transparent", TONES[badge.tone])}>{badge.label}</Badge>
      ))}
    </span>
  );
}

const SEVERITIES: Record<ScriptDiagnosticSeverity, { Icon: typeof Info; className: string }> = {
  Error: { Icon: CircleX, className: "text-status-error" },
  Warning: { Icon: TriangleAlert, className: "text-status-warning" },
  Info: { Icon: Info, className: "text-status-info" },
};

/** The server's diagnostics as a list: severity, position, code and message. */
export function DiagnosticsList({ diagnostics, className }: { diagnostics: readonly ScriptDiagnostic[]; className?: string }) {
  if (diagnostics.length === 0) return null;
  return (
    <ul className={cn("divide-y divide-border/60 text-xs", className)}>
      {diagnostics.map((diagnostic, index) => {
        const { Icon, className: tone } = SEVERITIES[diagnostic.severity] ?? SEVERITIES.Error;
        const where = diagnosticLocation(diagnostic);
        return (
          <li key={`${diagnostic.code}-${index}`} className="flex items-start gap-2 px-3 py-1.5">
            <Icon aria-label={diagnostic.severity} className={cn("mt-0.5 size-3.5 shrink-0", tone)} />
            <span className="min-w-0 flex-1 break-words">
              {where && <span className="mr-1.5 tabular-nums text-muted-foreground">{where}</span>}
              {diagnostic.message}
              {diagnostic.code && <span className="ml-1.5 font-mono text-[10px] text-muted-foreground/70">{diagnostic.code}</span>}
            </span>
          </li>
        );
      })}
    </ul>
  );
}

export function Notice({ tone, children, className }: { tone: "error" | "warn" | "info" | "success"; children: ReactNode; className?: string }) {
  const tones = {
    error: "border-status-error/30 bg-status-error/5 text-status-error",
    warn: "border-status-warning/30 bg-status-warning/5 text-status-warning",
    info: "border-border bg-muted/40 text-muted-foreground",
    success: "border-status-healthy/30 bg-status-healthy/5 text-status-healthy",
  };
  return (
    <div role={tone === "error" ? "alert" : undefined} className={cn("rounded-md border px-3 py-2 text-xs leading-relaxed", tones[tone], className)}>
      {children}
    </div>
  );
}
