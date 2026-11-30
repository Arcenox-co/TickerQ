import { workerRuntimes } from "./worker-runtimes.ts";
import { createContext, useCallback, useContext } from "react";
import type { FunctionInfoDto } from "@/services/api-types";

export const FunctionDirectory = createContext<ReadonlyMap<string, FunctionInfoDto>>(new Map());

export function functionOption(key: string, info?: FunctionInfoDto) {
  const origin = info?.origin;
  const badge = origin ? (workerRuntimes.get(origin.runtime) ?? "Worker")
    : info?.source === "script" ? "Script" : undefined;
  return { value: key, label: origin?.name ?? key, secondary: origin?.worker, badge };
}

export function functionText(key: string, info?: FunctionInfoDto) {
  const option = functionOption(key, info);
  return option.secondary ? [option.label, option.badge, option.secondary].join(" · ") : option.label;
}

export function useFunctionText() {
  const directory = useContext(FunctionDirectory);
  return useCallback((key: string) => functionText(key, directory.get(key)), [directory]);
}

export function splitFunctionName(name: string) {
  const dot = name.lastIndexOf(".");
  return dot > 0 && dot < name.length - 1
    ? { shortName: name.slice(dot + 1), namespace: name.slice(0, dot) }
    : { shortName: name, namespace: "" };
}

interface FunctionGroup {
  key: string;
  heading: string;
  worker?: string;
  runtime?: string;
  order: number;
  items: { key: string; name: string; shortName: string; namespace: string }[];
}

export function groupFunctions(functions: readonly FunctionInfoDto[], search: string) {
  const groups = new Map<string, FunctionGroup>();
  const terms = search.toLowerCase().trim().split(/\s+/).filter(Boolean);
  for (const fn of functions) {
    const { label, secondary: worker, badge } = functionOption(fn.functionName, fn);
    const isRemote = !!worker || fn.source === "remote";
    const heading = isRemote ? "SDK worker" : fn.source === "script" ? "Scripts" : "Scheduler";
    const key = worker ? `worker:${worker}` : heading;
    const runtime = fn.origin?.runtime ?? (fn.source === "code" ? ".NET dotnet C#" : "");
    const searchable = [fn.functionName, label, heading, worker, badge, runtime].join(" ").toLowerCase();
    if (!terms.every(term => searchable.includes(term))) continue;
    let group = groups.get(key);
    if (!group) {
      group = { key, heading, worker, runtime: badge, order: isRemote ? 2 : fn.source === "script" ? 1 : 0, items: [] };
      groups.set(key, group);
    }
    group.items.push({ key: fn.functionName, name: label, ...splitFunctionName(label) });
  }
  for (const group of groups.values()) {
    group.items.sort((a, b) => a.shortName.localeCompare(b.shortName) || a.name.localeCompare(b.name));
  }
  return [...groups.values()].sort((a, b) => a.order - b.order || a.key.localeCompare(b.key));
}
