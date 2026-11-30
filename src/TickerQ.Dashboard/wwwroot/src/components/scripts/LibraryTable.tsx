import { Trash2 } from "lucide-react";

import { DataCard } from "@/components/cron/PageHeader";
import { TableRowsSkeleton } from "@/components/cron/TableRowsSkeleton";
import { Badge } from "@/components/ui/badge";
import { Button } from "@/components/ui/button";
import { formatShort } from "@/lib/cron/format";
import { canDeleteLibrary, formatBytes, libraryUsageLabel } from "@/lib/scripts";
import { useTimezone } from "@/lib/timezone";
import type { ScriptLibrarySummary } from "@/services/script-types";

const COLUMNS = 7;
const SHOWN_GLOBALS = 6;

/** Every library: what it exposes, how big it is and which scripts use it. Only unused libraries can be deleted. */
export function LibraryTable({ libraries, loading, canManage, deletingId, onDelete }: {
  libraries: ScriptLibrarySummary[];
  loading?: boolean;
  canManage: boolean;
  deletingId?: string | null;
  onDelete: (library: ScriptLibrarySummary) => void;
}) {
  const { timezone } = useTimezone();
  const rows = [...libraries].sort((a, b) => a.name.localeCompare(b.name));

  return (
    <DataCard className="overflow-hidden">
      <div className="overflow-x-auto">
        <table className="w-full text-xs">
          <thead className="bg-muted/30 text-left text-[11px] text-muted-foreground">
            <tr className="border-b">
              <th className="px-4 py-2 font-medium">Library</th>
              <th className="px-3 py-2 font-medium">Version</th>
              <th className="px-3 py-2 font-medium">Globals</th>
              <th className="px-3 py-2 text-right font-medium">Size</th>
              <th className="px-3 py-2 font-medium">Used by</th>
              <th className="px-3 py-2 font-medium">Added</th>
              <th className="w-10"><span className="sr-only">Actions</span></th>
            </tr>
          </thead>
          <tbody>
            {loading && <TableRowsSkeleton rows={3} cols={COLUMNS} />}
            {!loading && rows.map(library => {
              const deletable = canManage && canDeleteLibrary(library);
              return (
                <tr key={library.id} className="border-b last:border-b-0">
                  <td className="px-4 py-2.5">
                    <span className="font-mono font-medium">{library.name}</span>
                    {library.description && <p className="mt-0.5 max-w-md truncate text-muted-foreground" title={library.description}>{library.description}</p>}
                  </td>
                  <td className="px-3 py-2.5 font-mono">{library.libraryVersion || <span className="text-muted-foreground">—</span>}</td>
                  <td className="px-3 py-2.5">
                    {library.globals.length > 0
                      ? <span className="flex flex-wrap gap-1" title={library.globals.join(", ")}>
                        {library.globals.slice(0, SHOWN_GLOBALS).map(name => <Badge key={name} variant="outline" className="font-mono text-[10px]">{name}</Badge>)}
                        {library.globals.length > SHOWN_GLOBALS && <span className="text-muted-foreground">+{library.globals.length - SHOWN_GLOBALS}</span>}
                      </span>
                      : <span className="text-muted-foreground">—</span>}
                  </td>
                  <td className="px-3 py-2.5 text-right tabular-nums">{formatBytes(library.sourceBytes)}</td>
                  <td className="px-3 py-2.5" title={library.usedBy.join(", ") || undefined}>
                    <span className={library.usedBy.length > 0 ? "text-foreground" : "text-muted-foreground"}>{libraryUsageLabel(library.usedBy)}</span>
                    {library.usedBy.length > 0 && <span className="block max-w-xs truncate font-mono text-[10px] text-muted-foreground">{library.usedBy.join(", ")}</span>}
                  </td>
                  <td className="whitespace-nowrap px-3 py-2.5">
                    <span className="tabular-nums">{formatShort(library.addedAtUtc, timezone)}</span>
                    {library.addedBy && <span className="block text-muted-foreground">by {library.addedBy}</span>}
                  </td>
                  <td className="px-2 py-2.5 text-right">
                    {canManage && (
                      <Button variant="ghost" size="icon-sm" disabled={!deletable || deletingId === library.id}
                        aria-label={`Delete ${library.name}`}
                        title={deletable ? "Delete library" : "Remove it from the scripts that use it first"}
                        className="text-muted-foreground hover:text-status-error" onClick={() => onDelete(library)}>
                        <Trash2 className="size-3.5" aria-hidden />
                      </Button>
                    )}
                  </td>
                </tr>
              );
            })}
            {!loading && rows.length === 0 && (
              <tr>
                <td colSpan={COLUMNS} className="px-4 py-8 text-center text-muted-foreground">
                  No libraries yet. Add one to share helpers between scripts.
                </td>
              </tr>
            )}
          </tbody>
        </table>
      </div>
    </DataCard>
  );
}
