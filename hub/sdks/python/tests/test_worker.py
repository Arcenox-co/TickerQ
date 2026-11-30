import asyncio
import gzip
import json
import unittest
import uuid

import grpc
from pydantic import BaseModel
from tickerq._proto import worker_service_pb2 as wire
from tickerq._proto import worker_service_pb2_grpc as transport
from tickerq.contracts import Contract, _canonical

from tickerq import Worker


class Greeting(BaseModel):
    name: str


def make_worker(endpoint="http://localhost:5341"):
    return Worker(name="reports", api_key="test-key", endpoint=endpoint, max_concurrency=1)


class ContractTests(unittest.TestCase):
    def test_schema_matches_core_canonical_rules(self):
        self.assertEqual(list(_canonical({"\ue000": 1, "😀": 2})), ["😀", "\ue000"])
        self.assertEqual(_canonical(-0.0), 0)
        for number in (0.1, 2**53):
            with self.assertRaises(ValueError):
                _canonical({"maximum": number})
        self.assertNotEqual(
            Contract(str, result=False).fingerprint, Contract(str, result=True).fingerprint
        )

    def test_invalid_registration_and_insecure_remote_endpoints(self):
        with self.assertRaises(ValueError):
            make_worker("http://scheduler.example.com:5341")
        worker = make_worker()
        with self.assertRaises(TypeError):
            worker.function("Sync")(lambda ctx: None)

        @worker.function("Report")
        async def run(ctx):
            pass

        with self.assertRaises(ValueError):
            worker.function("report")(run)


class Scheduler(transport.SchedulerWorkerServiceServicer):
    def __init__(self):
        self.connections = asyncio.Queue()

    async def OpenWorkerStream(self, requests, context):
        hello = await anext(requests)
        incoming, outgoing = asyncio.Queue(), asyncio.Queue()
        await context.write(wire.SchedulerCommand(hello_ack=wire.HelloAck(worker_id="test")))
        await self.connections.put((hello.direct_hello, incoming, outgoing))

        async def receive():
            async for event in requests:
                if not event.HasField("heartbeat"):
                    await incoming.put(event)

        reader = asyncio.create_task(receive())
        try:
            while True:
                command = await outgoing.get()
                if command is None:
                    await context.abort(grpc.StatusCode.UNAVAILABLE, "test disconnect")
                await context.write(command)
        finally:
            reader.cancel()
            await asyncio.gather(reader, return_exceptions=True)


