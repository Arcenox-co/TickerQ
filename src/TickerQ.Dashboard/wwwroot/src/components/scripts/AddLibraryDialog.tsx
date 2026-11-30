import { useRef, useState, type ChangeEvent, type FormEvent } from "react";
import { CheckCircle2, FileUp, Loader2 } from "lucide-react";
import { toast } from "sonner";

import { Badge } from "@/components/ui/badge";
import { Button } from "@/components/ui/button";
import { Dialog, DialogContent, DialogDescription, DialogFooter, DialogHeader, DialogTitle } from "@/components/ui/dialog";
import { Input } from "@/components/ui/input";
import { Label } from "@/components/ui/label";
import { Textarea } from "@/components/ui/textarea";
import { formatBytes } from "@/lib/scripts";
import type { ScriptCapabilities, ScriptLibraryInput, ScriptLibraryValidationResult } from "@/services/script-types";
import { DiagnosticsList, Notice } from "./script-ui";
import { useLibraryActions } from "./use-script-actions";

/** Name, version, description and source (typed or picked as a file); validated to show its globals before it is added. */
export function AddLibraryDialog({ open, onOpenChange, capabilities }: {
  open: boolean;
  onOpenChange: (open: boolean) => void;
  capabilities: ScriptCapabilities | null;
}) {
  const actions = useLibraryActions();
  const pending = actions.validate.isPending || actions.add.isPending;
  return (
    <Dialog open={open} onOpenChange={next => { if (!next && pending) return; onOpenChange(next); }}>
      <DialogContent className="max-h-[calc(100dvh-2rem)] overflow-y-auto sm:max-w-2xl">
        {/* Mounted per open, so the fields start fresh each time. */}
        <AddLibraryForm capabilities={capabilities} actions={actions} onDone={() => onOpenChange(false)} />
      </DialogContent>
    </Dialog>
  );
}

