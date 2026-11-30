import test from "node:test";
import assert from "node:assert/strict";

import {
  bytesToMegabytes, canDeleteLibrary, countDiagnostics, diagnosticLocation, diagnosticRange, diagnosticsToLintMarkers,
  draftEquals, draftFieldErrors, errorMessage, filterScripts, formatBytes, isConflict, libraryKey, libraryUsage,
  libraryUsageLabel, lineStarts, megabytesToBytes, missingLibraries, newDraft, normalizeDraft, prettyJson,
  requestPayloadError, requestSchemaError, scriptStateBadges, scriptStateLabel, toggleLibrary, validateScriptName, versionRows,
} from "../src/lib/scripts.ts";
import type { ScriptDiagnostic, ScriptDraft, ScriptSummary, ScriptVersionInfo } from "../src/services/script-types.ts";

function summary(patch: Partial<ScriptSummary> = {}): ScriptSummary {
  return {
    id: crypto.randomUUID(), name: "Scripts.Nightly", description: "", enabled: true, isPublished: false, publishedVersion: null,
    hasUnpublishedChanges: true, draftIsValid: true, libraries: [], createdAtUtc: "2026-11-15T10:00:00Z", createdBy: "ana",
    updatedAtUtc: "2026-11-15T10:00:00Z", updatedBy: "ana", publishedAtUtc: null, publishedBy: null, version: 1, ...patch,
  };
}

function diagnostic(patch: Partial<ScriptDiagnostic> = {}): ScriptDiagnostic {
  return { severity: "Error", code: "JS0001", message: "Unexpected token", line: null, column: null, ...patch };
}

function version(versionNumber: number, patch: Partial<ScriptVersionInfo> = {}): ScriptVersionInfo {
  return {
    versionNumber, sourceHash: `h${versionNumber}`, sourceBytes: 100, requestContractFingerprint: null,
    publishedAtUtc: "2026-11-15T10:00:00Z", publishedBy: "ana", sourceAvailable: true, ...patch,
  };
}

test("state: a script is a draft until published, then shows its version and what changed since", () => {
  assert.equal(scriptStateLabel(summary()), "Draft");
  assert.equal(scriptStateLabel(summary({ isPublished: true, publishedVersion: 3 })), "Published v3");
  assert.equal(scriptStateLabel(summary({ isPublished: true, publishedVersion: null })), "Published");

  assert.deepEqual(scriptStateBadges(summary()).map(b => b.label), ["Draft"]);
  assert.deepEqual(
    scriptStateBadges(summary({ isPublished: true, publishedVersion: 2, hasUnpublishedChanges: true, enabled: false, draftIsValid: false })).map(b => b.label),
    ["Published v2", "Unpublished changes", "Disabled", "Invalid draft"],
  );
  // An unpublished script always has unpublished changes; "Draft" already says so.
  assert.deepEqual(scriptStateBadges(summary({ hasUnpublishedChanges: true })).map(b => b.label), ["Draft"]);
  assert.deepEqual(scriptStateBadges(summary({ isPublished: true, publishedVersion: 1, hasUnpublishedChanges: false })).map(b => b.tone), ["healthy"]);
});

test("filterScripts searches name, description and libraries, case-insensitively, and sorts by name", () => {
  const scripts = [
    summary({ name: "Scripts.Zeta" }),
    summary({ name: "Scripts.Alpha", description: "Sends the invoice digest" }),
    summary({ name: "Scripts.Beta", libraries: ["lodash"] }),
  ];
  assert.deepEqual(filterScripts(scripts, "").map(s => s.name), ["Scripts.Alpha", "Scripts.Beta", "Scripts.Zeta"]);
  assert.deepEqual(filterScripts(scripts, "INVOICE").map(s => s.name), ["Scripts.Alpha"]);
  assert.deepEqual(filterScripts(scripts, "lodash").map(s => s.name), ["Scripts.Beta"]);
  assert.deepEqual(filterScripts(scripts, "nothing"), []);
});

test("validateScriptName mirrors the server: prefix, then letters, digits and separators", () => {
  assert.equal(validateScriptName("Scripts.Nightly", "Scripts."), null);
  assert.equal(validateScriptName("Scripts.a-b_c.d9", "Scripts."), null);
  assert.equal(validateScriptName("   ", "Scripts."), "A script needs a name.");
  assert.match(validateScriptName("Nightly", "Scripts.")!, /starts with "Scripts\."/);
  assert.match(validateScriptName("Scripts.", "Scripts.")!, /After the prefix/);
  assert.match(validateScriptName("Scripts.9lives", "Scripts.")!, /starting with a letter/);
  assert.match(validateScriptName("Scripts.has space", "Scripts.")!, /After the prefix/);
  assert.match(validateScriptName(`Scripts.${"a".repeat(200)}`, "Scripts.")!, /at most 200/);
  assert.equal(validateScriptName("anything", ""), null);
});

