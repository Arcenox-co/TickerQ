import { useSearchParams } from "react-router-dom";
import type { FunctionInfoDto } from "@/services/api-types";

export function functionWorker(fn: FunctionInfoDto) {
  const separator = fn.functionName.lastIndexOf("@");
  return fn.origin?.worker ?? (separator > 0 ? fn.functionName.slice(separator + 1) : "");
}

export function useFunctionNodeFilter() {
  const [params, setParams] = useSearchParams();
  function setNode(node: string | null) {
    setParams(current => {
      const next = new URLSearchParams(current);
      if (node === null) next.delete("worker");
      else next.set("worker", node);
      return next;
    }, { replace: true });
  }
  return [params.get("worker"), setNode] as const;
}
