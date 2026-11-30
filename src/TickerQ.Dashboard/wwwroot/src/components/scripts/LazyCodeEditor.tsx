import { lazy, Suspense } from "react";
import { Loader2 } from "lucide-react";

import type { CodeEditorProps } from "./CodeEditor";

// CodeMirror is only needed once an editor opens, so it stays out of the route chunk until then.
const CodeEditor = lazy(() => import("./CodeEditor").then(module => ({ default: module.CodeEditor })));

export function LazyCodeEditor(props: CodeEditorProps) {
  return (
    <Suspense
      fallback={
        <div role="status" className="flex h-full min-h-[320px] items-center justify-center gap-2 text-xs text-muted-foreground">
          <Loader2 aria-hidden className="size-4 animate-spin" /> Loading editor…
        </div>
      }
    >
      <CodeEditor {...props} />
    </Suspense>
  );
}
