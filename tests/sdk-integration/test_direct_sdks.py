"""Run with a Python environment containing the locally installed TickerQ SDK."""

import asyncio
import base64
import json
import os
import subprocess
import time
import unittest
import uuid
from concurrent.futures import ThreadPoolExecutor
from contextlib import ExitStack, suppress
from datetime import datetime, timedelta, timezone

import grpc
from cluster import HERE, RUNTIMES, Cluster, DashboardError, until

from tickerq import Worker

REPORTS = {
    "dotnet": ("Billing.Report@billing-worker", "the .NET worker", "TickerQ.DotNet"),
    "nodejs": ("NodeReport@node-demo", "Node", "TickerQ.Node"),
    "python": ("Analytics.Report@analytics-worker", "Python", "TickerQ.Python"),
}
DONE = {"Done", "DueDone"}
TERMINAL = DONE | {"Failed", "Skipped", "Cancelled"}


def now():
    return datetime.now(timezone.utc).isoformat()


def encode(value):
    return base64.b64encode(json.dumps(value, ensure_ascii=False).encode()).decode()


class DirectWorkerTests(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        stack = ExitStack()
        cls.addClassCleanup(stack.close)
        cls.cluster = Cluster(stack)
        cls.cluster.launch()

    def api(self, *args, **kwargs):
        return self.cluster.api(*args, **kwargs)

    def submit(self, function, request=None, **settings):
        body = {"function": function, "executionTime": now(), **settings}
        if request is not None:
            body["request"] = encode(request)
        return "/time-tickers/" + self.api("/time-tickers", body)["id"]

    def finish(self, path, statuses=DONE):
        def terminal():
            row = self.api(path)
            if row["status"] in TERMINAL:
                self.assertIn(row["status"], statuses, row)
                return row

        return until(path, terminal)

    def payload(self, path, field):
        return json.loads(base64.b64decode(self.api(f"{path}/{field}")["payload"]))

    def log_lines(self, path):
        return self.api("/log-tail/" + path.rsplit("/", 1)[1])["lines"]

    def check_greeting(self, path, runtime, name):
        self.finish(path)
        self.assertEqual(self.payload(path, "request"), {"name": name})
        self.assertEqual(
            self.payload(path, "result")["message"], f"Hello {name} from {REPORTS[runtime][1]}"
        )
        until(
            f"{runtime} execution log on {path}",
            lambda runtime=runtime, path=path: any(row["category"] == REPORTS[runtime][2] for row in self.log_lines(path)),
        )

    def occurrence(self, runtime):
        function = REPORTS[runtime][0]
        cron_id = self.api(
            "/cron-tickers",
            {
                "function": function,
                "expression": "0 0 1 1 *",
                "isEnabled": False,
                "request": encode({"name": "monthly report"}),
            },
        )["id"]
        cron = "/cron-tickers/" + cron_id
        self.api(cron + "/run", method="POST", expected=204)
        rows = until(
            "cron occurrence", lambda: self.api("/cron-occurrences/" + cron_id + "/query", {})["items"]
        )
        occurrence = "/cron-occurrences/" + rows[0]["id"]
        self.check_greeting(occurrence, runtime, "monthly report")
        self.api(
            occurrence + "/run",
            {"function": function, "request": encode({"name": "occurrence override"})},
        )
        self.check_greeting(occurrence, runtime, "occurrence override")
        self.assertEqual(self.payload(cron, "request"), {"name": "monthly report"})
        return rows[0]["id"]

    def test_catalog_and_authentication(self):
        self.api("/functions", expected=401, authenticated=False)

        async def rejected():
            worker = Worker(
                endpoint=self.cluster.env["TICKERQ_GRPC_URL"],
                name="unregistered",
                api_key="incorrect-development-credential",
            )
            with self.assertRaises(grpc.aio.AioRpcError) as error:
                await asyncio.wait_for(worker.run(), 8)
            self.assertEqual(error.exception.code(), grpc.StatusCode.UNAUTHENTICATED)

        asyncio.run(rejected())
        subprocess.run(
            ["node", os.getenv("TICKERQ_TEST_NODE_PRODUCER", HERE / "node-producer.mjs"), "invalid-key"],
            cwd=self.cluster.directory,
            env={**self.cluster.env, "TICKERQ_NODE_KEY": "wrong-key"},
            check=True,
            timeout=12,
        )
        catalog = {item["functionName"]: item for item in self.api("/functions")}
        self.assertNotIn("unregistered", [row["name"] for row in self.api("/cluster")["workers"]])
        for runtime, (name, _, _) in REPORTS.items():
            with self.subTest(runtime=runtime):
                self.assertEqual(catalog[name]["origin"]["runtime"], runtime)
                self.assertTrue(catalog[name]["requestContract"]["fingerprint"])
                names = self.api("/cluster/worker-functions?name=" + RUNTIMES[runtime])
                self.assertIn(name.split("@")[0], names)

    @unittest.skipUnless(os.getenv("TICKERQ_TEST_LONG_RUN") == "1", "set TICKERQ_TEST_LONG_RUN=1 to run the five-minute check")
    def test_execution_past_five_minutes(self):
        start = time.monotonic()
        path = self.submit("Test.LongRunning@analytics-worker")
        until("long-running reconciliation", lambda: self.api(path)["status"] in TERMINAL, 360)
        self.finish(path)
        self.assertGreater(time.monotonic() - start, 300)
        self.assertIsInstance(uuid.UUID(self.payload(path, "result")), uuid.UUID)

    def test_concurrent_reports(self):
        def execute(order):
            runtime = list(REPORTS)[order % 3]
            customer = f"Order {order} – Zoë 東京"
            path = self.submit(REPORTS[runtime][0], {"name": customer})
            self.check_greeting(path, runtime, customer)
            return path

        with ThreadPoolExecutor(max_workers=4) as pool:
            paths = list(pool.map(execute, range(6)))
        self.assertEqual(len(set(paths)), 6)

    def test_cancellation(self):
        waits = {
            "python": "Analytics.Wait@analytics-worker",
            "nodejs": "NodeSlow@node-demo",
            "dotnet": "Billing.Wait@billing-worker",
        }
        for runtime, name in waits.items():
            with self.subTest(runtime=runtime):
                path = self.submit(name)
                until(
                    "worker started " + name,
                    lambda runtime=runtime, path=path: any(row["category"] == REPORTS[runtime][2] for row in self.log_lines(path)),
                )
                self.api(path + "/request-cancellation", method="POST")
                self.finish(path, {"Cancelled"})

    def test_cancel_during_retry_delay(self):
        for function in ("Test.Transient@billing-worker", "NodeFails@node-demo", "Test.Transient@analytics-worker"):
            with self.subTest(function=function):
                path = self.submit(function, retries=2, retryIntervalsSeconds=[30])
                def retry_waiting(path=path):
                    runs = self.api(path + "/runs")
                    return runs and runs[0].get("scheduledRetries")
                until("scheduled retry", retry_waiting)
                self.api(path + "/request-cancellation", method="POST", expected=202)
                job = self.finish(path, {"Cancelled"})
                self.assertEqual(job["retryCount"], 1)
                def settled(path=path):
                    runs = self.api(path + "/runs")
                    return runs if runs[0]["state"] != "Running" else None
                history = until("committed cancellation in worker run history", settled)
                self.assertEqual(history[0]["state"], "Cancelled")
                self.assertEqual(history[0]["retryCount"], 1)

    def test_mixed_chain_and_failure_continuation(self):
        dotnet, node, python = (REPORTS[r][0] for r in ("dotnet", "nodejs", "python"))

        def step(fn, name, children=(), condition="OnSuccess"):
            return {
                "function": fn,
                "request": encode({"name": name}),
                "runCondition": condition,
                "children": list(children),
            }

        def chain(root):
            id = self.api("/time-tickers/chain", {"executionTime": now(), "root": root})["rootId"]
            return "/time-tickers/" + id

        path = chain(step(dotnet, "billing", [step(python, "analytics", [step(node, "delivery")])]))
        rows = self.api(path + "/chain")
        self.assertEqual(len(rows), 3)
        jobs = {r["functionName"]: "/time-tickers/" + r["id"] for r in rows}
        for runtime, name in (("dotnet", "billing"), ("python", "analytics"), ("nodejs", "delivery")):
            self.check_greeting(jobs[REPORTS[runtime][0]], runtime, name)
        run_ids = [self.api(path + "/runs")[0]["runId"] for path in jobs.values()]
        self.assertEqual(len(set(run_ids)), len(jobs))
        self.assertEqual(
            self.payload(jobs[python], "result")["upstream_message"],
            self.payload(path, "result")["message"],
        )

        def retry_when_finalized():
            try:
                return self.api(
                    jobs[python] + "/retry-from-here",
                    {"function": python, "request": encode({"name": "amended"})},
                )
            except DashboardError as error:
                if error.status == 400 and b"Wait for it to settle" in error.body:
                    return None
                raise

        until("the Node step to release its execution lease", retry_when_finalized)
        self.check_greeting(jobs[python], "python", "amended")
        self.check_greeting(jobs[node], "nodejs", "delivery")
        self.assertEqual(
            jobs, {r["functionName"]: "/time-tickers/" + r["id"] for r in self.api(path + "/chain")}
        )

        failed = chain(
            {
                "function": "NodeFails@node-demo",
                "retries": 0,
                "children": [step(python, "notify", condition="OnFailure"), step(dotnet, "invoice")],
            }
        )
        rows = self.api(failed + "/chain")
        states = {
            r["functionName"]: self.finish(
                "/time-tickers/" + r["id"],
                {"Failed"}
                if r["functionName"].startswith("NodeFails")
                else {"Skipped"}
                if r["functionName"] == dotnet
                else DONE,
            )
            for r in rows
        }
        self.assertEqual(set(states), {"NodeFails@node-demo", dotnet, python})
        self.check_greeting("/time-tickers/" + states[python]["id"], "python", "notify")

    def test_dotnet_handler_recovers_on_configured_retry(self):
        path = self.submit("Test.Transient@billing-worker", retries=1, retryIntervalsSeconds=[1])
        self.finish(path)
        self.assertEqual(self.payload(path, "result"), 1)

    def test_dashboard_records_dotnet_worker_retry_count(self):
        path = self.submit("Test.Transient@billing-worker", retries=1, retryIntervalsSeconds=[1])
        job = self.finish(path)
        self.assertEqual(self.payload(path, "result"), 1)
        self.assertEqual(job["retryCount"], 1)
        self.check_retry_history(path)

    def test_node_runs_the_configured_number_of_attempts(self):
        path = self.submit("NodeFails@node-demo", retries=1, retryIntervalsSeconds=[1])
        self.finish(path, {"Failed"})
        self.check_retry_history(path)
        attempts = [
            line
            for line in self.log_lines(path)
            if line["category"] == "TickerQ.Node" and line["message"] == "Triggering the sample failure"
        ]
        self.assertEqual(
            len(attempts), 2, "Configured retry should invoke the failed Node handler again"
        )

    def test_python_handler_recovers_on_configured_retry(self):
        path = self.submit("Test.Transient@analytics-worker", retries=1, retryIntervalsSeconds=[1])
        self.finish(path)
        self.assertEqual(self.payload(path, "result"), 1)
        self.check_retry_history(path)

    def check_retry_history(self, path):
        run = until("committed run", lambda: next((r for r in self.api(path + "/runs")
                    if r["state"] in {"Done", "Failed"}), None))
        self.assertTrue(run["retryCountReported"])
        self.assertEqual(run["retryCount"], 1)
        self.assertEqual([(r["attempt"], r["delaySeconds"]) for r in run["scheduledRetries"]], [(1, 1)])

    def test_rerun_duplicate_and_cron(self):
        for runtime, (function, _, _) in REPORTS.items():
            with self.subTest(runtime=runtime):
                job = self.submit(function, {"name": "first"})
                self.check_greeting(job, runtime, "first")
                self.api(
                    job + "/run", {"function": function, "request": encode({"name": 7})}, expected=400
                )
                self.check_greeting(job, runtime, "first")
                self.api(job + "/run", {"function": function, "request": encode({"name": "corrected"})})
                self.check_greeting(job, runtime, "corrected")
                copy = self.api(
                    job + "/duplicate",
                    {"requestOverride": {"function": function, "request": encode({"name": "copy"})}},
                )
                self.assertNotEqual(job, "/time-tickers/" + copy["id"])
                self.check_greeting("/time-tickers/" + copy["id"], runtime, "copy")
                self.check_greeting(job, runtime, "corrected")
                history = self.api(job + "/runs")
                self.assertEqual([json.loads(base64.b64decode(run["request"]))["name"] for run in history], ["corrected", "first"])
                self.assertNotEqual(history[0]["runId"], history[1]["runId"])
                self.assertEqual([r["runId"] for r in self.api(job + "/runs?before=" + history[0]["runId"])], [history[1]["runId"]])
                occurrence = self.occurrence(runtime)
                self.assertEqual(len(self.api("/cron-occurrences/" + occurrence + "/runs")), 2)

    def test_scheduler_fires_enabled_cron(self):
        function = REPORTS["python"][0]
        cron_id = self.api(
            "/cron-tickers",
            {
                "function": function,
                "expression": "*/3 * * * * *",
                "isEnabled": True,
                "request": encode({"name": "scheduled reconciliation"}),
            },
        )["id"]
        cron = "/cron-tickers/" + cron_id
        try:
            rows = until(
                "automatically scheduled occurrence",
                lambda: self.api("/cron-occurrences/" + cron_id + "/query", {})["items"],
            )
            self.check_greeting(
                "/cron-occurrences/" + rows[0]["id"], "python", "scheduled reconciliation"
            )
        finally:
            self.api(cron + "/toggle", {"isEnabled": False}, expected=204)
        self.assertFalse(self.api(cron)["isEnabled"])

    def test_sdk_initiated_job_operations(self):
        occurrence_id = self.occurrence("python")
        for runtime in ("nodejs", "dotnet"):
            with self.subTest(runtime=runtime):
                time_id, cron_id = str(uuid.uuid4()), str(uuid.uuid4())

                def produce(phase, runtime=runtime, time_id=time_id, cron_id=cron_id):
                    if runtime == "dotnet":
                        job = self.submit(
                            "Test.Produce@billing-worker",
                            {
                                "phase": phase,
                                "timeId": time_id,
                                "cronId": cron_id,
                                "occurrenceId": occurrence_id,
                            },
                        )
                        self.finish(job)
                    else:
                        subprocess.run(
                            ["node", os.getenv("TICKERQ_TEST_NODE_PRODUCER", HERE / "node-producer.mjs"), phase, time_id, cron_id, occurrence_id],
                            cwd=self.cluster.directory,
                            env=self.cluster.env,
                            check=True,
                            timeout=45,
                        )

                produce("prepare")
                paths = ["/time-tickers/" + time_id, "/cron-tickers/" + cron_id]
                for path in paths:
                    self.assertEqual(self.payload(path, "request"), {"name": "updated"})
                    self.assertEqual(self.api(path)["functionName"], REPORTS[runtime][0])
                produce("delete")
                for path in paths:
                    self.api(path, expected=404)

    def test_scoped_python_producer(self):
        cluster = self.cluster
        occurrence = self.occurrence("python")
        time_id, cron_id = str(uuid.uuid4()), str(uuid.uuid4())

        async def producer():
            worker = Worker(endpoint=cluster.env["TICKERQ_GRPC_URL"], name="python-producer",
                            api_key=cluster.env["TICKERQ_PRODUCER_KEY"])
            task = asyncio.create_task(worker.run())
            try:
                await worker.wait_connected()
                jobs = worker.jobs
                schedule = {"id": time_id, "function": REPORTS["python"][0],
                            "executionTime": (datetime.now(timezone.utc) + timedelta(days=1)).isoformat()}
                cron = {"id": cron_id, "function": REPORTS["python"][0],
                        "expression": "0 0 1 1 *", "isEnabled": False}
                self.assertEqual(await jobs.add_time([{**schedule, "request": {"name": "new"}}]), 1)
                self.assertEqual(await jobs.add_cron([{**cron, "request": {"name": "new"}}]), 1)
                for method, entity in ((jobs.update_time, schedule), (jobs.update_cron, cron)):
                    self.assertEqual(await method([{**entity, "request": {"name": "updated"}}]), 1)
                current, historical, missing = await asyncio.gather(
                    jobs.get_time_request(time_id), jobs.get_occurrence_request(occurrence),
                    jobs.get_time_request(str(uuid.uuid4())))
                self.assertEqual(json.loads(current), {"name": "updated"})
                self.assertEqual(json.loads(historical), {"name": "occurrence override"})
                self.assertIsNone(missing)
                self.assertEqual(self.payload("/cron-tickers/" + cron_id, "request"), {"name": "updated"})
                for method, id in ((jobs.remove_time, time_id), (jobs.remove_cron, cron_id)):
                    self.assertEqual(await method([id]), 1)
                    self.assertEqual(await method([id]), 0)
            finally:
                task.cancel()
                with suppress(asyncio.CancelledError):
                    await task
        asyncio.run(producer())

    def test_executor_key_permissions(self):
        # These requests execute inside the already registered execute-only worker.
        job = self.submit("Test.CheckPermissions@analytics-worker")
        self.finish(job)
        self.assertEqual(self.payload(job, "result"), 2)
        async def wrong_name():
            worker = Worker(endpoint=self.cluster.env["TICKERQ_GRPC_URL"], name="python-producer",
                            api_key=self.cluster.env["TICKERQ_EXECUTOR_KEY"])
            with self.assertRaises(grpc.aio.AioRpcError) as error:
                await asyncio.wait_for(worker.run(), 8)
            self.assertEqual(error.exception.code(), grpc.StatusCode.UNAUTHENTICATED)
        asyncio.run(wrong_name())

    def test_z_scheduler_restart_preserves_history_and_restores_dispatch(self):
        before = self.submit(REPORTS["python"][0], {"name": "before restart"})
        self.check_greeting(before, "python", "before restart")
        self.cluster.restart_core()
        self.assertEqual(self.payload(before, "result")["message"], "Hello before restart from Python")
        for runtime, (function, _, _) in REPORTS.items():
            with self.subTest(runtime=runtime):
                path = self.submit(function, {"name": "after restart"})
                self.check_greeting(path, runtime, "after restart")


if __name__ == "__main__":
    unittest.main(verbosity=2)
