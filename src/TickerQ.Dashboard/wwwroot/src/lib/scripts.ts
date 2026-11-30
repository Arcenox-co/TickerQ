// Pure helpers for the Scripts page: state labels, editor markers, sizes, library usage and draft comparison.
// Relative imports only: test/scripts.test.ts loads this file with node's test runner, outside Vite.
import type {
  ScriptCapabilities,
  ScriptDetail,
  ScriptDiagnostic,
  ScriptDiagnosticSeverity,
  ScriptDraft,
  ScriptLibrarySummary,
  ScriptSummary,
  ScriptVersionInfo,
} from "../services/script-types";

// ===== State =====

export type ScriptStateTone = "muted" | "healthy" | "warning" | "cancelled" | "error";

export interface ScriptStateBadge {
  label: string;
  tone: ScriptStateTone;
}

type StateFields = Pick<ScriptSummary, "isPublished" | "publishedVersion" | "hasUnpublishedChanges" | "enabled" | "draftIsValid">;

/** The publication state: "Draft" until the first publish, then "Published vN". */
export function scriptStateLabel(summary: Pick<StateFields, "isPublished" | "publishedVersion">): string {
  if (!summary.isPublished) return "Draft";
  return summary.publishedVersion != null ? `Published v${summary.publishedVersion}` : "Published";
}

/** Every badge a row shows: the publication state first, then what else the viewer should know. */
export function scriptStateBadges(summary: StateFields): ScriptStateBadge[] {
  const badges: ScriptStateBadge[] = [{ label: scriptStateLabel(summary), tone: summary.isPublished ? "healthy" : "muted" }];
  if (summary.isPublished && summary.hasUnpublishedChanges) badges.push({ label: "Unpublished changes", tone: "warning" });
  if (!summary.enabled) badges.push({ label: "Disabled", tone: "cancelled" });
  if (!summary.draftIsValid) badges.push({ label: "Invalid draft", tone: "error" });
  return badges;
}

/** Scripts matching the search (name, description or a library), sorted by name. */
export function filterScripts(scripts: readonly ScriptSummary[], search: string): ScriptSummary[] {
  const needle = search.trim().toLowerCase();
  const matches = needle
    ? scripts.filter(s => [s.name, s.description, ...s.libraries].some(v => v.toLowerCase().includes(needle)))
    : [...scripts];
  return matches.sort((a, b) => a.name.localeCompare(b.name));
}

// ===== Names =====

const NAME_REST = /^[A-Za-z][A-Za-z0-9_\-.]*$/;

/** Mirrors the server's rules so the dialog can say what is wrong before the request; null when the name is fine. */
export function validateScriptName(name: string, prefix: string): string | null {
  const value = name.trim();
  if (!value) return "A script needs a name.";
  if (value.length > 200) return "A script name is at most 200 characters.";
  if (prefix && !value.startsWith(prefix)) return `A script name starts with "${prefix}".`;
  const rest = value.slice(prefix.length);
  if (!rest || !NAME_REST.test(rest)) return "After the prefix, use letters, digits, '_', '-' and '.' separators, starting with a letter.";
  return null;
}

// ===== Diagnostics and editor markers =====

export type LintSeverity = "error" | "warning" | "info";

/** A diagnostic placed in the source text as 0-based offsets, the shape CodeMirror's lint extension takes. */
export interface LintMarker {
  from: number;
  to: number;
  severity: LintSeverity;
  message: string;
  code: string;
}

const SEVERITIES: Record<ScriptDiagnosticSeverity, LintSeverity> = { Error: "error", Warning: "warning", Info: "info" };

export function lintSeverity(severity: ScriptDiagnosticSeverity): LintSeverity {
  return SEVERITIES[severity] ?? "error";
}

/** Offset at which each line starts; index 0 is line 1. */
export function lineStarts(source: string): number[] {
  const starts = [0];
  for (let i = 0; i < source.length; i++) if (source.charCodeAt(i) === 10) starts.push(i + 1);
  return starts;
}

/**
 * Where a diagnostic sits: the server's 1-based line and column become 0-based offsets, clamped to the text. Without a
 * line it marks the first line; without a column, the whole line; with one, the word starting there.
 */
export function diagnosticRange(diagnostic: Pick<ScriptDiagnostic, "line" | "column">, source: string): { from: number; to: number } {
  const starts = lineStarts(source);
  const lineIndex = diagnostic.line == null ? 0 : Math.min(Math.max(Math.trunc(diagnostic.line), 1), starts.length) - 1;
  const lineStart = starts[lineIndex];
  const lineBreak = lineIndex + 1 < starts.length ? starts[lineIndex + 1] - 1 : source.length;
  const lineEnd = lineBreak > lineStart && source.charCodeAt(lineBreak - 1) === 13 ? lineBreak - 1 : lineBreak;
  // A column without a line says nothing about where the problem is.
  if (diagnostic.line == null || diagnostic.column == null) return { from: lineStart, to: lineEnd };
  const from = Math.min(lineStart + Math.max(Math.trunc(diagnostic.column), 1) - 1, lineEnd);
  const word = /^[\w$]+/.exec(source.slice(from, lineEnd));
  const to = word ? from + word[0].length : Math.min(from + 1, lineEnd);
  return { from, to };
}

