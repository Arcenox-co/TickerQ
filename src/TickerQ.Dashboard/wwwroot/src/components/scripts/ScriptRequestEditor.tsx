import { useState } from 'react';
import { Pencil, Plus, Trash2 } from 'lucide-react';
import { Button } from '@/components/ui/button';
import { Checkbox } from '@/components/ui/checkbox';
import { Dialog, DialogContent, DialogDescription, DialogHeader, DialogTitle } from '@/components/ui/dialog';
import { Input } from '@/components/ui/input';
import { Label } from '@/components/ui/label';
import { Select, SelectContent, SelectItem, SelectTrigger, SelectValue } from '@/components/ui/select';
import { Textarea } from '@/components/ui/textarea';
import { parseFieldValue, readRequestFields, requestFieldTypes, scriptRequestPayload, writeRequestFields, type RequestField, type RequestFieldType } from '@/lib/script-request-fields';

const typeLabels: Record<RequestFieldType, string> = { string: 'Text', number: 'Number', integer: 'Whole number', boolean: 'True / false' };
export function ScriptRequestEditor({ value, onChange, readOnly, error }: {
  value: string | null; onChange: (value: string | null) => void; readOnly: boolean; error?: string;
}) {
  const [advanced, setAdvanced] = useState(false);
  const [editing, setEditing] = useState<{ field?: RequestField } | null>(null);
  const model = readRequestFields(value);
  const hasLegacyValues = model?.fields.some(f => !Object.hasOwn(f, 'default') && f.examples?.length);
  const showJson = advanced || !model;
  const changeFields = (fields: RequestField[]) => { if (model) onChange(writeRequestFields(model, fields)); };
  return <div className="min-w-0 space-y-3">
    <div className="flex flex-wrap gap-1" role="group" aria-label="Request editor mode">
      <Button size="sm" variant={showJson ? 'ghost' : 'secondary'} aria-pressed={!showJson} disabled={!model} onClick={() => setAdvanced(false)}>Fields</Button>
      <Button size="sm" variant={showJson ? 'secondary' : 'ghost'} aria-pressed={showJson} onClick={() => setAdvanced(true)}>Advanced JSON</Button>
    </div>
    {showJson ? <>
      {!model && <p className="text-[11px] text-muted-foreground">This schema needs the advanced editor. Its rules are preserved.</p>}
      <Textarea value={value ?? ''} rows={7} disabled={readOnly} spellCheck={false} className="font-mono text-[11px]" aria-label="Request schema" aria-invalid={!!error}
        placeholder={'{ "type": "object", "properties": { "orderId": { "type": "string" } } }'} onChange={e => onChange(e.target.value)} />
    </> : <>
      {model.fields.length ? <ul className="divide-y divide-border overflow-hidden rounded-lg border border-border">
        {model.fields.map(field => <li key={field.name} className="flex min-w-0 items-center gap-2 px-3 py-2">
          <div className="min-w-0 flex-1">
            <p className="break-all font-mono text-xs font-medium">{field.name || '(empty name)'}</p>
            <p className="text-[11px] text-muted-foreground">{typeLabels[field.type]}{field.required ? ' · Required' : ' · Optional'}</p>
            <p className="break-all text-[11px] text-muted-foreground">Default: <code>{Object.hasOwn(field, 'default') ? JSON.stringify(field.default) : 'Not set'}</code></p>
          </div>
          <Button variant="ghost" size="icon-sm" disabled={readOnly} aria-label={`Edit ${field.name}`} onClick={() => setEditing({ field })}><Pencil className="size-3.5" /></Button>
          <Button variant="ghost" size="icon-sm" disabled={readOnly} aria-label={`Remove ${field.name}`} onClick={() => changeFields(model.fields.filter(f => f.name !== field.name))}><Trash2 className="size-3.5" /></Button>
        </li>)}
      </ul> : <p className="text-xs text-muted-foreground">{value?.trim() ? 'No fields defined yet.' : 'No request payload. Add a field to get started.'}</p>}
      <Button variant="outline" size="sm" disabled={readOnly} onClick={() => setEditing({})}><Plus className="size-3.5" />Add field</Button>
      {hasLegacyValues && <div className="space-y-2 rounded-lg border border-border p-3">
        <p className="text-[11px] text-muted-foreground">This request has example values. Make them defaults to reuse them in new jobs.</p>
        <Button variant="outline" size="sm" disabled={readOnly} onClick={() => changeFields(model.fields.map(f => !Object.hasOwn(f, 'default') && f.examples?.length ? { ...f, default: f.examples[0] } : f))}>Use examples as defaults</Button>
      </div>}
      {value?.trim() && <label className="flex items-center gap-2 text-xs">
        <Checkbox checked={model.root.additionalProperties !== false} disabled={readOnly}
          onCheckedChange={checked => onChange(writeRequestFields({ ...model, root: { ...model.root, additionalProperties: checked === true } }, model.fields))} />
        Allow extra fields
      </label>}
      {!!model.fields.length && <details className="rounded-lg border border-border">
        <summary className="cursor-pointer px-3 py-2 text-xs text-muted-foreground">Starting request values</summary>
        <pre className="overflow-auto whitespace-pre-wrap break-words border-t border-border p-3 font-mono text-[11px]">{scriptRequestPayload(value)}</pre>
      </details>}
    </>}
    {!!value?.trim() && <Button variant="ghost" size="sm" disabled={readOnly} onClick={() => onChange(null)}>No request payload</Button>}
    {error && <p role="alert" className="text-[11px] text-status-error">{error}</p>}
    <Dialog open={!!editing} onOpenChange={open => { if (!open) setEditing(null); }}>
      <DialogContent className="max-h-[calc(100dvh-2rem)] overflow-y-auto sm:max-w-md">
        <DialogHeader><DialogTitle>{editing?.field ? 'Edit request field' : 'Add request field'}</DialogTitle><DialogDescription>Choose a name, type and default value. Save the draft to keep it; publish to use it in new jobs.</DialogDescription></DialogHeader>
        {editing && model && <FieldForm field={editing.field} fields={model.fields} readOnly={readOnly} onCancel={() => setEditing(null)} onSave={field => {
          changeFields(editing.field ? model.fields.map(f => f.name === editing.field!.name ? field : f) : [...model.fields, field]); setEditing(null);
        }} />}
      </DialogContent>
    </Dialog>
  </div>;
}