class StreamTests(unittest.IsolatedAsyncioTestCase):
    async def asyncSetUp(self):
        self.scheduler = Scheduler()
        self.server = grpc.aio.server()
        transport.add_SchedulerWorkerServiceServicer_to_server(self.scheduler, self.server)
        port = self.server.add_insecure_port("127.0.0.1:0")
        await self.server.start()
        self.addAsyncCleanup(self.server.stop, 0)
        self.worker = make_worker(f"http://127.0.0.1:{port}")
        self.stopped = asyncio.Event()

        @self.worker.function("Greet", request=Greeting, result=str, example={"name": "TickerQ"})
        async def greet(ctx):
            await ctx.log("received " + ctx.request.name)
            return ctx.parent_result["prefix"] + ctx.request.name

        @self.worker.function("Wait")
        async def wait(ctx):
            try:
                await ctx.log("started")
                await asyncio.Event().wait()
            finally:
                self.stopped.set()

        @self.worker.function("Export", request=int, result=str)
        async def export(ctx):
            return "x" * ctx.request

        self.runner = asyncio.create_task(self.worker.run())
        self.addAsyncCleanup(self.stop_worker)
        self.hello, self.incoming, self.outgoing = await asyncio.wait_for(
            self.scheduler.connections.get(), 5
        )

    async def stop_worker(self):
        self.runner.cancel()
        await asyncio.gather(self.runner, return_exceptions=True)

    async def dispatch(self, name, **fields):
        job = wire.ExecuteFunction(
            request_id=uuid.uuid4().hex,
            ticker_id=str(uuid.uuid4()),
            function_name=name + "@reports",
            **fields,
        )
        await self.outgoing.put(wire.SchedulerCommand(execute_function=job))
        return job

    async def event(self):
        return await asyncio.wait_for(self.incoming.get(), 5)

    async def test_manifest_compressed_input_parent_result_and_bound_log(self):
        manifest = json.loads(self.hello.manifest_json)
        self.assertEqual(self.hello.runtime, "python")
        descriptor = manifest["functions"][0]
        self.assertEqual(json.loads(descriptor["requestExampleJson"]), {"name": "TickerQ"})
        self.assertEqual(json.loads(descriptor["requestContract"]["schemaJson"])["required"], ["name"])
        job = await self.dispatch(
            "Greet",
            request_payload=gzip.compress(b'{"name":"Ada"}') + bytes.fromhex("1f8b0800"),
            parent_result=wire.ResultEnvelope(
                payload=b'{"prefix":"Hello "}', media_type="application/json", envelope_version=1
            ),
        )
        log = (await self.event()).log_line
        self.assertEqual(
            (log.dispatch_id, log.ticker_id, log.message),
            (job.request_id, job.ticker_id, "received Ada"),
        )
        result = (await self.event()).execution_result
        self.assertTrue(result.success, result.error)
        self.assertEqual(json.loads(result.result.payload), "Hello Ada")
        self.assertEqual(result.result.contract_id, descriptor["resultContract"]["fingerprint"])

    async def test_rejects_invalid_input_before_handler_runs(self):
        job = await self.dispatch("Greet", request_payload=b'{"name":5}')
        result = (await self.event()).execution_result
        self.assertEqual(result.request_id, job.request_id)
        self.assertFalse(result.success)
        self.assertFalse(result.HasField("result"))
        self.assertEqual(json.loads(result.error)[0]["loc"], ["name"])
        self.assertNotIn("input", json.loads(result.error)[0])

    async def test_cancellation_is_scoped_to_execution_generation(self):
        job = await self.dispatch("Wait")
        self.assertEqual((await self.event()).log_line.message, "started")
        for target in ("previous-generation", job.request_id):
            await self.outgoing.put(
                wire.SchedulerCommand(
                    cancel_execution=wire.CancelExecution(
                        request_id="cancel", ticker_id=job.ticker_id, execution_request_id=target
                    )
                )
            )
            self.assertTrue((await self.event()).ack.success)
            if target != job.request_id:
                self.assertFalse(self.stopped.is_set())
        result = (await self.event()).execution_result
        self.assertTrue(result.cancelled)
        self.assertFalse(result.success)
        self.assertTrue(self.stopped.is_set())

    async def test_disconnect_cancels_jobs_and_reregisters_same_process_epoch(self):
        await self.dispatch("Wait")
        await self.event()
        await self.outgoing.put(None)
        await asyncio.wait_for(self.stopped.wait(), 5)
        hello, incoming, _ = await asyncio.wait_for(self.scheduler.connections.get(), 5)
        self.assertEqual(hello.manifest_json, self.hello.manifest_json)
        self.assertTrue(incoming.empty())

    async def test_export_size_limit_and_follow_up_dispatch(self):
        # The two JSON string quotes count toward the 1 MiB wire limit.
        for length, accepted in ((2**20 - 2, True), (2**20 - 1, False), (3, True)):
            with self.subTest(length=length):
                job = await self.dispatch("Export", request_payload=str(length).encode())
                reply = (await self.event()).execution_result
                self.assertEqual(reply.request_id, job.request_id)
                self.assertEqual(reply.success, accepted)
                self.assertEqual(reply.HasField("result"), accepted)
                if accepted:
                    self.assertEqual(len(json.loads(reply.result.payload)), length)
                else:
                    self.assertIn("1 MiB", reply.error)

    async def test_cancel_queued_export_leaves_running_job_alone(self):
        running = await self.dispatch("Wait")
        self.assertEqual((await self.event()).log_line.dispatch_id, running.request_id)
        queued = await self.dispatch("Export", request_payload=b"3")
        await self.outgoing.put(
            wire.SchedulerCommand(
                cancel_execution=wire.CancelExecution(
                    request_id="stop-export",
                    ticker_id=queued.ticker_id,
                    execution_request_id=queued.request_id,
                )
            )
        )
        events = [await self.event(), await self.event()]
        self.assertTrue(any(e.ack.success and e.ack.request_id == "stop-export" for e in events))
        self.assertTrue(
            any(
                e.execution_result.cancelled and e.execution_result.request_id == queued.request_id
                for e in events
            )
        )
        self.assertFalse(self.stopped.is_set())
