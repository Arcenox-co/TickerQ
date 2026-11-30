"""Two schedulers sharing a SQLite store; workers open sockets only to Core A."""
import base64
import json
import unittest
from contextlib import ExitStack
from datetime import datetime, timezone

from cluster import Cluster, until
from loopback_balancer import LoopbackBalancer
from test_direct_sdks import DONE, REPORTS, TERMINAL, encode


class ReplicaTests(unittest.TestCase):
    def test_owner_loss_after_external_write(self):
        with ExitStack() as stack:
            owner = Cluster(stack)
            peer = owner.add_replica()
            balancer = stack.enter_context(LoopbackBalancer(int(owner.env["TICKERQ_GRPC_PORT"])))
            owner.env["TICKERQ_GRPC_URL"] = f"http://127.0.0.1:{balancer.server_address[1]}"
            owner.launch()
            peer.start("core-b", "dotnet", peer.core)
            until("mirrored registrations", peer.ready)
            owner.api("/host/stop", method="POST", expected=204)
            fn = "Test.WriteReceipt@analytics-worker"
            result = peer.api("/time-tickers", {"function": fn, "request": encode({"wait_for_reply": True}),
                              "executionTime": datetime.now(timezone.utc).isoformat()})
            path = "/time-tickers/" + result["id"]
            receipts = owner.directory / "receipts.txt"
            until("external receipt", lambda: receipts.exists() and receipts.read_text().strip())
            first = receipts.read_text().strip()
            original = {w["name"]: w["connectedAt"] for w in peer.api("/cluster")["workers"]}
            balancer.destination = int(peer.env["TICKERQ_GRPC_PORT"])
            owner.processes["core"].kill()
            owner.processes["core"].wait(timeout=10)
            def reconnected():
                workers = peer.api("/cluster")["workers"]
                return len(workers) == 3 and all(w["healthStatus"] == "Healthy" and
                    w["connectedAt"] != original[w["name"]] for w in workers)
            until("all three workers physically reconnect to B", reconnected, 65)
            until("uncertain outcome", lambda: peer.api(path + "/runs")[0]["state"] == "OutcomeUnknown")
            until("scheduler releases the unsettled job", lambda: peer.api(path)["status"] in TERMINAL)
            peer.api(path + "/run", method="POST", expected=409)
            self.assertEqual(receipts.read_text().splitlines(), [first])
            resolution = path + "/runs/" + first + "/resolve"
            peer.api(resolution, {"note": "Verified receipt in the downstream ledger"}, expected=204)
            peer.api(resolution, {"note": "stale resolution"}, expected=409)
            peer.api(path + "/run", {"function": fn, "request": encode({"wait_for_reply": False})})
            def completed():
                row = peer.api(path)
                if row["status"] in {"Failed", "Skipped", "Cancelled"}:
                    self.fail(f"Rerun {row['status']}: {row.get('skippedReason')} {row.get('exceptionMessage')}; {peer.api(path+'/runs')}")
                return row["status"] in DONE
            until("explicit new run", completed)
            until("committed rerun history", lambda: peer.api(path + "/runs")[0]["state"] == "Done")
            history = peer.api(path + "/runs")
            self.assertEqual([r["state"] for r in history], ["Done", "Reconciled"])
            self.assertEqual(receipts.read_text().splitlines(), [first, history[0]["runId"]])
            self.assertNotEqual(first, history[0]["runId"])

    def test_acquiring_replica_crash_does_not_repeat_work(self):
        with ExitStack() as stack:
            owner = Cluster(stack)
            peer = owner.add_replica()
            for core in (owner, peer):
                core.env["TICKERQ_LEASE_RENEW_SECONDS"] = "2"
            owner.launch()
            peer.start("core-b", "dotnet", peer.core)
            until("mirrored registrations", peer.ready)
            owner.api("/host/stop", method="POST", expected=204)
            row = peer.api("/time-tickers", {"function": "Test.WriteReceipt@analytics-worker",
                "request": encode({"wait_for_reply": True}), "executionTime": datetime.now(timezone.utc).isoformat()})
            path = "/time-tickers/" + row["id"]
            receipts = owner.directory / "receipts.txt"
            until("downstream write", lambda: receipts.exists() and receipts.read_text().strip())
            first = receipts.read_text().strip()
            peer.processes["core-b"].kill()
            peer.processes["core-b"].wait(timeout=10)
            owner.api("/host/start", method="POST", expected=204)
            until("stale lease recovered on Core A",
                  lambda: owner.api(path + "/runs")[0]["state"] == "OutcomeUnknown", 75)
            cancelled = owner.directory / "receipt-cancelled.txt"
            until("cancel orphaned dispatch", lambda: cancelled.exists() and cancelled.read_text() == first)
            self.assertEqual([r["runId"] for r in owner.api(path + "/runs")], [first])
            self.assertEqual(receipts.read_text().splitlines(), [first])
            owner.api(path + "/run", method="POST", expected=409)

    def test_workers_execute_through_peer_and_recover(self):
        with ExitStack() as stack:
            owner = Cluster(stack)
            peer = owner.add_replica()
            owner.launch()
            peer.start("core-b", "dotnet", peer.core)
            until("all workers on Core B", peer.ready)
            owner.api("/host/stop", method="POST", expected=204)

            def run(replica, runtime, customer):
                job = replica.api("/time-tickers", {"function": REPORTS[runtime][0],
                    "executionTime": datetime.now(timezone.utc).isoformat(), "request": encode({"name": customer})})
                path = "/time-tickers/" + job["id"]
                status = until("terminal " + runtime, lambda: (value if (value := replica.api(path)["status"]) in TERMINAL else None))
                self.assertIn(status, DONE)
                result = replica.api(path + "/result")
                self.assertIn(customer, json.loads(base64.b64decode(result["payload"]))["message"])
                until(runtime + " peer log", lambda: any(line["category"] == REPORTS[runtime][2]
                      for line in replica.api("/log-tail/" + job["id"])["lines"]))
                return path

            for runtime in REPORTS:
                with self.subTest(runtime=runtime):
                    run(peer, runtime, "routed through B")
            peer.stop(peer.processes["core-b"])
            owner.api("/host/start", method="POST", expected=204)
            run(owner, "python", "after B stopped")
            peer.start("core-b", "dotnet", peer.core)
            until("peer rediscovery", peer.ready)
            owner.api("/host/stop", method="POST", expected=204)
            run(peer, "nodejs", "after B restarted")


if __name__ == "__main__":
    unittest.main(verbosity=2)