test("lineStarts and diagnosticRange turn 1-based positions into clamped offsets", () => {
  const source = "const a = 1;\nlet broken = ;\r\nreturn a;";
  assert.deepEqual(lineStarts(source), [0, 13, 29]);
  // A column marks the word starting there.
  assert.deepEqual(diagnosticRange({ line: 2, column: 5 }, source), { from: 17, to: 23 });
  // A column on punctuation marks one character.
  assert.deepEqual(diagnosticRange({ line: 2, column: 14 }, source), { from: 26, to: 27 });
  // No column: the whole line, without its CR.
  assert.deepEqual(diagnosticRange({ line: 2, column: null }, source), { from: 13, to: 27 });
  // No line: the first line.
  assert.deepEqual(diagnosticRange({ line: null, column: 4 }, source), { from: 0, to: 12 });
  // Past the end: clamped to the last line, and to its end.
  assert.deepEqual(diagnosticRange({ line: 99, column: 99 }, source), { from: 38, to: 38 });
  assert.deepEqual(diagnosticRange({ line: 0, column: 0 }, source), { from: 0, to: 5 });
  // An empty document still yields a valid empty range.
  assert.deepEqual(diagnosticRange({ line: 3, column: 2 }, ""), { from: 0, to: 0 });
});

test("diagnosticsToLintMarkers maps severities and sorts by position", () => {
  const source = "a\nb\nc";
  const markers = diagnosticsToLintMarkers([
    diagnostic({ severity: "Info", line: 3, column: 1, code: "I1", message: "third" }),
    diagnostic({ severity: "Warning", line: 1, column: 1, code: "W1", message: "first" }),
    diagnostic({ severity: "Error", line: null, column: null, code: "E1", message: "nowhere" }),
  ], source);
  assert.deepEqual(markers, [
    { from: 0, to: 1, severity: "error", message: "nowhere", code: "E1" },
    { from: 0, to: 1, severity: "warning", message: "first", code: "W1" },
    { from: 4, to: 5, severity: "info", message: "third", code: "I1" },
  ]);
  assert.equal(diagnosticLocation({ line: 3, column: 7 }), "Line 3, column 7");
  assert.equal(diagnosticLocation({ line: 3, column: null }), "Line 3");
  assert.equal(diagnosticLocation({ line: null, column: 7 }), "");
  assert.deepEqual(countDiagnostics([diagnostic(), diagnostic({ severity: "Warning" }), diagnostic({ severity: "Warning" }), diagnostic({ severity: "Info" })]),
    { error: 1, warning: 2, info: 1 });
});

test("formatBytes picks the unit and drops trailing zeros", () => {
  assert.equal(formatBytes(0), "0 B");
  assert.equal(formatBytes(512), "512 B");
  assert.equal(formatBytes(1024), "1 KB");
  assert.equal(formatBytes(1536), "1.5 KB");
  assert.equal(formatBytes(2 * 1024 * 1024), "2 MB");
  assert.equal(formatBytes(1.5 * 1024 * 1024 * 1024), "1.5 GB");
  assert.equal(formatBytes(123_456), "121 KB");
  assert.equal(formatBytes(-1), "—");
  assert.equal(bytesToMegabytes(64 * 1024 * 1024), 64);
  assert.equal(bytesToMegabytes(null), null);
  assert.equal(megabytesToBytes(1.5), 1_572_864);
  assert.equal(megabytesToBytes(null), null);
});

test("library helpers: usage from the scripts list, labels, deletion and selection", () => {
  const usage = libraryUsage([
    summary({ name: "Scripts.B", libraries: ["dates", "lodash"] }),
    summary({ name: "Scripts.A", libraries: ["lodash", "lodash"] }),
  ]);
  assert.deepEqual([...usage.entries()], [["dates", ["Scripts.B"]], ["lodash", ["Scripts.A", "Scripts.B"]]]);
  assert.equal(libraryUsageLabel([]), "Not used");
  assert.equal(libraryUsageLabel(["a"]), "1 script");
  assert.equal(libraryUsageLabel(["a", "b"]), "2 scripts");
  assert.equal(canDeleteLibrary({ usedBy: [] }), true);
  assert.equal(canDeleteLibrary({ usedBy: ["Scripts.A"] }), false);
  assert.equal(libraryKey({ name: "lodash", libraryVersion: "4.17.21" }), "lodash@4.17.21");
  assert.equal(libraryKey({ name: "lodash", libraryVersion: "" }), "lodash");
  assert.deepEqual(missingLibraries(["lodash", "gone"], [{ name: "lodash" }]), ["gone"]);
  assert.deepEqual(toggleLibrary(["a", "b"], "c", true), ["a", "b", "c"]);
  assert.deepEqual(toggleLibrary(["a", "b"], "a", true), ["b", "a"]);
  assert.deepEqual(toggleLibrary(["a", "b"], "a", false), ["b"]);
});

