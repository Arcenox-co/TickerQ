import { useMutation, useQueryClient } from "@tanstack/react-query";
import { toast } from "sonner";

import { dashboardApi } from "@/services/dashboard-api";
import { qk } from "@/services/hooks";
import type {
  ScriptDetail, ScriptDraft, ScriptLibraryInput, ScriptLibraryListResponse, ScriptListResponse, ScriptTestRunRequest,
} from "@/services/script-types";
import { errorMessage, isConflict } from "@/lib/scripts";

/**
 * Every change to one script. Each answer carries the fresh detail, which replaces the cached detail and its row in
 * the list; a 409 means the script changed elsewhere, so the detail is refetched and the user told.
 */
export function useScriptActions(id: string | null) {
  const queryClient = useQueryClient();
  const scriptId = id ?? "";

  const store = (detail: ScriptDetail) => {
    queryClient.setQueryData<ScriptDetail>(qk.script(detail.summary.id), detail);
    queryClient.setQueryData<ScriptListResponse>(qk.scripts, list => {
      if (!list) return list;
      const known = list.scripts.some(s => s.id === detail.summary.id);
      return {
        ...list,
        scripts: known ? list.scripts.map(s => (s.id === detail.summary.id ? detail.summary : s)) : [...list.scripts, detail.summary],
      };
    });
  };
  const refreshFunctions = () => queryClient.invalidateQueries({ queryKey: qk.functions });
  const fail = (title: string) => (error: unknown) => {
    if (isConflict(error) && scriptId) {
      toast.error("This script changed since you opened it", {
        description: "Reload it to continue. Unsaved changes stay in the editor until then.",
      });
      void queryClient.invalidateQueries({ queryKey: qk.script(scriptId) });
      return;
    }
    toast.error(title, { description: errorMessage(error) });
  };

  const create = useMutation({
    mutationFn: ({ name, draft }: { name: string; draft?: ScriptDraft | null }) => dashboardApi.createScript(name, draft),
    onSuccess: detail => {
      store(detail);
      toast.success("Script created", { description: "Edit the draft, test it, then publish it to register the function." });
      void queryClient.invalidateQueries({ queryKey: qk.scripts });
    },
    onError: fail("Could not create the script"),
  });

  const saveDraft = useMutation({
    mutationFn: ({ draft, expectedVersion }: { draft: ScriptDraft; expectedVersion: number }) =>
      dashboardApi.saveScriptDraft(scriptId, draft, expectedVersion),
    onSuccess: detail => {
      store(detail);
      toast.success("Draft saved");
    },
    onError: fail("Could not save the draft"),
  });

  const validate = useMutation({
    mutationFn: (draft: ScriptDraft) => dashboardApi.validateScript(draft),
    onError: fail("Could not validate the script"),
  });

  const publish = useMutation({
    mutationFn: (expectedVersion: number) => dashboardApi.publishScript(scriptId, expectedVersion),
    onSuccess: detail => {
      store(detail);
      toast.success(detail.summary.publishedVersion != null ? `Published v${detail.summary.publishedVersion}` : "Published");
      void refreshFunctions();
    },
    onError: fail("Could not publish the script"),
  });

  const restore = useMutation({
    mutationFn: ({ versionNumber, expectedVersion }: { versionNumber: number; expectedVersion: number }) =>
      dashboardApi.restoreScriptVersion(scriptId, versionNumber, expectedVersion),
    onSuccess: (detail, { versionNumber }) => {
      store(detail);
      toast.success(`Version ${versionNumber} copied into the draft`);
    },
    onError: fail("Could not restore the version"),
  });

  const setEnabled = useMutation({
    mutationFn: ({ enabled, expectedVersion }: { enabled: boolean; expectedVersion: number }) =>
      dashboardApi.setScriptEnabled(scriptId, enabled, expectedVersion),
    onSuccess: detail => {
      store(detail);
      toast.success(detail.summary.enabled ? "Script enabled" : "Script disabled");
      void refreshFunctions();
    },
    onError: fail("Could not change the script"),
  });

  const remove = useMutation({
    mutationFn: () => dashboardApi.deleteScript(scriptId),
    onSuccess: () => {
      queryClient.removeQueries({ queryKey: qk.script(scriptId) });
      queryClient.setQueryData<ScriptListResponse>(qk.scripts, list =>
        list ? { ...list, scripts: list.scripts.filter(s => s.id !== scriptId) } : list);
      void queryClient.invalidateQueries({ queryKey: qk.scripts });
      void refreshFunctions();
      toast.success("Script deleted");
    },
    onError: fail("Could not delete the script"),
  });

  const testRun = useMutation({
    mutationFn: (body: ScriptTestRunRequest) => dashboardApi.testRunScript(scriptId, body),
    onError: fail("The test run could not start"),
  });

  return { create, saveDraft, validate, publish, restore, setEnabled, remove, testRun };
}

export type ScriptActions = ReturnType<typeof useScriptActions>;

/** Validate, add and delete libraries. Deleting one a script still uses answers 409; the toast shows the server's reason. */
export function useLibraryActions() {
  const queryClient = useQueryClient();
  const refresh = () => Promise.all([
    queryClient.invalidateQueries({ queryKey: qk.scriptLibraries }),
    queryClient.invalidateQueries({ queryKey: qk.scripts }),
  ]);

  const validate = useMutation({
    mutationFn: (input: ScriptLibraryInput) => dashboardApi.validateScriptLibrary(input),
    onError: error => toast.error("Could not validate the library", { description: errorMessage(error) }),
  });

  const add = useMutation({
    mutationFn: (input: ScriptLibraryInput) => dashboardApi.addScriptLibrary(input),
    onSuccess: async detail => {
      toast.success(`Library ${detail.summary.name} added`);
      await refresh();
    },
    onError: error => toast.error("Could not add the library", { description: errorMessage(error) }),
  });

  const remove = useMutation({
    mutationFn: (id: string) => dashboardApi.deleteScriptLibrary(id),
    onSuccess: async (_, id) => {
      queryClient.setQueryData<ScriptLibraryListResponse>(qk.scriptLibraries, list =>
        list ? { ...list, libraries: list.libraries.filter(l => l.id !== id) } : list);
      toast.success("Library deleted");
      await refresh();
    },
    onError: error => toast.error(isConflict(error) ? "The library is still in use" : "Could not delete the library", {
      description: errorMessage(error),
    }),
  });

  return { validate, add, remove };
}
