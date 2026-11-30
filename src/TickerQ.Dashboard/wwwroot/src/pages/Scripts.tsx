import { useState, type ReactNode } from "react";
import { FileCode2, Library, Plus } from "lucide-react";

import { ConfirmDialog } from "@/components/cron/ConfirmDialog";
import { DataCard, PageHeader } from "@/components/cron/PageHeader";
import { QueryErrorNotice } from "@/components/cron/QueryErrorNotice";
import { AddLibraryDialog } from "@/components/scripts/AddLibraryDialog";
import { LibraryTable } from "@/components/scripts/LibraryTable";
import { NewScriptDialog } from "@/components/scripts/NewScriptDialog";
import { ScriptEditorSheet } from "@/components/scripts/ScriptEditorSheet";
import { ScriptTable } from "@/components/scripts/ScriptTable";
import { Notice } from "@/components/scripts/script-ui";
import { useLibraryActions } from "@/components/scripts/use-script-actions";
import { Button } from "@/components/ui/button";
import { Tabs, TabsContent, TabsList, TabsTrigger } from "@/components/ui/tabs";
import { getRuntimeConfig, isReadOnly } from "@/lib/runtime-config";
import { useScriptLibraries, useScripts } from "@/services/hooks";
import type { ScriptCapabilities, ScriptLibrarySummary } from "@/services/script-types";

type Tab = "scripts" | "libraries";

const SETUP = `dotnet add package TickerQ.Scripting

builder.Services.AddTickerQ(options =>
{
    options.AddScripting(scripting =>
    {
        scripting.HttpAllowedHosts.Add("api.example.com"); // optional: enables ctx.http.fetch for that host
    });

    options.AddDashboard(dashboard =>
    {
        // Everyone can read scripts; say who may create, edit and publish them.
        dashboard.AllowScriptManagement(context => context.User.IsInRole("Operators"));
    });
});`;

export default function ScriptsPage() {
  const enabled = getRuntimeConfig().scriptsEnabled;
  const query = useScripts(enabled);
  const [tab, setTab] = useState<Tab>("scripts");
  const [openId, setOpenId] = useState<string | null>(null);
  const [creating, setCreating] = useState(false);
  const [addingLibrary, setAddingLibrary] = useState(false);

  const data = query.data;
  const available = enabled && (data?.available ?? true);
  const canManage = data?.canManage ?? false;
  const capabilities = data?.capabilities ?? null;
  const scripts = data?.scripts ?? [];

  const header = (
    <PageHeader title="Scripts" count={available && data ? scripts.length : undefined}
      description="Jobs written in JavaScript in the dashboard: edit, test and publish them without a deploy.">
      {available && canManage && tab === "scripts" && (
        <Button variant="gradient" size="sm" onClick={() => setCreating(true)}><Plus className="size-3.5" aria-hidden /> New script</Button>
      )}
      {available && canManage && tab === "libraries" && (
        <Button variant="gradient" size="sm" onClick={() => setAddingLibrary(true)}><Plus className="size-3.5" aria-hidden /> Add library</Button>
      )}
    </PageHeader>
  );

  if (!available) {
    return (
      <div className="mx-auto max-w-7xl space-y-4">
        {header}
        <Setup />
      </div>
    );
  }

  return (
    <div className="mx-auto max-w-7xl space-y-4">
      {header}

      {query.isError && <QueryErrorNotice message="Scripts could not be loaded." onRetry={() => void query.refetch()} />}
      {query.isSuccess && !canManage && (
        <Notice tone="info">
          {isReadOnly()
            ? "The dashboard is read-only: scripts and libraries can be viewed but not changed."
            : "You can view scripts and libraries but not change them. Script management is granted with AllowScriptManagement on the dashboard options."}
        </Notice>
      )}

      <Tabs value={tab} onValueChange={value => setTab(value as Tab)} className="gap-3">
        <TabsList variant="line" className="w-full justify-start gap-4 border-b px-0">
          <TabsTrigger value="scripts" className="flex-none px-0 text-xs">
            <FileCode2 className="size-3.5" aria-hidden /> Scripts
          </TabsTrigger>
          <TabsTrigger value="libraries" className="flex-none px-0 text-xs">
            <Library className="size-3.5" aria-hidden /> Libraries
          </TabsTrigger>
        </TabsList>

        <TabsContent value="scripts">
          <ScriptTable scripts={scripts} loading={query.isPending} onOpen={script => setOpenId(script.id)} />
        </TabsContent>
        <TabsContent value="libraries">
          <LibrariesTab canManage={canManage} capabilities={capabilities} adding={addingLibrary} onAddingChange={setAddingLibrary} />
        </TabsContent>
      </Tabs>

      <NewScriptDialog open={creating} onOpenChange={setCreating} capabilities={capabilities}
        onCreated={detail => { setCreating(false); setOpenId(detail.summary.id); }} />
      <ScriptEditorSheet scriptId={openId} capabilities={capabilities} canManage={canManage} onClose={() => setOpenId(null)} />
    </div>
  );
}

