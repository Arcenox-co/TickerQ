import { useEffect, useMemo, useState, type KeyboardEvent } from "react";
import { CheckCircle2, ChevronDown, Loader2, Play, Save, Trash2, Upload } from "lucide-react";

import { ConfirmDialog } from "@/components/cron/ConfirmDialog";
import { QueryErrorNotice } from "@/components/cron/QueryErrorNotice";
import { Badge } from "@/components/ui/badge";
import { Button } from "@/components/ui/button";
import { Sheet, SheetContent, SheetDescription, SheetHeader, SheetTitle } from "@/components/ui/sheet";
import { Switch } from "@/components/ui/switch";
import { Tabs, TabsContent, TabsList, TabsTrigger } from "@/components/ui/tabs";
import { formatShort } from "@/lib/cron/format";
import { isReadOnly } from "@/lib/runtime-config";
import { countDiagnostics, diagnosticsToLintMarkers, draftEquals, draftFieldErrors, normalizeDraft, versionRows } from "@/lib/scripts";
import { useTimezone } from "@/lib/timezone";
import { cn } from "@/lib/utils";
import { useScript, useScriptLibraries } from "@/services/hooks";
import type { ScriptCapabilities, ScriptDetail, ScriptDraft, ScriptValidationResult } from "@/services/script-types";
import { LazyCodeEditor } from "./LazyCodeEditor";
import { CtxApi, ScriptSettings } from "./ScriptSidePanel";
import { ScriptTestRunDialog } from "./ScriptTestRunDialog";
import { ScriptVersions } from "./ScriptVersions";
import { DiagnosticsList, Notice, ScriptStateBadges } from "./script-ui";
import { useScriptActions } from "./use-script-actions";

/** The editor for one script in a wide sheet. Closing with unsaved changes asks first. */
export function ScriptEditorSheet({ scriptId, capabilities, canManage, onClose }: {
  scriptId: string | null;
  capabilities: ScriptCapabilities | null;
  canManage: boolean;
  onClose: () => void;
}) {
  const query = useScript(scriptId);
  const [dirty, setDirty] = useState(false);
  const [confirmClose, setConfirmClose] = useState(false);
  const requestClose = () => {
    if (dirty) setConfirmClose(true);
    else onClose();
  };

  return (
    <>
      <Sheet open={!!scriptId} onOpenChange={open => { if (!open) requestClose(); }}>
        <SheetContent className="gap-0 p-0 data-[side=right]:w-full data-[side=right]:sm:max-w-[min(100vw-1.5rem,1440px)]">
          {scriptId && query.isPending && (
            <>
              <SheetTitle className="sr-only">Loading script</SheetTitle>
              <div role="status" className="flex flex-1 items-center justify-center gap-2 text-sm text-muted-foreground">
                <Loader2 className="size-4 animate-spin" aria-hidden /> Loading script…
              </div>
            </>
          )}
          {query.isError && (
            <div className="p-5">
              <SheetTitle className="sr-only">Script</SheetTitle>
              <QueryErrorNotice message="The script could not be loaded." onRetry={() => void query.refetch()} />
            </div>
          )}
          {query.data && (
            <Editor key={query.data.summary.id} detail={query.data} capabilities={capabilities} canManage={canManage}
              onDirtyChange={setDirty} onDeleted={onClose} />
          )}
        </SheetContent>
      </Sheet>

      <ConfirmDialog open={confirmClose} onOpenChange={setConfirmClose} title="Discard unsaved changes?"
        description="The draft has changes that were not saved. Closing the editor loses them."
        confirmLabel="Discard changes" confirmVariant="destructive"
        onConfirm={() => { setConfirmClose(false); onClose(); }} />
    </>
  );
}

type Confirmation = "publish" | "delete" | { restore: number } | null;
type SideTab = "settings" | "versions" | "api";

