import { useState } from "react";
import { ChevronRight, Search } from "lucide-react";

import { DataCard } from "@/components/cron/PageHeader";
import { TableRowsSkeleton } from "@/components/cron/TableRowsSkeleton";
import { Badge } from "@/components/ui/badge";
import { Input } from "@/components/ui/input";
import { formatShort } from "@/lib/cron/format";
import { filterScripts } from "@/lib/scripts";
import { useTimezone } from "@/lib/timezone";
import type { ScriptSummary } from "@/services/script-types";
import { ScriptStateBadges } from "./script-ui";

const COLUMNS = 5;

/** Every script in one table; a row opens its editor. */
export function ScriptTable({ scripts, loading, onOpen }: {
  scripts: ScriptSummary[];
  loading?: boolean;
  onOpen: (script: ScriptSummary) => void;
}) {
  const { timezone } = useTimezone();
  const [search, setSearch] = useState("");
  const rows = filterScripts(scripts, search);

  return (
    <DataCard className="overflow-hidden">
      <div className="flex flex-wrap items-center gap-2 border-b px-4 py-2.5">
        <div className="relative w-full max-w-xs">
          <Search className="absolute left-2.5 top-1/2 size-3.5 -translate-y-1/2 text-muted-foreground" aria-hidden />
          <Input value={search} placeholder="Search name, description or library" aria-label="Search scripts" className="h-8 pl-8 text-xs"
            onChange={e => setSearch(e.target.value)} />
        </div>
      </div>

      <div className="overflow-x-auto">
        <table className="w-full text-xs">
          <thead className="bg-muted/30 text-left text-[11px] text-muted-foreground">
            <tr className="border-b">
              <th className="px-4 py-2 font-medium">Script</th>
              <th className="px-3 py-2 font-medium">State</th>
              <th className="px-3 py-2 font-medium">Libraries</th>
              <th className="px-3 py-2 font-medium">Updated</th>
              <th className="w-8"><span className="sr-only">Open</span></th>
            </tr>
          </thead>
          <tbody>
            {loading && <TableRowsSkeleton rows={4} cols={COLUMNS} />}
            {!loading && rows.map(script => (
              <tr key={script.id} onClick={() => onOpen(script)} className="cursor-pointer border-b last:border-b-0 hover:bg-muted/40">
                <td className="px-4 py-2.5">
                  <button type="button" onClick={e => { e.stopPropagation(); onOpen(script); }}
                    className="rounded-sm text-left font-mono font-medium hover:underline focus-visible:outline-none focus-visible:ring-2 focus-visible:ring-ring">
                    {script.name}
                  </button>
                  {script.description && <p className="mt-0.5 max-w-md truncate text-muted-foreground" title={script.description}>{script.description}</p>}
                </td>
                <td className="px-3 py-2.5"><ScriptStateBadges summary={script} /></td>
                <td className="px-3 py-2.5">
                  {script.libraries.length > 0
                    ? <span className="flex flex-wrap gap-1">
                      {script.libraries.map(name => <Badge key={name} variant="outline" className="font-mono text-[10px]">{name}</Badge>)}
                    </span>
                    : <span className="text-muted-foreground">—</span>}
                </td>
                <td className="whitespace-nowrap px-3 py-2.5">
                  <span className="tabular-nums">{formatShort(script.updatedAtUtc, timezone)}</span>
                  {script.updatedBy && <span className="block text-muted-foreground">by {script.updatedBy}</span>}
                </td>
                <td className="px-2 text-muted-foreground"><ChevronRight className="size-3.5" aria-hidden /></td>
              </tr>
            ))}
            {!loading && rows.length === 0 && (
              <tr>
                <td colSpan={COLUMNS} className="px-4 py-8 text-center text-muted-foreground">
                  {search ? "No script matches the search." : "No scripts yet. Create one to write a job in the dashboard."}
                </td>
              </tr>
            )}
          </tbody>
        </table>
      </div>
    </DataCard>
  );
}