function LibrariesTab({ canManage, capabilities, adding, onAddingChange }: {
  canManage: boolean;
  capabilities: ScriptCapabilities | null;
  adding: boolean;
  onAddingChange: (open: boolean) => void;
}) {
  const query = useScriptLibraries();
  const actions = useLibraryActions();
  const [deleting, setDeleting] = useState<ScriptLibrarySummary | null>(null);

  return (
    <div className="space-y-3">
      {query.isError && <QueryErrorNotice message="Libraries could not be loaded." onRetry={() => void query.refetch()} />}
      <LibraryTable libraries={query.data?.libraries ?? []} loading={query.isPending} canManage={canManage}
        deletingId={actions.remove.isPending ? actions.remove.variables ?? null : null} onDelete={setDeleting} />

      <AddLibraryDialog open={adding} onOpenChange={onAddingChange} capabilities={capabilities} />

      <ConfirmDialog open={!!deleting} onOpenChange={open => { if (!open && !actions.remove.isPending) setDeleting(null); }}
        title="Delete this library?"
        description={deleting && <>
          <span className="font-mono">{deleting.name}</span>{deleting.libraryVersion && ` ${deleting.libraryVersion}`} is removed. Scripts can no longer
          select it. This cannot be undone.
        </>}
        confirmLabel="Delete" confirmVariant="destructive" isPending={actions.remove.isPending}
        onConfirm={async () => {
          if (!deleting) return;
          try { await actions.remove.mutateAsync(deleting.id); setDeleting(null); } catch { /* the toast says why */ }
        }} />
    </div>
  );
}

function Setup() {
  return (
    <Empty icon={<FileCode2 />} title="Scripts are not enabled"
      description="Add the TickerQ.Scripting package to the host and register it inside AddTickerQ. Scripts are then listed here; to create and publish them from the dashboard, also say who may manage them.">
      <pre className="mx-auto max-w-2xl overflow-x-auto rounded-md bg-muted px-4 py-3 text-left font-mono text-[11px] leading-relaxed">{SETUP}</pre>
    </Empty>
  );
}

function Empty({ title, description, icon, children }: { title: string; description: string; icon: ReactNode; children?: ReactNode }) {
  return (
    <DataCard className="flex flex-col items-center p-8 text-center">
      <span className="mb-4 flex size-11 items-center justify-center rounded-xl border border-border bg-surface-1 text-muted-foreground [&_svg]:size-5">
        {icon}
      </span>
      <h2 className="text-sm font-semibold">{title}</h2>
      <p className="mt-2 max-w-xl text-xs leading-relaxed text-muted-foreground">{description}</p>
      {children && <div className="mt-5 w-full">{children}</div>}
    </DataCard>
  );
}