function AddLibraryForm({ capabilities, actions, onDone }: {
  capabilities: ScriptCapabilities | null;
  actions: ReturnType<typeof useLibraryActions>;
  onDone: () => void;
}) {
  const [input, setInput] = useState<ScriptLibraryInput>({ name: "", libraryVersion: "", description: "", source: "" });
  const [result, setResult] = useState<{ input: string; value: ScriptLibraryValidationResult } | null>(null);
  const [touched, setTouched] = useState(false);
  const fileInput = useRef<HTMLInputElement>(null);
  const key = JSON.stringify(input);
  const validated = result?.input === key ? result.value : null;
  const nameError = input.name.trim() ? null : "A library needs a name.";
  const sourceError = input.source.trim() ? null : "Paste the library's source or pick a file.";
  const sourceBytes = new TextEncoder().encode(input.source).length;
  const tooLarge = capabilities != null && capabilities.maxLibraryBytes > 0 && sourceBytes > capabilities.maxLibraryBytes;
  const problems = nameError ?? sourceError ?? (tooLarge ? `The source is larger than ${formatBytes(capabilities!.maxLibraryBytes)}.` : null);
  const pending = actions.validate.isPending || actions.add.isPending;

  const patch = (change: Partial<ScriptLibraryInput>) => setInput(current => ({ ...current, ...change }));

  async function pickFile(event: ChangeEvent<HTMLInputElement>) {
    const file = event.target.files?.[0];
    event.target.value = "";
    if (!file) return;
    try {
      const source = await file.text();
      patch({
        source,
        name: input.name || file.name.replace(/\.(m?js|cjs|txt)$/i, ""),
      });
    } catch (error) {
      toast.error("Could not read the file", { description: error instanceof Error ? error.message : "Unknown error" });
    }
  }

  async function validate() {
    setTouched(true);
    if (problems || pending) return;
    try {
      const value = await actions.validate.mutateAsync(trimmed(input));
      setResult({ input: key, value });
    } catch {
      /* the toast says why */
    }
  }

  async function submit(event: FormEvent) {
    event.preventDefault();
    setTouched(true);
    if (problems || pending || !validated?.isValid) return;
    try {
      await actions.add.mutateAsync(trimmed(input));
      onDone();
    } catch {
      /* the toast says why */
    }
  }

  return (
    <form onSubmit={submit} className="space-y-4">
      <DialogHeader>
        <DialogTitle className="text-base">Add library</DialogTitle>
        <DialogDescription className="text-xs leading-relaxed">
          A library is plain JavaScript that runs before a script and leaves helpers as globals. Validate it to see which
          globals it defines, then add it. A library with the same name must be deleted first to be replaced.
        </DialogDescription>
      </DialogHeader>

      <div className="grid gap-3 sm:grid-cols-[1fr_8rem]">
        <div className="space-y-1">
          <Label htmlFor="library-name" className="text-xs">Name</Label>
          <Input id="library-name" value={input.name} spellCheck={false} className="h-8 font-mono text-xs" placeholder="dates"
            aria-invalid={touched && !!nameError} onChange={e => patch({ name: e.target.value })} />
          {touched && nameError && <p className="text-[11px] text-status-error">{nameError}</p>}
        </div>
        <div className="space-y-1">
          <Label htmlFor="library-version" className="text-xs">Version</Label>
          <Input id="library-version" value={input.libraryVersion} spellCheck={false} className="h-8 font-mono text-xs" placeholder="1.0.0"
            onChange={e => patch({ libraryVersion: e.target.value })} />
        </div>
      </div>

      <div className="space-y-1">
        <Label htmlFor="library-description" className="text-xs">Description <span className="text-muted-foreground">(optional)</span></Label>
        <Input id="library-description" value={input.description} className="h-8 text-xs" placeholder="Date helpers shared by the reporting scripts"
          onChange={e => patch({ description: e.target.value })} />
      </div>

      <div className="space-y-1">
        <div className="flex items-center justify-between gap-2">
          <Label htmlFor="library-source" className="text-xs">Source</Label>
          <span className="flex items-center gap-2 text-[11px] text-muted-foreground">
            <span className="tabular-nums">{formatBytes(sourceBytes)}{capabilities && capabilities.maxLibraryBytes > 0 && ` of ${formatBytes(capabilities.maxLibraryBytes)}`}</span>
            <Button type="button" variant="outline" size="sm" className="h-7 text-[11px]" onClick={() => fileInput.current?.click()}>
              <FileUp className="size-3" aria-hidden /> Pick file
            </Button>
            <input ref={fileInput} type="file" accept=".js,.mjs,.cjs,.txt,text/javascript,application/javascript,text/plain" className="hidden"
              aria-label="Library source file" onChange={e => void pickFile(e)} />
          </span>
        </div>
        <Textarea id="library-source" value={input.source} rows={10} spellCheck={false} className="font-mono text-[11px]"
          placeholder={"globalThis.addDays = (date, days) => new Date(date.getTime() + days * 86400000);"}
          aria-invalid={touched && (!!sourceError || tooLarge)} onChange={e => patch({ source: e.target.value })} />
        {touched && (sourceError || tooLarge) && <p className="text-[11px] text-status-error">{sourceError ?? problems}</p>}
      </div>

      {validated && (
        <div className="space-y-2">
          <Notice tone={validated.isValid ? "success" : "error"}>
            <span className="flex flex-wrap items-center gap-x-3 gap-y-1">
              <span className="inline-flex items-center gap-1 font-medium">
                {validated.isValid && <CheckCircle2 className="size-3.5" aria-hidden />}
                {validated.isValid ? "The library loads" : "The library does not load"}
              </span>
              <span className="tabular-nums">{formatBytes(validated.sourceBytes)} · {validated.loadMilliseconds.toLocaleString()} ms</span>
            </span>
            <span className="mt-1.5 flex flex-wrap items-center gap-1">
              <span className="mr-1">Globals:</span>
              {validated.globals.length === 0 && <span>none — the library defines nothing on globalThis</span>}
              {validated.globals.map(name => <Badge key={name} variant="outline" className="font-mono text-[10px]">{name}</Badge>)}
            </span>
          </Notice>
          {validated.diagnostics.length > 0 && (
            <div className="max-h-40 overflow-y-auto rounded-md border border-border scrollbar-thin">
              <DiagnosticsList diagnostics={validated.diagnostics} />
            </div>
          )}
        </div>
      )}

      <DialogFooter className="gap-2">
        <Button type="button" variant="outline" size="sm" onClick={onDone} disabled={pending}>Cancel</Button>
        <Button type="button" variant="outline" size="sm" onClick={() => void validate()} disabled={pending}>
          {actions.validate.isPending ? <Loader2 className="size-3.5 animate-spin" aria-hidden /> : <CheckCircle2 className="size-3.5" aria-hidden />} Validate
        </Button>
        <Button type="submit" variant="gradient" size="sm" disabled={pending || !validated?.isValid}
          title={validated?.isValid ? undefined : "Validate the library first"}>
          {actions.add.isPending && <Loader2 className="size-3.5 animate-spin" aria-hidden />} Add library
        </Button>
      </DialogFooter>
    </form>
  );
}

function trimmed(input: ScriptLibraryInput): ScriptLibraryInput {
  return { name: input.name.trim(), libraryVersion: input.libraryVersion.trim(), description: input.description.trim(), source: input.source };
}
