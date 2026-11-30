import { ScriptRequestEditor } from "./ScriptRequestEditor";
import type { ReactNode } from "react";
import { TriangleAlert } from "lucide-react";

import { Checkbox } from "@/components/ui/checkbox";
import { Input } from "@/components/ui/input";
import { Label } from "@/components/ui/label";
import { Switch } from "@/components/ui/switch";
import { Textarea } from "@/components/ui/textarea";
import { cn } from "@/lib/utils";
import {
  bytesToMegabytes, formatBytes, libraryKey, megabytesToBytes, missingLibraries, toggleLibrary, type DraftField,
} from "@/lib/scripts";
import type { ScriptCapabilities, ScriptDraft, ScriptLibrarySummary, ScriptValidationResult } from "@/services/script-types";

function Section({ title, hint, children }: { title: string; hint?: ReactNode; children: ReactNode }) {
  return (
    <section className="space-y-2.5">
      <div>
        <h3 className="text-[11px] font-semibold uppercase tracking-wider text-muted-foreground">{title}</h3>
        {hint && <p className="mt-0.5 text-[11px] leading-relaxed text-muted-foreground/80">{hint}</p>}
      </div>
      {children}
    </section>
  );
}

function NumberField({ id, label, value, onChange, placeholder, hint, error, min, step, disabled }: {
  id: string;
  label: string;
  value: number | null;
  onChange: (value: number | null) => void;
  placeholder?: string;
  hint?: string;
  error?: string;
  min?: number;
  step?: number;
  disabled?: boolean;
}) {
  return (
    <div className="space-y-1">
      <Label htmlFor={id} className="text-xs">{label}</Label>
      <Input id={id} type="number" inputMode="numeric" value={value ?? ""} placeholder={placeholder} min={min} step={step}
        disabled={disabled} aria-invalid={!!error} className="h-8 text-xs tabular-nums"
        onChange={e => onChange(e.target.value === "" ? null : Number(e.target.value))} />
      {error ? <p className="text-[11px] text-status-error">{error}</p> : hint && <p className="text-[11px] text-muted-foreground/80">{hint}</p>}
    </div>
  );
}