function Editor({ detail, capabilities, canManage, onDirtyChange, onDeleted }: {
  detail: ScriptDetail;
  capabilities: ScriptCapabilities | null;
  canManage: boolean;
  onDirtyChange: (dirty: boolean) => void;
  onDeleted: () => void;
}) {
  const { summary } = detail;
  const { timezone } = useTimezone();
  const actions = useScriptActions(summary.id);
  const libraries = useScriptLibraries();

  // The draft being edited, the server state it is based on, and the validation that matches `validatedSource`.
  const [draft, setDraft] = useState<ScriptDraft>(() => normalizeDraft(detail.draft));
  const [base, setBase] = useState(() => ({ version: summary.version, draft: normalizeDraft(detail.draft) }));
  const [validation, setValidation] = useState<ScriptValidationResult | null>(detail.draftValidation ?? null);
  const [validatedSource, setValidatedSource] = useState(detail.draft.source ?? "");
  const [sideTab, setSideTab] = useState<SideTab>("settings");
  const [showDiagnostics, setShowDiagnostics] = useState(true);
  const [confirm, setConfirm] = useState<Confirmation>(null);
  const [testing, setTesting] = useState(false);

  const dirty = !draftEquals(draft, base.draft);
  const stale = summary.version !== base.version;
  const readOnly = !canManage;
  const busy = actions.saveDraft.isPending || actions.publish.isPending || actions.restore.isPending
    || actions.setEnabled.isPending || actions.remove.isPending;

  const adopt = (next: ScriptDetail) => {
    const normalized = normalizeDraft(next.draft);
    setDraft(normalized);
    setBase({ version: next.summary.version, draft: normalized });
    setValidation(next.draftValidation ?? null);
    setValidatedSource(normalized.source);
  };
  // After a change that leaves the draft alone (enable, publish), only the version moves; local edits stay.
  const adoptVersion = (next: ScriptDetail) => {
    const normalized = normalizeDraft(next.draft);
    setBase({ version: next.summary.version, draft: normalized });
    if (!dirty) {
      setDraft(normalized);
      setValidation(next.draftValidation ?? null);
      setValidatedSource(normalized.source);
    }
  };
  // The script changed elsewhere and nothing is edited here: follow it.
  if (stale && !dirty) adopt(detail);

  useEffect(() => { onDirtyChange(dirty); }, [dirty, onDirtyChange]);
  useEffect(() => () => onDirtyChange(false), [onDirtyChange]);
  useEffect(() => {
    if (!dirty) return;
    const warn = (event: BeforeUnloadEvent) => { event.preventDefault(); };
    window.addEventListener("beforeunload", warn);
    return () => window.removeEventListener("beforeunload", warn);
  }, [dirty]);

  const markers = useMemo(
    () => (validation ? diagnosticsToLintMarkers(validation.diagnostics, validatedSource) : []),
    [validation, validatedSource],
  );
  const fieldErrors = useMemo(() => draftFieldErrors(draft, capabilities), [draft, capabilities]);
  const hasFieldErrors = Object.keys(fieldErrors).length > 0;
  const validationStale = validation != null && draft.source !== validatedSource;
  const counts = countDiagnostics(validation?.diagnostics ?? []);
  const versions = versionRows(detail).length;
  const update = (patch: Partial<ScriptDraft>) => setDraft(current => ({ ...current, ...patch }));

  const canSave = !readOnly && dirty && !hasFieldErrors && !busy;
  const nothingToPublish = summary.isPublished && !summary.hasUnpublishedChanges;
  const publishHint = readOnly ? undefined
    : dirty ? "Save the draft first"
      : !summary.draftIsValid ? "The saved draft is not valid"
        : nothingToPublish ? "The published version already matches the draft"
          : undefined;

  async function save() {
    if (!canSave) return;
    try {
      adopt(await actions.saveDraft.mutateAsync({ draft, expectedVersion: base.version }));
    } catch {
      /* the toast says why */
    }
  }

  async function validate() {
    try {
      const result = await actions.validate.mutateAsync(draft);
      setValidation(result);
      setValidatedSource(draft.source);
      setShowDiagnostics(true);
    } catch {
      /* the toast says why */
    }
  }

  async function confirmAction() {
    if (confirm === null) return;
    try {
      if (confirm === "publish") adoptVersion(await actions.publish.mutateAsync(base.version));
      else if (confirm === "delete") {
        await actions.remove.mutateAsync();
        onDirtyChange(false);
        onDeleted();
      } else adopt(await actions.restore.mutateAsync({ versionNumber: confirm.restore, expectedVersion: base.version }));
      setConfirm(null);
    } catch {
      /* the toast says why */
    }
  }

  function shortcuts(event: KeyboardEvent) {
    if ((event.metaKey || event.ctrlKey) && event.key.toLowerCase() === "s") {
      event.preventDefault();
      void save();
    }
  }

  return (
    <div className="flex h-full min-h-0 flex-col" onKeyDown={shortcuts}>
      <SheetHeader className="gap-2.5 border-b px-5 py-4 pr-14">
        <div className="flex flex-wrap items-center gap-2">
          <SheetTitle className="font-mono text-base">{summary.name}</SheetTitle>
          <ScriptStateBadges summary={summary} />
          {dirty && <Badge variant="outline" className="border-status-warning/40 text-status-warning">Unsaved</Badge>}
        </div>
        <SheetDescription asChild>
          <p className="text-xs">
            Created {formatShort(summary.createdAtUtc, timezone)}{summary.createdBy && ` by ${summary.createdBy}`} ·
            updated {formatShort(summary.updatedAtUtc, timezone)}{summary.updatedBy && ` by ${summary.updatedBy}`}
            {summary.publishedAtUtc && <> · published {formatShort(summary.publishedAtUtc, timezone)}{summary.publishedBy && ` by ${summary.publishedBy}`}</>}
          </p>
        </SheetDescription>
        <div className="flex flex-wrap items-center gap-2">
          <label className="flex items-center gap-2 text-xs">
            <Switch size="sm" checked={summary.enabled} disabled={readOnly || busy} aria-label="Enabled"
              onCheckedChange={async enabled => {
                try { adoptVersion(await actions.setEnabled.mutateAsync({ enabled, expectedVersion: base.version })); } catch { /* the toast says why */ }
              }} />
            {summary.enabled ? "Enabled" : "Disabled"}
          </label>
          <span className="flex-1" />
          <Button variant="outline" size="sm" disabled={actions.validate.isPending || hasFieldErrors} onClick={() => void validate()}>
            {actions.validate.isPending ? <Loader2 className="size-3.5 animate-spin" aria-hidden /> : <CheckCircle2 className="size-3.5" aria-hidden />} Validate
          </Button>
          <Button variant="outline" size="sm" disabled={readOnly || hasFieldErrors || actions.testRun.isPending} onClick={() => setTesting(true)}>
            <Play className="size-3.5" aria-hidden /> Test run
          </Button>
          <Button size="sm" disabled={!canSave} title="Ctrl+S" onClick={() => void save()}>
            {actions.saveDraft.isPending ? <Loader2 className="size-3.5 animate-spin" aria-hidden /> : <Save className="size-3.5" aria-hidden />} Save draft
          </Button>
          <Button variant="gradient" size="sm" disabled={readOnly || busy || !!publishHint} title={publishHint} onClick={() => setConfirm("publish")}>
            <Upload className="size-3.5" aria-hidden /> Publish
          </Button>
          <Button variant="ghost" size="icon-sm" disabled={readOnly || busy} aria-label="Delete script" title="Delete script"
            className="text-muted-foreground hover:text-status-error" onClick={() => setConfirm("delete")}>
            <Trash2 className="size-3.5" aria-hidden />
          </Button>
        </div>
      </SheetHeader>

      <div className="flex min-h-0 flex-1 flex-col overflow-y-auto lg:flex-row lg:overflow-hidden">
        <div className="flex min-h-0 min-w-0 flex-1 flex-col">
          {readOnly && (
            <Notice tone="info" className="m-3 mb-0">
              {isReadOnly()
                ? "The dashboard is read-only, so scripts can be viewed but not changed."
                : "You can view scripts but not change them. Script management is granted with AllowScriptManagement on the dashboard options."}
            </Notice>
          )}
          {stale && dirty && !busy && (
            <Notice tone="warn" className="m-3 mb-0">
              <div className="flex flex-wrap items-center justify-between gap-2">
                <span>
                  <strong className="font-medium">This script changed elsewhere</strong>
                  {summary.updatedBy && <> (by {summary.updatedBy})</>}. Saving fails until the editor is reloaded, which discards the changes here.
                </span>
                <Button size="sm" variant="outline" className="h-7 bg-transparent" onClick={() => adopt(detail)}>Reload</Button>
              </div>
            </Notice>
          )}
          <div className="m-3 min-h-[320px] flex-1 overflow-hidden rounded-lg border border-border lg:min-h-0">
            <LazyCodeEditor value={draft.source} onChange={source => update({ source })} readOnly={readOnly} markers={markers}
              ariaLabel="Script source" />
          </div>
          <div className="border-t">
            <button type="button" onClick={() => setShowDiagnostics(open => !open)} aria-expanded={showDiagnostics}
              className="flex w-full items-center justify-between px-4 py-1.5 text-[11px] text-muted-foreground hover:bg-muted/30">
              <span className="flex flex-wrap items-center gap-x-3 gap-y-1">
                <span className="font-medium text-foreground">Problems</span>
                {validation == null && <span>Not validated yet</span>}
                {validation != null && (
                  <>
                    <span className={validation.isValid ? "text-status-healthy" : "text-status-error"}>
                      {validation.isValid ? "Valid" : "Invalid"}{!validation.entryPointFound && validation.diagnostics.length === 0 && " · entry point missing"}
                    </span>
                    {counts.error > 0 && <span className="text-status-error">{counts.error} error{counts.error === 1 ? "" : "s"}</span>}
                    {counts.warning > 0 && <span className="text-status-warning">{counts.warning} warning{counts.warning === 1 ? "" : "s"}</span>}
                    {counts.info > 0 && <span>{counts.info} note{counts.info === 1 ? "" : "s"}</span>}
                    {validationStale && <span className="italic">source changed since · validate again</span>}
                  </>
                )}
              </span>
              <ChevronDown className={cn("size-3 transition-transform", !showDiagnostics && "-rotate-90")} aria-hidden />
            </button>
            {showDiagnostics && validation != null && (
              <div className="max-h-40 overflow-y-auto border-t scrollbar-thin">
                {validation.diagnostics.length > 0
                  ? <DiagnosticsList diagnostics={validation.diagnostics} />
                  : <p className="px-4 py-2 text-[11px] text-muted-foreground">No problems found.</p>}
              </div>
            )}
          </div>
        </div>

        <aside className="flex w-full shrink-0 flex-col border-t lg:min-h-0 lg:w-[22rem] lg:border-l lg:border-t-0 xl:w-[24rem]">
          <Tabs value={sideTab} onValueChange={value => setSideTab(value as SideTab)} className="flex min-h-0 flex-1 flex-col gap-0">
            <TabsList variant="line" className="w-full justify-start gap-4 border-b px-4">
              <TabsTrigger value="settings" className="flex-none px-0 text-xs">Settings</TabsTrigger>
              <TabsTrigger value="versions" className="flex-none px-0 text-xs">
                Versions {versions > 0 && <span className="ml-1 rounded-full bg-muted px-1.5 text-[10px] tabular-nums text-muted-foreground">{versions}</span>}
              </TabsTrigger>
              <TabsTrigger value="api" className="flex-none px-0 text-xs">ctx API</TabsTrigger>
            </TabsList>
            <div className="min-h-0 flex-1 overflow-y-auto scrollbar-thin lg:max-h-none">
              <TabsContent value="settings" className="p-4">
                <ScriptSettings draft={draft} onChange={update} capabilities={capabilities} libraries={libraries.data?.libraries ?? []}
                  librariesLoading={libraries.isPending} validation={validation} errors={fieldErrors} readOnly={readOnly} />
              </TabsContent>
              <TabsContent value="versions" className="p-4">
                <ScriptVersions detail={detail} canManage={canManage} restoring={actions.restore.isPending}
                  onRestore={versionNumber => setConfirm({ restore: versionNumber })} />
              </TabsContent>
              <TabsContent value="api" className="p-4">
                <CtxApi capabilities={capabilities} />
              </TabsContent>
            </div>
          </Tabs>
        </aside>
      </div>

      <ScriptTestRunDialog open={testing} onOpenChange={setTesting} scriptName={summary.name} draft={draft}
        capabilities={capabilities} run={actions.testRun} />

      <ConfirmDialog open={confirm === "publish"} onOpenChange={open => { if (!open) setConfirm(null); }}
        title="Publish the draft?"
        description={<>
          The saved draft becomes the version that runs when <span className="font-mono">{summary.name}</span> is scheduled.
          {summary.isPublished && " Executions already running finish with the version they started."}
        </>}
        confirmLabel="Publish" isPending={actions.publish.isPending} onConfirm={confirmAction} />

      <ConfirmDialog open={confirm === "delete"} onOpenChange={open => { if (!open) setConfirm(null); }}
        title="Delete this script?"
        description={<>
          <span className="font-mono">{summary.name}</span> and all its versions are removed. Jobs that reference the function can no longer run.
          This cannot be undone.
        </>}
        confirmLabel="Delete" confirmVariant="destructive" isPending={actions.remove.isPending} onConfirm={confirmAction} />

      <ConfirmDialog open={typeof confirm === "object" && confirm !== null} onOpenChange={open => { if (!open) setConfirm(null); }}
        title={typeof confirm === "object" && confirm !== null ? `Restore version ${confirm.restore} into the draft?` : "Restore"}
        description={dirty
          ? "The version's source and settings replace the draft, including the unsaved changes in the editor. Nothing is published."
          : "The version's source and settings become the draft. Nothing is published until you publish it."}
        confirmLabel="Restore to draft" isPending={actions.restore.isPending} onConfirm={confirmAction} />
    </div>
  );
}
