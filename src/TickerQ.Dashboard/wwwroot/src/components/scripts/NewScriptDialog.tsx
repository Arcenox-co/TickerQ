import { useState, type FormEvent } from "react";
import { Loader2 } from "lucide-react";

import { Button } from "@/components/ui/button";
import { Dialog, DialogContent, DialogDescription, DialogFooter, DialogHeader, DialogTitle } from "@/components/ui/dialog";
import { Input } from "@/components/ui/input";
import { Label } from "@/components/ui/label";
import { Textarea } from "@/components/ui/textarea";
import { newDraft, validateScriptName } from "@/lib/scripts";
import type { ScriptCapabilities, ScriptDetail } from "@/services/script-types";
import { useScriptActions } from "./use-script-actions";

/** Asks for the name (prefilled with the host's prefix) and starts the draft from the host's template. */
export function NewScriptDialog({ open, onOpenChange, capabilities, onCreated }: {
  open: boolean;
  onOpenChange: (open: boolean) => void;
  capabilities: ScriptCapabilities | null;
  onCreated: (detail: ScriptDetail) => void;
}) {
  const actions = useScriptActions(null);
  const pending = actions.create.isPending;
  return (
    <Dialog open={open} onOpenChange={next => { if (!next && pending) return; onOpenChange(next); }}>
      <DialogContent className="sm:max-w-md">
        {/* Mounted per open, so the fields start fresh each time. */}
        <NewScriptForm capabilities={capabilities} actions={actions} onCreated={onCreated} onCancel={() => onOpenChange(false)} />
      </DialogContent>
    </Dialog>
  );
}

function NewScriptForm({ capabilities, actions, onCreated, onCancel }: {
  capabilities: ScriptCapabilities | null;
  actions: ReturnType<typeof useScriptActions>;
  onCreated: (detail: ScriptDetail) => void;
  onCancel: () => void;
}) {
  const prefix = capabilities?.functionNamePrefix ?? "Scripts.";
  const [name, setName] = useState(prefix);
  const [description, setDescription] = useState("");
  const [touched, setTouched] = useState(false);
  const nameError = validateScriptName(name, prefix);
  const pending = actions.create.isPending;

  async function submit(event: FormEvent) {
    event.preventDefault();
    setTouched(true);
    if (nameError || pending) return;
    try {
      const detail = await actions.create.mutateAsync({
        name: name.trim(),
        draft: { ...newDraft(capabilities), description: description.trim() },
      });
      onCreated(detail);
    } catch {
      /* the toast says why */
    }
  }

  return (
    <form onSubmit={submit} className="space-y-4">
      <DialogHeader>
        <DialogTitle className="text-base">New script</DialogTitle>
        <DialogDescription className="text-xs leading-relaxed">
          The name becomes the function name jobs are scheduled with. It starts with <span className="font-mono text-foreground">{prefix}</span>,
          then letters, digits and separators.
        </DialogDescription>
      </DialogHeader>

      <div className="space-y-1.5">
        <Label htmlFor="new-script-name" className="text-xs">Name</Label>
        <Input id="new-script-name" value={name} autoFocus spellCheck={false} className="font-mono text-xs"
          aria-invalid={touched && !!nameError}
          onChange={e => setName(e.target.value)} onBlur={() => setTouched(true)} />
        {touched && nameError && <p className="text-[11px] text-status-error">{nameError}</p>}
      </div>

      <div className="space-y-1.5">
        <Label htmlFor="new-script-description" className="text-xs">Description <span className="text-muted-foreground">(optional)</span></Label>
        <Textarea id="new-script-description" value={description} rows={2} className="text-xs" placeholder="What this job does"
          onChange={e => setDescription(e.target.value)} />
      </div>

      <DialogFooter className="gap-2">
        <Button type="button" variant="outline" size="sm" onClick={onCancel} disabled={pending}>Cancel</Button>
        <Button type="submit" variant="gradient" size="sm" disabled={pending || (touched && !!nameError)}>
          {pending && <Loader2 className="size-3.5 animate-spin" aria-hidden />} Create draft
        </Button>
      </DialogFooter>
    </form>
  );
}