const SEVERITY_RANK: Record<LintSeverity, number> = { error: 0, warning: 1, info: 2 };

/** Markers for the editor, sorted by position, the most severe first at the same spot. */
export function diagnosticsToLintMarkers(diagnostics: readonly ScriptDiagnostic[], source: string): LintMarker[] {
  return diagnostics
    .map(d => ({ ...diagnosticRange(d, source), severity: lintSeverity(d.severity), message: d.message, code: d.code }))
    .sort((a, b) => a.from - b.from || a.to - b.to || SEVERITY_RANK[a.severity] - SEVERITY_RANK[b.severity]);
}

/** "Line 3, column 5", "Line 3", or "" for a diagnostic without a position. */
export function diagnosticLocation(diagnostic: Pick<ScriptDiagnostic, "line" | "column">): string {
  if (diagnostic.line == null) return "";
  return diagnostic.column == null ? `Line ${diagnostic.line}` : `Line ${diagnostic.line}, column ${diagnostic.column}`;
}

export function countDiagnostics(diagnostics: readonly ScriptDiagnostic[]): Record<LintSeverity, number> {
  const counts: Record<LintSeverity, number> = { error: 0, warning: 0, info: 0 };
  for (const d of diagnostics) counts[lintSeverity(d.severity)]++;
  return counts;
}

// ===== Sizes =====

export const BYTES_PER_MB = 1024 * 1024;

/** "512 B", "1.5 KB", "2 MB": at most two decimals, trailing zeros dropped. */
export function formatBytes(bytes: number): string {
  if (!Number.isFinite(bytes) || bytes < 0) return "—";
  if (bytes < 1024) return `${Math.round(bytes)} B`;
  const units = ["KB", "MB", "GB", "TB"];
  let value = bytes / 1024;
  let unit = 0;
  while (value >= 1024 && unit < units.length - 1) {
    value /= 1024;
    unit++;
  }
  const text = value >= 100 ? value.toFixed(0) : value >= 10 ? value.toFixed(1) : value.toFixed(2);
  return `${text.includes(".") ? text.replace(/\.?0+$/, "") : text} ${units[unit]}`;
}

export function bytesToMegabytes(bytes: number | null | undefined): number | null {
  return bytes == null ? null : Math.round((bytes / BYTES_PER_MB) * 100) / 100;
}

export function megabytesToBytes(megabytes: number | null | undefined): number | null {
  return megabytes == null || !Number.isFinite(megabytes) ? null : Math.round(megabytes * BYTES_PER_MB);
}

// ===== Libraries =====

/** Library name → names of the scripts that list it, from the scripts list. */
export function libraryUsage(scripts: readonly Pick<ScriptSummary, "name" | "libraries">[]): Map<string, string[]> {
  const usage = new Map<string, string[]>();
  for (const script of scripts) {
    for (const library of script.libraries) {
      const users = usage.get(library) ?? [];
      if (!users.includes(script.name)) users.push(script.name);
      usage.set(library, users);
    }
  }
  for (const users of usage.values()) users.sort((a, b) => a.localeCompare(b));
  return usage;
}

/** "Not used", "1 script" or "3 scripts". */
export function libraryUsageLabel(usedBy: readonly string[]): string {
  if (usedBy.length === 0) return "Not used";
  return usedBy.length === 1 ? "1 script" : `${usedBy.length} scripts`;
}

/** A library can only go once no script lists it; the server answers 409 otherwise. */
export function canDeleteLibrary(library: Pick<ScriptLibrarySummary, "usedBy">): boolean {
  return library.usedBy.length === 0;
}

/** "name@version", or just the name without a version. */
export function libraryKey(library: Pick<ScriptLibrarySummary, "name" | "libraryVersion">): string {
  return library.libraryVersion ? `${library.name}@${library.libraryVersion}` : library.name;
}

/** Libraries a draft lists that no longer exist, so the panel can show them instead of dropping them silently. */
export function missingLibraries(selected: readonly string[], libraries: readonly Pick<ScriptLibrarySummary, "name">[]): string[] {
  const known = new Set(libraries.map(l => l.name));
  return selected.filter(name => !known.has(name));
}

/** The selection with `name` added or removed, keeping order and without duplicates. */
export function toggleLibrary(selected: readonly string[], name: string, on: boolean): string[] {
  const without = selected.filter(n => n !== name);
  return on ? [...without, name] : without;
}

// ===== Drafts =====

/** A draft with every optional member present, so comparisons and requests do not depend on what the server omitted. */
export function normalizeDraft(draft: Partial<ScriptDraft> | null | undefined): ScriptDraft {
  return {
    source: draft?.source ?? "",
    description: draft?.description ?? "",
    requestSchemaJson: draft?.requestSchemaJson?.trim() ? draft.requestSchemaJson : null,
    requestRequired: draft?.requestRequired ?? false,
    libraries: [...(draft?.libraries ?? [])],
    timeoutSeconds: draft?.timeoutSeconds ?? null,
    maxStatements: draft?.maxStatements ?? null,
    memoryLimitBytes: draft?.memoryLimitBytes ?? null,
    maxConcurrency: draft?.maxConcurrency ?? 0,
  };
}

