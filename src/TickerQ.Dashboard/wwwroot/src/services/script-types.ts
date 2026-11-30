// TypeScript shapes mirroring TickerQ.Utilities.Scripting contracts (camelCase keys, enums as strings).
//
// The script endpoints serialize with WhenWritingNull, so every `| null` member below may also be absent from the
// JSON. Read them with `??` rather than `=== null`.
import type { TickerStatus } from "./api-types";

export type ScriptDiagnosticSeverity = "Error" | "Warning" | "Info";

export interface ScriptDiagnostic {
  severity: ScriptDiagnosticSeverity;
  code: string;
  message: string;
  /** 1-based line in the script source, when the diagnostic has a position. */
  line: number | null;
  /** 1-based column, when the diagnostic has a position. */
  column: number | null;
}

export interface ScriptValidationResult {
  isValid: boolean;
  diagnostics: ScriptDiagnostic[];
  entryPointFound: boolean;
  sourceBytes: number;
  requestContractFingerprint: string | null;
  validatedAtUtc: string;
}

export interface ScriptDraft {
  source: string;
  description: string;
  /** JSON schema of the request payload, or null when the script takes none. */
  requestSchemaJson: string | null;
  requestRequired: boolean;
  /** Library names (ScriptLibrarySummary.name) loaded before the script runs. */
  libraries: string[];
  /** Null falls back to the capability default; the server clamps to maxTimeoutSeconds. */
  timeoutSeconds: number | null;
  maxStatements: number | null;
  memoryLimitBytes: number | null;
  /** Concurrent runs allowed per node; 0 or less means no limit. */
  maxConcurrency: number;
}

export interface ScriptVersionInfo {
  versionNumber: number;
  sourceHash: string;
  sourceBytes: number;
  requestContractFingerprint: string | null;
  publishedAtUtc: string;
  publishedBy: string;
  /** False once the source of an old version has been pruned; it cannot be restored then. */
  sourceAvailable: boolean;
}

export interface ScriptSummary {
  id: string;
  name: string;
  description: string;
  enabled: boolean;
  isPublished: boolean;
  publishedVersion: number | null;
  hasUnpublishedChanges: boolean;
  draftIsValid: boolean;
  libraries: string[];
  createdAtUtc: string;
  createdBy: string;
  updatedAtUtc: string;
  updatedBy: string;
  publishedAtUtc: string | null;
  publishedBy: string | null;
  /** Optimistic-concurrency token: send it as expectedVersion with every change. */
  version: number;
}

export interface ScriptDetail {
  summary: ScriptSummary;
  draft: ScriptDraft;
  draftValidation: ScriptValidationResult | null;
  published: ScriptDraft | null;
  publishedVersionInfo: ScriptVersionInfo | null;
  history: ScriptVersionInfo[];
}

export interface ScriptCapabilities {
  functionNamePrefix: string;
  maxSourceBytes: number;
  maxLibraryBytes: number;
  defaultTimeoutSeconds: number;
  maxTimeoutSeconds: number;
  defaultMaxStatements: number;
  defaultMemoryLimitBytes: number;
  httpAllowedHosts: string[];
  /** TypeScript declarations of the `ctx` API a script can use. */
  typings: string;
  /** Source a new script starts from. */
  template: string;
}

export interface ScriptListResponse {
  /** False when the TickerQ.Scripting package is not registered. */
  available: boolean;
  canManage: boolean;
  capabilities: ScriptCapabilities | null;
  scripts: ScriptSummary[];
}

export interface ScriptLibrarySummary {
  id: string;
  name: string;
  libraryVersion: string;
  description: string;
  sourceHash: string;
  sourceBytes: number;
  globals: string[];
  addedAtUtc: string;
  addedBy: string;
  /** Names of the scripts that reference this library. */
  usedBy: string[];
  version: number;
}

export interface ScriptLibraryDetail {
  summary: ScriptLibrarySummary;
  source: string;
}

export interface ScriptLibraryListResponse {
  available: boolean;
  canManage: boolean;
  libraries: ScriptLibrarySummary[];
}

export interface ScriptLibraryInput {
  name: string;
  libraryVersion: string;
  description: string;
  source: string;
}

export interface ScriptLibraryValidationResult {
  isValid: boolean;
  diagnostics: ScriptDiagnostic[];
  globals: string[];
  sourceBytes: number;
  sourceHash: string;
  loadMilliseconds: number;
}

export interface ScriptTestRunRequest {
  /** The draft to run; omit to run the saved draft. */
  draft?: ScriptDraft | null;
  /** Base64 of the UTF-8 request JSON, as encodeRequestPayload returns. */
  request?: string | null;
  timeoutSeconds?: number | null;
}

export interface ScriptTestRunResult {
  executionId: string;
  status: TickerStatus;
  success: boolean;
  error: string | null;
  elapsedMilliseconds: number;
  resultJson: string | null;
}
