import { useState, type ComponentProps } from "react";
import { ConfirmDialog } from "./ConfirmDialog";
import { RequestPayloadEditor, validateRequestPayload } from "./RequestPayloadEditor";
import { decodeRequestPayload, encodeRequestPayload } from "@/lib/request-payload";
import { isRawPayloadJsonValid } from "@/lib/request-schema";
import { useAllFunctions, useCronOccurrenceRequest, useTimeTickerRequest } from "@/services/hooks";
import type { JobRequestTarget } from "@/services/dashboard-api";

type Props = Omit<ComponentProps<typeof ConfirmDialog>, "onConfirm"> & {
  action?: "rerun" | "duplicate";
  id: string;
  functionName: string;
  occurrence?: boolean;
  chainRootId?: string | null;
  onConfirm: (target: JobRequestTarget) => void | Promise<void>;
};

export function JobRequestDialog(props: Props) {
  return props.open ? <OpenJobRequestDialog key={props.id} {...props} /> : null;
}

function OpenJobRequestDialog({ id, action = "rerun", occurrence, chainRootId, functionName, onConfirm, children, ...dialog }: Props) {
  const functions = useAllFunctions();
  const fn = functions.data?.find(item => item.functionName === functionName);
  const acceptsRequest = !!(fn?.requestContract || fn?.requestType);
  const time = useTimeTickerRequest(occurrence ? chainRootId ?? null : id, acceptsRequest);
  const cron = useCronOccurrenceRequest(occurrence && !chainRootId ? id : null, acceptsRequest);
  const saved = occurrence && !chainRootId ? cron : time;
  const [draft, setDraft] = useState<string>();
  const [valid, setValid] = useState(true);
  const original = decodeRequestPayload(saved.data?.payload);
  const value = draft ?? original;
  const changed = draft !== undefined && draft !== original;
  const error = changed && (!isRawPayloadJsonValid(value) ? "Enter valid JSON." : validateRequestPayload(fn, value));

  const destination = action === "duplicate" ? "the copy" : occurrence ? "this occurrence" : "this job";

  function restore() {
    setDraft(undefined);
    setValid(true);
  }

  return (
    <ConfirmDialog {...dialog} confirmDisabled={!valid || !!error}
      onConfirm={() => onConfirm(changed ? { id, body: { function: functionName, request: encodeRequestPayload(value) } } : id)}>
      {children}
      {acceptsRequest && saved.data ? (
        <div className="min-w-0 space-y-2">
          <RequestPayloadEditor functionInfo={fn} value={value} onChange={setDraft}
            onValidityChange={setValid} error={error || undefined} />
          {changed || !valid ? (
            <div className="flex flex-wrap items-baseline justify-between gap-1 text-xs">
              <span className="text-muted-foreground">Changes apply to {destination}.</span>
              <button type="button" className="text-primary underline" onClick={restore}>Use saved request</button>
            </div>
          ) : null}
        </div>
      ) : functions.isError || (acceptsRequest && saved.isError) ? (
        <p className="text-xs text-muted-foreground">
          The request editor couldn’t load. You can continue with the saved request.{" "}
          <button type="button" className="text-primary underline" onClick={() => void (functions.isError ? functions.refetch() : saved.refetch())}>Reload editor</button>
        </p>
      ) : functions.isPending || (acceptsRequest && saved.isPending) ? (
        <p role="status" className="text-xs text-muted-foreground">Loading saved request…</p>
      ) : null}
    </ConfirmDialog>
  );
}
