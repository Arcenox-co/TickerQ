import assert from "node:assert/strict";
import { test } from "node:test";
import { groupFunctions } from "../src/lib/function-presentation.ts";
import type { FunctionInfoDto } from "../src/services/api-types.ts";

const name = "Billing.Schedule.ResendPayment";
const local: FunctionInfoDto = {
  functionName: name, source: "code", contractVersion: 1, requestContract: null,
  requestType: null, requestExample: null, priority: "Normal", cronExpression: null, maxConcurrency: null,
};
const worker = (id: string): FunctionInfoDto => ({
  ...local, functionName: `${name}@${id}`, source: "remote", origin: { name, worker: id, runtime: "nodejs" },
});
const catalog = [worker("west"), { ...local, source: "script" as const, functionName: "RetryPayment" }, local, worker("east")];

test("identical function names remain selectable on their owning worker", () => {
  const groups = groupFunctions(catalog, "");
  assert.deepEqual(groups.map(g => g.worker || g.heading), ["Scheduler", "Scripts", "east", "west"]);
  const [east] = groupFunctions(catalog, "EAST billing payment node.js");
  assert.deepEqual(east.items, [{ key: `${name}@east`, name, shortName: "ResendPayment", namespace: "Billing.Schedule" }]);
});

test("search accepts the complete dotted name, qualified key and runtime aliases", () => {
  assert.equal(groupFunctions(catalog, name).length, 3);
  assert.equal(groupFunctions(catalog, name + "@west")[0].worker, "west");
  assert.equal(groupFunctions(catalog, "nodejs").length, 2);
  assert.equal(groupFunctions(catalog, "dotnet")[0].heading, "Scheduler");
  assert.deepEqual(groupFunctions(catalog, "unregistered"), []);
});