/** Description, request contract, libraries and limits of a draft; every change goes back through `onChange`. */
export function ScriptSettings({ draft, onChange, capabilities, libraries, librariesLoading, validation, errors, readOnly }: {
  draft: ScriptDraft;
  onChange: (patch: Partial<ScriptDraft>) => void;
  capabilities: ScriptCapabilities | null;
  libraries: ScriptLibrarySummary[];
  librariesLoading?: boolean;
  validation: ScriptValidationResult | null;
  errors: Partial<Record<DraftField, string>>;
  readOnly: boolean;
}) {
  const missing = missingLibraries(draft.libraries, libraries);
  const fingerprint = validation?.isValid ? validation.requestContractFingerprint ?? null : null;
  const defaultMemoryMb = bytesToMegabytes(capabilities?.defaultMemoryLimitBytes ?? null);

  return (
    <div className="space-y-6">
      <Section title="Description">
        <Textarea value={draft.description} rows={2} disabled={readOnly} placeholder="What this job does" className="text-xs"
          aria-label="Description" onChange={e => onChange({ description: e.target.value })} />
      </Section>

      <Section title="Request" hint={<>Define the data your script receives in <code className="font-mono">ctx.request</code>.</>}>
        <ScriptRequestEditor value={draft.requestSchemaJson} readOnly={readOnly} error={errors.requestSchemaJson}
          onChange={requestSchemaJson => onChange({ requestSchemaJson, ...(requestSchemaJson === null ? { requestRequired: false } : {}) })} />
        <label className="flex items-center gap-2 text-xs">
          <Switch size="sm" checked={draft.requestRequired} disabled={readOnly} onCheckedChange={requestRequired => onChange({ requestRequired })} />
          Request required
        </label>
        {fingerprint && (
          <p className="text-[11px] text-muted-foreground">
            Contract fingerprint <code className="break-all font-mono text-foreground/80">{fingerprint}</code>
          </p>
        )}
      </Section>

      <Section title="Libraries" hint="Loaded before the script runs, in this order. Their globals are available to the script.">
        {librariesLoading && <p className="text-xs text-muted-foreground">Loading libraries…</p>}
        {!librariesLoading && libraries.length === 0 && missing.length === 0 && (
          <p className="text-xs text-muted-foreground">No libraries yet. Add them on the Libraries tab.</p>
        )}
        <ul className="space-y-1.5">
          {libraries.map(library => {
            const id = `library-${library.id}`;
            const checked = draft.libraries.includes(library.name);
            return (
              <li key={library.id} className="flex items-start gap-2">
                <Checkbox id={id} checked={checked} disabled={readOnly} className="mt-0.5"
                  onCheckedChange={next => onChange({ libraries: toggleLibrary(draft.libraries, library.name, next === true) })} />
                <Label htmlFor={id} className="flex min-w-0 flex-col gap-0.5 text-xs font-normal">
                  <span className="font-mono">{libraryKey(library)}</span>
                  <span className="text-[11px] text-muted-foreground">
                    {library.globals.length > 0 ? library.globals.join(", ") : "no globals"} · {formatBytes(library.sourceBytes)}
                  </span>
                </Label>
              </li>
            );
          })}
          {missing.map(name => (
            <li key={`missing-${name}`} className="flex items-start gap-2">
              <Checkbox id={`library-missing-${name}`} checked disabled={readOnly} className="mt-0.5"
                onCheckedChange={next => onChange({ libraries: toggleLibrary(draft.libraries, name, next === true) })} />
              <Label htmlFor={`library-missing-${name}`} className="flex min-w-0 flex-col gap-0.5 text-xs font-normal">
                <span className="font-mono">{name}</span>
                <span className="inline-flex items-center gap-1 text-[11px] text-status-warning">
                  <TriangleAlert className="size-3" aria-hidden /> No longer exists; validation fails until it is unchecked.
                </span>
              </Label>
            </li>
          ))}
        </ul>
      </Section>

      <Section title="Limits" hint="Empty fields use the host's defaults.">
        <div className="grid grid-cols-2 gap-3">
          <NumberField id="limit-timeout" label="Timeout (s)" value={draft.timeoutSeconds} min={1} step={1} disabled={readOnly}
            placeholder={capabilities ? String(capabilities.defaultTimeoutSeconds) : undefined}
            hint={capabilities ? `Default ${capabilities.defaultTimeoutSeconds}, at most ${capabilities.maxTimeoutSeconds}` : undefined}
            error={errors.timeoutSeconds} onChange={timeoutSeconds => onChange({ timeoutSeconds })} />
          <NumberField id="limit-statements" label="Max statements" value={draft.maxStatements} min={1} step={1} disabled={readOnly}
            placeholder={capabilities ? capabilities.defaultMaxStatements.toLocaleString() : undefined}
            hint={capabilities ? `Default ${capabilities.defaultMaxStatements.toLocaleString()}` : undefined}
            error={errors.maxStatements} onChange={maxStatements => onChange({ maxStatements })} />
          <NumberField id="limit-memory" label="Memory (MB)" value={bytesToMegabytes(draft.memoryLimitBytes)} min={1} step={1} disabled={readOnly}
            placeholder={defaultMemoryMb != null ? String(defaultMemoryMb) : undefined}
            hint={defaultMemoryMb != null ? `Default ${defaultMemoryMb} MB` : undefined}
            error={errors.memoryLimitBytes} onChange={megabytes => onChange({ memoryLimitBytes: megabytesToBytes(megabytes) })} />
          <NumberField id="limit-concurrency" label="Max concurrency" value={draft.maxConcurrency} min={0} step={1} disabled={readOnly}
            hint="Runs at once per node; 0 means no limit" error={errors.maxConcurrency}
            onChange={maxConcurrency => onChange({ maxConcurrency: maxConcurrency ?? 0 })} />
        </div>
      </Section>
    </div>
  );
}

/** The `ctx` API the host exposes to scripts, as the typings it ships, plus the hosts HTTP calls may reach. */
export function CtxApi({ capabilities, className }: { capabilities: ScriptCapabilities | null; className?: string }) {
  if (!capabilities) return <p className="text-xs text-muted-foreground">The host did not report its script capabilities.</p>;
  return (
    <div className={cn("space-y-4", className)}>
      <Section title="HTTP" hint={capabilities.httpAllowedHosts.length > 0
        ? "Scripts may call these hosts."
        : "No host is allowed; ctx HTTP calls are rejected until the host configures some."}>
        {capabilities.httpAllowedHosts.length > 0 && (
          <ul className="flex flex-wrap gap-1">
            {capabilities.httpAllowedHosts.map(host => <li key={host} className="rounded-md bg-muted px-1.5 py-0.5 font-mono text-[11px]">{host}</li>)}
          </ul>
        )}
      </Section>
      <Section title="Typings" hint={`Sources up to ${formatBytes(capabilities.maxSourceBytes)}; libraries up to ${formatBytes(capabilities.maxLibraryBytes)}.`}>
        <pre className="max-h-[60vh] overflow-auto rounded-md border border-border bg-muted/40 p-3 font-mono text-[11px] leading-relaxed scrollbar-thin">
          {capabilities.typings || "// no typings reported"}
        </pre>
      </Section>
    </div>
  );
}