function FieldForm({ field, fields, readOnly, onSave, onCancel }: { field?: RequestField; fields: RequestField[]; readOnly: boolean; onSave: (field: RequestField) => void; onCancel: () => void }) {
  const [name, setName] = useState(field?.name ?? '');
  const [type, setType] = useState<RequestFieldType>(field?.type ?? 'string');
  const [required, setRequired] = useState(field?.required ?? true);
  const [hasDefault, setHasDefault] = useState(field ? Object.hasOwn(field, 'default') || !!field.examples?.length : true);
  const initialValue = field && Object.hasOwn(field, 'default') ? field.default : field?.examples?.[0];
  const [value, setValue] = useState(initialValue === undefined ? '' : typeof initialValue === 'string' ? initialValue : JSON.stringify(initialValue));
  const [error, setError] = useState('');
  return <form className="space-y-4" onSubmit={event => {
    event.preventDefault(); if (readOnly) return;
    if (!name.trim()) { setError('Enter a field name.'); return; }
    if (fields.some(f => f.name === name && f.name !== field?.name)) { setError('A field with this name already exists.'); return; }
    try {
      const next: RequestField = { ...field, name, type, required };
      if (hasDefault) {
        const parsed = parseFieldValue(type, value);
        next.default = parsed;
        if (field?.type !== type) delete next.examples;
      } else { delete next.default; delete next.examples; }
      onSave(next);
    } catch (e) { setError(e instanceof Error ? e.message : 'Check the default value.'); }
  }}>
    <div className="space-y-1"><Label htmlFor="request-field-name">Name</Label><Input id="request-field-name" value={name} disabled={readOnly} placeholder="metric" autoComplete="off" onChange={e => { setName(e.target.value); setError(''); }} /></div>
    <div className="space-y-1"><Label htmlFor="request-field-type">Type</Label><Select value={type} disabled={readOnly} onValueChange={value => { setType(value as RequestFieldType); setValue(value === 'boolean' ? 'false' : ''); setError(''); }}><SelectTrigger id="request-field-type" className="w-full"><SelectValue /></SelectTrigger><SelectContent>{requestFieldTypes.map(t => <SelectItem key={t} value={t}>{typeLabels[t]}</SelectItem>)}</SelectContent></Select></div>
    <label className="flex items-center gap-2 text-sm"><Checkbox checked={required} disabled={readOnly} onCheckedChange={v => setRequired(v === true)} />Required field</label>
    <label className="flex items-center gap-2 text-sm"><Checkbox checked={hasDefault} disabled={readOnly} onCheckedChange={v => setHasDefault(v === true)} />Use a default value</label>
    {hasDefault && <div className="space-y-1"><Label htmlFor="request-field-default">Default value</Label>{type === 'boolean' ? <Select value={value} disabled={readOnly} onValueChange={setValue}><SelectTrigger id="request-field-default" className="w-full"><SelectValue /></SelectTrigger><SelectContent><SelectItem value="true">true</SelectItem><SelectItem value="false">false</SelectItem></SelectContent></Select> : <Input id="request-field-default" value={value} disabled={readOnly} inputMode={type === 'string' ? 'text' : 'decimal'} placeholder={type === 'string' ? 'queue-depth' : '120'} onChange={e => { setValue(e.target.value); setError(''); }} />}</div>}
    <p className="text-xs text-muted-foreground">Used when preparing test runs and new jobs. You can override it for each request.</p>
    {error && <p role="alert" className="text-xs text-status-error">{error}</p>}
    <div className="flex justify-end gap-2"><Button type="button" variant="outline" onClick={onCancel}>Cancel</Button><Button type="submit" disabled={readOnly}>{field ? 'Apply changes' : 'Add field'}</Button></div>
  </form>;
}
