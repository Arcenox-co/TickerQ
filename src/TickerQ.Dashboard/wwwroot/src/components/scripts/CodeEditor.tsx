import { useEffect, useRef, useState } from "react";
import { Compartment, EditorState } from "@codemirror/state";
import { EditorView } from "@codemirror/view";
import { basicSetup } from "codemirror";
import { javascript } from "@codemirror/lang-javascript";
import { lintGutter, setDiagnostics, type Diagnostic } from "@codemirror/lint";
import { defaultHighlightStyle, HighlightStyle, syntaxHighlighting } from "@codemirror/language";

import type { LintMarker } from "@/lib/scripts";
import { cn } from "@/lib/utils";
import "./code-editor.css";

export interface CodeEditorProps {
  value: string;
  onChange?: (value: string) => void;
  readOnly?: boolean;
  /** Server diagnostics as offsets into the text they were produced for; the editor keeps them in place while the text changes. */
  markers?: readonly LintMarker[];
  className?: string;
  ariaLabel?: string;
}

type TagSpec = (typeof defaultHighlightStyle.specs)[number]["tag"];

function tagsOf(tag: TagSpec): readonly unknown[] {
  return Array.isArray(tag) ? (tag as readonly unknown[]) : [tag];
}

// Tokens get a class named after their lezer tag, and code-editor.css colors each class for both themes. Reusing
// the default style's tag list keeps every token the stock highlighter knows, without importing @lezer/highlight.
const tokenClasses = HighlightStyle.define(
  defaultHighlightStyle.specs.flatMap(spec =>
    tagsOf(spec.tag).map(tag => ({
      tag: tag as TagSpec,
      class: `cm-tok-${String(tag).replace(/[^A-Za-z0-9]+/g, "-").replace(/-+$/, "")}`,
    })),
  ),
);

/** Editor chrome from the app's CSS variables, so it matches the surrounding card in either theme. */
function chrome(dark: boolean) {
  return EditorView.theme({
    "&": { height: "100%", fontSize: "12px", backgroundColor: "hsl(var(--card))", color: "hsl(var(--foreground))" },
    ".cm-scroller": { fontFamily: "ui-monospace, SFMono-Regular, Menlo, Consolas, monospace", lineHeight: "1.6", overflow: "auto" },
    ".cm-content": { caretColor: "hsl(var(--primary))", padding: "8px 0" },
    ".cm-gutters": {
      backgroundColor: "hsl(var(--muted) / 0.35)",
      color: "hsl(var(--muted-foreground) / 0.8)",
      borderRight: "1px solid hsl(var(--border))",
    },
    ".cm-activeLine": { backgroundColor: "hsl(var(--muted) / 0.35)" },
    ".cm-activeLineGutter": { backgroundColor: "hsl(var(--muted) / 0.5)" },
    "&.cm-focused": { outline: "none" },
    ".cm-cursor, .cm-dropCursor": { borderLeftColor: "hsl(var(--primary))" },
    "&.cm-focused > .cm-scroller > .cm-selectionLayer .cm-selectionBackground, .cm-selectionBackground": {
      backgroundColor: "hsl(var(--primary) / 0.22)",
    },
    ".cm-selectionMatch": { backgroundColor: "hsl(var(--primary) / 0.14)" },
    "&.cm-focused .cm-matchingBracket": { backgroundColor: "hsl(var(--primary) / 0.18)", outline: "1px solid hsl(var(--primary) / 0.5)" },
    ".cm-tooltip": {
      backgroundColor: "hsl(var(--popover))",
      color: "hsl(var(--popover-foreground))",
      border: "1px solid hsl(var(--border))",
      borderRadius: "6px",
    },
    ".cm-tooltip.cm-tooltip-autocomplete > ul > li[aria-selected]": {
      backgroundColor: "hsl(var(--accent))",
      color: "hsl(var(--accent-foreground))",
    },
    ".cm-tooltip-lint": { padding: "2px 0" },
    ".cm-diagnostic": { padding: "3px 8px" },
    ".cm-panels": { backgroundColor: "hsl(var(--card))", color: "hsl(var(--foreground))" },
    ".cm-panels.cm-panels-bottom": { borderTop: "1px solid hsl(var(--border))" },
    ".cm-searchMatch": { backgroundColor: "hsl(var(--status-warning) / 0.25)" },
    ".cm-searchMatch.cm-searchMatch-selected": { backgroundColor: "hsl(var(--status-warning) / 0.45)" },
  }, { dark });
}

function editableExtensions(readOnly: boolean) {
  return [EditorState.readOnly.of(readOnly), EditorView.editable.of(!readOnly)];
}

/**
 * CodeMirror 6 wrapped as a controlled React input. The view is created once; later `value`, `readOnly` and
 * `markers` changes are pushed into it, and edits come back through `onChange`.
 */
export function CodeEditor({ value, onChange, readOnly = false, markers, className, ariaLabel }: CodeEditorProps) {
  const host = useRef<HTMLDivElement>(null);
  const view = useRef<EditorView | null>(null);
  const latestOnChange = useRef(onChange);
  const [editable] = useState(() => new Compartment());

  useEffect(() => {
    latestOnChange.current = onChange;
  }, [onChange]);

  useEffect(() => {
    const parent = host.current;
    if (!parent) return;
    const dark = document.documentElement.classList.contains("dark");
    const instance = new EditorView({
      parent,
      state: EditorState.create({
        doc: value,
        extensions: [
          basicSetup,
          javascript(),
          syntaxHighlighting(tokenClasses),
          lintGutter(),
          chrome(dark),
          editable.of(editableExtensions(readOnly)),
          EditorView.updateListener.of(update => {
            if (update.docChanged) latestOnChange.current?.(update.state.doc.toString());
          }),
        ],
      }),
    });
    view.current = instance;
    return () => {
      instance.destroy();
      view.current = null;
    };
    // The view is created once with the first props; the effects below push later values into it.
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, []);

  // An outside change to `value` (reload, restore) replaces the text; our own edits already match and are skipped.
  useEffect(() => {
    const instance = view.current;
    if (!instance) return;
    const current = instance.state.doc.toString();
    if (current !== value) instance.dispatch({ changes: { from: 0, to: current.length, insert: value } });
  }, [value]);

  useEffect(() => {
    view.current?.dispatch({ effects: editable.reconfigure(editableExtensions(readOnly)) });
  }, [readOnly, editable]);

  useEffect(() => {
    const instance = view.current;
    if (!instance) return;
    const length = instance.state.doc.length;
    const diagnostics: Diagnostic[] = (markers ?? []).map(marker => {
      const from = Math.max(0, Math.min(marker.from, length));
      return {
        from,
        to: Math.max(from, Math.min(marker.to, length)),
        severity: marker.severity,
        message: marker.message,
        source: marker.code || undefined,
      };
    });
    instance.dispatch(setDiagnostics(instance.state, diagnostics));
  }, [markers]);

  return (
    <div
      ref={host}
      role="region"
      aria-label={ariaLabel ?? "Code editor"}
      className={cn("h-full min-h-0 overflow-hidden text-sm", className)}
    />
  );
}