/** True when saving `b` over `a` would change nothing. Library order matters: libraries load in that order. */
export function draftEquals(a: Partial<ScriptDraft> | null | undefined, b: Partial<ScriptDraft> | null | undefined): boolean {
  const x = normalizeDraft(a);
  const y = normalizeDraft(b);
  return x.source === y.source
    && x.description === y.description
    && x.requestSchemaJson === y.requestSchemaJson
    && x.requestRequired === y.requestRequired
    && x.libraries.length === y.libraries.length
    && x.libraries.every((name, i) => name === y.libraries[i])
    && x.timeoutSeconds === y.timeoutSeconds
    && x.maxStatements === y.maxStatements
    && x.memoryLimitBytes === y.memoryLimitBytes
    && x.maxConcurrency === y.maxConcurrency;
}

/** What a new script starts from: the host's template and no limits of its own. */
export function newDraft(capabilities: Pick<ScriptCapabilities, "template"> | null | undefined): ScriptDraft {
  return normalizeDraft({ source: capabilities?.template ?? "" });
}

/** Null when the schema text is empty or a JSON object; otherwise what is wrong with it. */
export function requestSchemaError(text: string | null | undefined): string | null {
  if (!text?.trim()) return null;
  try {
    const value: unknown = JSON.parse(text);
    return value !== null && typeof value === "object" && !Array.isArray(value) ? null : "The request schema must be a JSON object.";
  } catch {
    return "The request schema must be valid JSON.";
  }
}

/** Null when the test payload is empty or valid JSON. */
export function requestPayloadError(text: string | null | undefined): string | null {
  if (!text?.trim()) return null;
  try {
    JSON.parse(text);
    return null;
  } catch {
    return "The request must be valid JSON.";
  }
}

export type DraftField = "requestSchemaJson" | "timeoutSeconds" | "maxStatements" | "memoryLimitBytes" | "maxConcurrency";

/** Field-level problems the server would reject, keyed by field; empty when the draft can be sent. */
export function draftFieldErrors(
  draft: ScriptDraft,
  capabilities: Pick<ScriptCapabilities, "maxTimeoutSeconds"> | null | undefined,
): Partial<Record<DraftField, string>> {
  const errors: Partial<Record<DraftField, string>> = {};
  const schema = requestSchemaError(draft.requestSchemaJson);
  if (schema) errors.requestSchemaJson = schema;
  const maxTimeout = capabilities?.maxTimeoutSeconds ?? 0;
  if (draft.timeoutSeconds != null && (!Number.isInteger(draft.timeoutSeconds) || draft.timeoutSeconds < 1))
    errors.timeoutSeconds = "Use a whole number of seconds, at least 1.";
  else if (draft.timeoutSeconds != null && maxTimeout > 0 && draft.timeoutSeconds > maxTimeout)
    errors.timeoutSeconds = `The host allows at most ${maxTimeout} seconds.`;
  if (draft.maxStatements != null && (!Number.isInteger(draft.maxStatements) || draft.maxStatements < 1))
    errors.maxStatements = "Use a whole number, at least 1.";
  if (draft.memoryLimitBytes != null && (!Number.isFinite(draft.memoryLimitBytes) || draft.memoryLimitBytes < BYTES_PER_MB))
    errors.memoryLimitBytes = "Use at least 1 MB.";
  if (!Number.isInteger(draft.maxConcurrency) || draft.maxConcurrency < 0)
    errors.maxConcurrency = "Use a whole number; 0 means no limit.";
  return errors;
}

// ===== Versions =====

export interface VersionRow extends ScriptVersionInfo {
  /** True for the version that runs now. */
  current: boolean;
}

/** Every published version once, newest first, with the live one flagged. */
export function versionRows(detail: Pick<ScriptDetail, "summary" | "publishedVersionInfo" | "history">): VersionRow[] {
  const byNumber = new Map<number, ScriptVersionInfo>();
  for (const version of [...(detail.history ?? []), ...(detail.publishedVersionInfo ? [detail.publishedVersionInfo] : [])])
    byNumber.set(version.versionNumber, version);
  const current = detail.summary.publishedVersion ?? detail.publishedVersionInfo?.versionNumber ?? null;
  return [...byNumber.values()]
    .sort((a, b) => b.versionNumber - a.versionNumber)
    .map(version => ({ ...version, current: version.versionNumber === current }));
}

// ===== Errors and output =====

/** True for the API's 409: the script changed since it was loaded, or a library is still in use. */
export function isConflict(error: unknown): boolean {
  return typeof error === "object" && error !== null && (error as { status?: unknown }).status === 409;
}

export function errorMessage(error: unknown): string {
  return error instanceof Error ? error.message : "Unknown error";
}

/** Pretty-printed when the text is JSON, verbatim otherwise; empty for nothing. */
export function prettyJson(text: string | null | undefined): string {
  if (!text) return "";
  try {
    return JSON.stringify(JSON.parse(text), null, 2);
  } catch {
    return text;
  }
}
