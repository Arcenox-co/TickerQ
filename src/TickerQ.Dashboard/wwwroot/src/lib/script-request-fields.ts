/** Lossless field editing for simple object contracts; other schemas stay in Advanced JSON. */
export const requestFieldTypes = ['string', 'number', 'integer', 'boolean'] as const;
export type RequestFieldType = typeof requestFieldTypes[number];
export type RequestField = { name: string; type: RequestFieldType; required: boolean; default?: unknown; examples?: unknown[]; title?: string; description?: string };
export type RequestFields = { root: Record<string, unknown>; fields: RequestField[] };
const object = (value: unknown): value is Record<string, unknown> => value !== null && typeof value === 'object' && !Array.isArray(value);
const matches = (type: RequestFieldType, value: unknown) => type === 'integer' ? Number.isInteger(value) : typeof value === type;

export function readRequestFields(json: string | null | undefined): RequestFields | null {
  if (!json?.trim()) return { root: { type: 'object', additionalProperties: false }, fields: [] };
  try {
    const root: unknown = JSON.parse(json);
    if (!object(root) || root.type !== 'object' || Object.keys(root).some(k => !['type', 'properties', 'required', 'additionalProperties', '$schema', 'title', 'description'].includes(k))) return null;
    if (root.additionalProperties !== undefined && typeof root.additionalProperties !== 'boolean') return null;
    if (root.properties !== undefined && !object(root.properties)) return null;
    const properties = (root.properties ?? {}) as Record<string, unknown>;
    const required = root.required ?? [];
    if (!Array.isArray(required) || required.some(k => typeof k !== 'string' || !Object.hasOwn(properties, k)) || new Set(required).size !== required.length) return null;
    const fields: RequestField[] = [];
    for (const [name, property] of Object.entries(properties)) {
      if (!object(property) || Object.keys(property).some(k => !['type', 'default', 'examples', 'title', 'description'].includes(k))) return null;
      if (!requestFieldTypes.includes(property.type as RequestFieldType)) return null;
      const type = property.type as RequestFieldType;
      if (Object.hasOwn(property, 'default') && !matches(type, property.default)) return null;
      if (property.examples !== undefined && (!Array.isArray(property.examples) || property.examples.some(v => !matches(type, v)))) return null;
      if (['title', 'description'].some(k => property[k] !== undefined && typeof property[k] !== 'string')) return null;
      fields.push({ ...property, name, type, required: required.includes(name) } as RequestField);
    }
    return { root, fields };
  } catch { return null; }
}

export function writeRequestFields(model: RequestFields, fields: RequestField[]): string {
  if (new Set(fields.map(f => f.name)).size !== fields.length) throw new Error('Each field needs a unique name.');
  const properties = Object.fromEntries(fields.map(({ name, required: _required, ...property }) => [name, property]));
  // Keep the original required ordering to avoid unnecessary contract changes.
  const selected = new Set(fields.filter(f => f.required).map(f => f.name));
  const required = [...(Array.isArray(model.root.required) ? model.root.required as string[] : []).filter(n => selected.delete(n)), ...selected];
  return JSON.stringify({ ...model.root, properties, required }, null, 2);
}

export function parseFieldValue(type: RequestFieldType, text: string): unknown {
  if (type === 'string') return text;
  let value: unknown;
  try { value = JSON.parse(text); } catch { throw new Error(type === 'boolean' ? 'Choose true or false.' : 'Enter a valid number.'); }
  if (!matches(type, value) || (typeof value === 'number' && !Number.isFinite(value))) throw new Error(type === 'integer' ? 'Enter a whole number.' : `Enter a valid ${type}.`);
  return value;
}

/** Saved defaults prefill requests; legacy example-only schemas remain usable until updated. */
export function scriptRequestPayload(json: string | null | undefined): string {
  if (!json?.trim()) return '';
  const model = readRequestFields(json);
  return JSON.stringify(Object.fromEntries((model?.fields ?? []).filter(f => Object.hasOwn(f, 'default') || f.examples?.length).map(f => [f.name, Object.hasOwn(f, 'default') ? f.default : f.examples![0]])), null, 2);
}