test("draftEquals ignores what the server omits but not what the user changed", () => {
  const base: ScriptDraft = {
    source: "export default async function run(ctx) {}", description: "", requestSchemaJson: null, requestRequired: false,
    libraries: ["lodash"], timeoutSeconds: null, maxStatements: null, memoryLimitBytes: null, maxConcurrency: 0,
  };
  assert.equal(draftEquals(base, { ...base }), true);
  // Absent members and empty schema text count as null.
  assert.equal(draftEquals(base, { source: base.source, libraries: ["lodash"], requestSchemaJson: "  " } as Partial<ScriptDraft>), true);
  assert.equal(draftEquals(base, { ...base, source: base.source + "\n" }), false);
  assert.equal(draftEquals(base, { ...base, libraries: [] }), false);
  assert.equal(draftEquals(base, { ...base, libraries: ["lodash", "dates"] }), false);
  assert.equal(draftEquals({ ...base, libraries: ["a", "b"] }, { ...base, libraries: ["b", "a"] }), false);
  assert.equal(draftEquals(base, { ...base, timeoutSeconds: 30 }), false);
  assert.equal(draftEquals(base, { ...base, maxConcurrency: 2 }), false);
  assert.deepEqual(normalizeDraft(null), {
    source: "", description: "", requestSchemaJson: null, requestRequired: false, libraries: [],
    timeoutSeconds: null, maxStatements: null, memoryLimitBytes: null, maxConcurrency: 0,
  });
  assert.equal(newDraft({ template: "// start" }).source, "// start");
  assert.equal(newDraft(null).source, "");
});

test("request schema and payload text are checked before they are sent", () => {
  assert.equal(requestSchemaError(null), null);
  assert.equal(requestSchemaError("  "), null);
  assert.equal(requestSchemaError('{"type":"object"}'), null);
  assert.match(requestSchemaError("[1]")!, /JSON object/);
  assert.match(requestSchemaError("{nope")!, /valid JSON/);
  assert.equal(requestPayloadError(""), null);
  assert.equal(requestPayloadError("[1, 2]"), null);
  assert.match(requestPayloadError("{")!, /valid JSON/);
});

test("draftFieldErrors names each limit the server would reject", () => {
  const draft = newDraft(null);
  assert.deepEqual(draftFieldErrors(draft, { maxTimeoutSeconds: 300 }), {});
  assert.deepEqual(Object.keys(draftFieldErrors({
    ...draft, requestSchemaJson: "{", timeoutSeconds: 0, maxStatements: 1.5, memoryLimitBytes: 10, maxConcurrency: -1,
  }, { maxTimeoutSeconds: 300 })), ["requestSchemaJson", "timeoutSeconds", "maxStatements", "memoryLimitBytes", "maxConcurrency"]);
  assert.match(draftFieldErrors({ ...draft, timeoutSeconds: 301 }, { maxTimeoutSeconds: 300 }).timeoutSeconds!, /at most 300/);
  // Without capabilities, no upper bound is known.
  assert.deepEqual(draftFieldErrors({ ...draft, timeoutSeconds: 10_000 }, null), {});
});

test("versionRows lists each published version once, newest first, flagging the live one", () => {
  const rows = versionRows({
    summary: summary({ isPublished: true, publishedVersion: 3 }),
    publishedVersionInfo: version(3),
    history: [version(1, { sourceAvailable: false }), version(2), version(3)],
  });
  assert.deepEqual(rows.map(r => [r.versionNumber, r.current, r.sourceAvailable]), [[3, true, true], [2, false, true], [1, false, false]]);
  assert.deepEqual(versionRows({ summary: summary(), publishedVersionInfo: null, history: [] }), []);
});

test("isConflict recognises the API's 409 by its status", () => {
  assert.equal(isConflict(Object.assign(new Error("409 Conflict"), { status: 409 })), true);
  assert.equal(isConflict(Object.assign(new Error("400"), { status: 400 })), false);
  assert.equal(isConflict(new Error("plain")), false);
  assert.equal(isConflict(null), false);
  assert.equal(errorMessage(new Error("boom")), "boom");
  assert.equal(errorMessage("boom"), "Unknown error");
});

test("prettyJson formats JSON results and leaves other text alone", () => {
  assert.equal(prettyJson('{"a":1,"b":[1,2]}'), '{\n  "a": 1,\n  "b": [\n    1,\n    2\n  ]\n}');
  assert.equal(prettyJson("not json"), "not json");
  assert.equal(prettyJson(null), "");
  assert.equal(prettyJson(""), "");
});
