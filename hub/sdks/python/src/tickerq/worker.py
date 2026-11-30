"""Direct TickerQ worker using one outbound, bidirectional gRPC stream."""

import asyncio
import gzip
import inspect
import io
import ipaddress
import json
import logging
import platform
import time
import uuid
from collections.abc import Awaitable, Callable
from dataclasses import dataclass
from datetime import datetime, timezone
from typing import Any, Generic, TypeVar
from urllib.parse import urlsplit

import grpc
from pydantic import ValidationError

from ._proto import worker_service_pb2 as wire
from ._proto.worker_service_pb2_grpc import SchedulerWorkerServiceStub
from .contracts import MEDIA_TYPE, MISSING, Contract, Function
from .jobs import Jobs

T = TypeVar("T")
Handler = TypeVar("Handler", bound=Callable[..., Awaitable[Any]])
_MAX_RESULT = 1024 * 1024
_GZIP_TRAILER = bytes.fromhex("1f8b0800")
_log = logging.getLogger(__name__)


@dataclass(frozen=True)
class JobContext(Generic[T]):
    ticker_id: str
    function_name: str
    request: T
    parent_id: str | None
    parent_result: Any
    scheduled_for: datetime
    retry_count: int
    _write_log: Callable[[str, int], Awaitable[None]]

    run_id: str = ""

    async def log(self, message: str, level: int = logging.INFO) -> None:
        """Write a log line for this execution, using a standard Python logging level."""
        await self._write_log(message, level)


def _name(value: str) -> str:
    if (
        not value
        or value != value.strip()
        or len(value.encode("utf-16-le")) > 256
        or "@" in value
        or not value.isprintable()
    ):
        raise ValueError(
            "Worker and function names must be printable, trimmed, and at most 128 characters without @"
        )
    return value


def _request_bytes(payload: bytes) -> bytes:
    if payload.endswith(_GZIP_TRAILER):
        with gzip.GzipFile(fileobj=io.BytesIO(payload[:-4])) as stream:
            data = stream.read(16 * 1024 * 1024 + 1)
        if len(data) > 16 * 1024 * 1024:
            raise ValueError("Decompressed request exceeds 16 MiB")
        return data
    return payload


def _parent_result(command: wire.ExecuteFunction) -> Any:
    if not command.HasField("parent_result"):
        return None
    parent = command.parent_result
    if (
        parent.envelope_version != 1
        or parent.media_type.lower() != MEDIA_TYPE
        or len(parent.payload) > _MAX_RESULT
    ):
        raise ValueError("Invalid parent result envelope")
    return json.loads(parent.payload)


class Worker:
    def __init__(
        self,
        *,
        endpoint: str,
        api_key: str,
        name: str,
        max_concurrency: int = 4,
        root_certificates: bytes | None = None,
    ):
        url = urlsplit(endpoint)
        if (
            url.scheme not in ("http", "https")
            or not url.hostname
            or url.username is not None
            or url.password is not None
            or url.path not in ("", "/")
            or url.query
            or url.fragment
        ):
            raise ValueError("Use a gRPC endpoint such as https://scheduler.example.com:5341")
        if url.scheme == "http" and url.hostname != "localhost":
            try:
                loopback = ipaddress.ip_address(url.hostname).is_loopback
            except ValueError:
                loopback = False
            if not loopback:
                raise ValueError(
                    "Use HTTPS for remote workers. HTTP is supported on loopback only."
                )
        if not api_key or type(max_concurrency) is not int or max_concurrency < 1:
            raise ValueError("An API key and positive max_concurrency are required")
        self.name = _name(name)
        self._api_key = api_key
        host = f"[{url.hostname}]" if ":" in url.hostname else url.hostname
        port = url.port if url.port is not None else (443 if url.scheme == "https" else 80)
        self._target = f"{host}:{port}"
        self._tls = url.scheme == "https"
        self._roots = root_certificates
        self._concurrency = max_concurrency
        self._functions: dict[str, Function] = {}
        self._running = False
        self._session = None
        self._connected = asyncio.Event()
        self.jobs = Jobs(self._request)

    async def wait_connected(self, timeout: float = 15) -> None:
        await asyncio.wait_for(self._connected.wait(), timeout)

    async def _request(self, field, message):
        session = self._session
        if session is None:
            raise ConnectionError("Worker is disconnected")
        return await session.request(field, message)

    def function(
        self,
        name: str,
        *,
        request: Any = None,
        result: Any = None,
        example: Any = MISSING,
        priority: int = 2,
    ) -> Callable[[Handler], Handler]:
        """Register an async function taking one JobContext. Typed models produce JSON schemas."""
        name = _name(name)

        def register(handler: Handler) -> Handler:
            if self._running or any(key.casefold() == name.casefold() for key in self._functions):
                raise ValueError(f"Cannot register {name!r} twice or while the worker is running")
            if not inspect.iscoroutinefunction(handler):
                raise TypeError("A TickerQ handler must be an async function")
            if (
                type(priority) is not int
                or priority not in range(4)
                or (example is not MISSING and request is None)
            ):
                raise ValueError("Invalid task priority or request example")
            self._functions[name] = Function(
                name,
                handler,
                Contract(request, result=False) if request is not None else None,
                Contract(result, result=True) if result is not None else None,
                example,
                priority,
            )
            return handler

        return register

    async def run(self) -> None:
        """Serve until cancelled. A dropped session cancels its jobs before the next connection."""
        if self._running:
            raise RuntimeError("Worker is already running")
        manifest = json.dumps(
            {
                "nodeName": self.name,
                "nodeEpoch": str(uuid.uuid4()),
                "functions": [fn.manifest() for fn in self._functions.values()],
            }
        ).encode()
        if len(manifest) > 2 * 1024 * 1024:
            raise ValueError("Worker manifest exceeds 2 MiB")
        self._running = True
        delay = 1
        try:
            while True:
                options = [("grpc.max_receive_message_length", 16 * 1024 * 1024)]
                channel = (
                    grpc.aio.secure_channel(
                        self._target, grpc.ssl_channel_credentials(self._roots), options=options
                    )
                    if self._tls
                    else grpc.aio.insecure_channel(self._target, options=options)
                )
                try:
                    async with channel:
                        call = SchedulerWorkerServiceStub(channel).OpenWorkerStream()
                        await call.write(
                            wire.WorkerEvent(
                                direct_hello=wire.DirectWorkerHello(
                                    api_key=self._api_key,
                                    manifest_json=manifest,
                                    runtime="python",
                                    runtime_version=platform.python_version(),
                                )
                            )
                        )
                        ack = await asyncio.wait_for(call.read(), 15)
                        if ack is grpc.aio.EOF:
                            raise ConnectionError("Stream ended before registration")
                        if not ack.HasField("hello_ack") or not ack.hello_ack.worker_id:
                            raise RuntimeError("Scheduler did not acknowledge worker registration")
                        _log.info("Worker %s connected to %s", self.name, self._target)
                        delay = 1
                        session = _Session(self, call)
                        self._session = session
                        self._connected.set()
                        try:
                            await session.serve()
                        finally:
                            self._session = None
                            self._connected.clear()
                except grpc.aio.AioRpcError as exc:
                    if exc.code() in (
                        grpc.StatusCode.UNAUTHENTICATED,
                        grpc.StatusCode.PERMISSION_DENIED,
                        grpc.StatusCode.INVALID_ARGUMENT,
                        grpc.StatusCode.FAILED_PRECONDITION,
                        grpc.StatusCode.UNIMPLEMENTED,
                    ):
                        raise
                    _log.warning("Worker connection closed (%s)", exc.code().name)
                except (ConnectionError, asyncio.TimeoutError) as exc:
                    _log.warning("Worker connection interrupted: %s", exc)
                await asyncio.sleep(delay)
                delay = min(30, delay * 2)
        finally:
            self._running = False


@dataclass
class _Attempt:
    job: wire.ExecuteFunction
    task: asyncio.Task
    cancelled: bool = False


class _Session:
    def __init__(self, worker: Worker, call):
        self.worker = worker
        self.call = call
        self.writes = asyncio.Lock()
        self.slots = asyncio.Semaphore(worker._concurrency)
        self.attempts: dict[str, _Attempt] = {}
        self.reporters: set[asyncio.Task] = set()
        self.active = 0
        self.pending: dict[str, asyncio.Future] = {}

    async def request(self, field, message):
        if len(self.pending) >= 1024:
            raise RuntimeError("Too many outstanding job operations")
        message.request_id = str(uuid.uuid4())
        completion = asyncio.get_running_loop().create_future()
        self.pending[message.request_id] = completion

        async def exchange():
            await self.send(**{field: message})
            return await completion

        try:
            reply = await asyncio.wait_for(exchange(), 30)
            if not reply.success:
                raise RuntimeError(reply.error or "Core rejected the operation")
            if reply.DESCRIPTOR.name == "BytesResult" and reply.found:
                reply.payload = _request_bytes(reply.payload)
            return reply
        finally:
            self.pending.pop(message.request_id, None)
            if not completion.cancelled() and completion.done():
                completion.exception()


    async def send(self, **frame) -> None:
        async with self.writes:
            await self.call.write(wire.WorkerEvent(**frame))

    async def heartbeat(self) -> None:
        while True:
            await self.send(
                heartbeat=wire.Heartbeat(
                    unix_ms=int(time.time() * 1000),
                    active_jobs=self.active,
                    queued_jobs=max(0, len(self.attempts) - self.active),
                )
            )
            await asyncio.sleep(15)

    async def serve(self) -> None:
        heartbeat = asyncio.create_task(self.heartbeat())
        try:
            while True:
                command = await self.call.read()
                if command is grpc.aio.EOF or command.HasField("disconnect"):
                    return
                if command.HasField("execute_function"):
                    job = command.execute_function
                    if not job.request_id or job.request_id in self.attempts:
                        raise ConnectionError("Missing or duplicate execution request ID")
                    attempt = _Attempt(job, asyncio.create_task(self.execute_with_retries(job)))
                    self.attempts[job.request_id] = attempt
                    reporter = asyncio.create_task(self.report(job.request_id, attempt))
                    self.reporters.add(reporter)
                    reporter.add_done_callback(self.reporters.discard)
                elif command.HasField("operation_result") or command.HasField("bytes_result"):
                    reply = getattr(command, command.WhichOneof("payload"))
                    waiter = self.pending.get(reply.request_id)
                    if waiter is not None and not waiter.done():
                        waiter.set_result(reply)
                elif command.HasField("cancel_execution"):
                    cancel = command.cancel_execution
                    for key, attempt in self.attempts.items():
                        if attempt.job.ticker_id == cancel.ticker_id and (
                            not cancel.execution_request_id or key == cancel.execution_request_id
                        ):
                            attempt.cancelled = True
                            attempt.task.cancel()
                    await self.send(ack=wire.CommandAck(request_id=cancel.request_id, success=True))
                elif command.HasField("trigger_resync") or command.HasField("remove_function"):
                    operation = getattr(command, command.WhichOneof("payload"))
                    await self.send(
                        ack=wire.CommandAck(
                            request_id=operation.request_id,
                            success=False,
                            error="Direct worker functions are registered on connection.",
                        )
                    )
        finally:
            for waiter in self.pending.values():
                if not waiter.done():
                    waiter.set_exception(ConnectionError("Worker session closed before Core replied"))
            self.call.cancel()
            tasks = [
                heartbeat,
                *self.reporters,
                *(attempt.task for attempt in self.attempts.values()),
            ]
            for task in tasks:
                task.cancel()
            await asyncio.gather(*tasks, return_exceptions=True)

    async def report(self, request_id: str, attempt: _Attempt) -> None:
        try:
            reply = wire.ExecutionResult(request_id=request_id)
            try:
                result = await attempt.task
                if attempt.cancelled:
                    raise asyncio.CancelledError
                if result is not None:
                    reply.result.CopyFrom(result)
                reply.success = True
            except asyncio.CancelledError:
                reply.cancelled = True
                reply.error = "Execution cancelled"
            except ValidationError as exc:
                reply.error = exc.json(
                    include_input=False, include_context=False, include_url=False
                )[:16384]
            except Exception as exc:  # noqa: BLE001 -- report exceptions raised by the job handler to Core
                reply.error = str(exc)[:16384] or type(exc).__name__
            reply.retry_count = attempt.job.retry_count
            await self.send(execution_result=reply)
        except (grpc.RpcError, asyncio.InvalidStateError):
            # A lost stream owns this reply. Never forward it over a replacement session.
            pass
        finally:
            self.attempts.pop(request_id, None)

    async def execute_with_retries(self, job: wire.ExecuteFunction):
        while True:
            try:
                return await self.execute(job)
            except Exception:
                if job.retry_count >= job.retries:
                    raise
                intervals = job.retry_intervals_seconds
                delay = intervals[min(job.retry_count, len(intervals) - 1)] if intervals else 30
                job.retry_count += 1
                if job.run_id:
                    await self.send(retry_scheduled=wire.WorkerRetryScheduled(
                        dispatch_id=job.request_id, attempt=job.retry_count, delay_seconds=max(0, delay)))
                await asyncio.sleep(max(0, delay))

    async def execute(self, job: wire.ExecuteFunction):
        uuid.UUID(job.ticker_id)
        name, separator, owner = job.function_name.partition("@")
        if (separator and owner != self.worker.name) or name not in self.worker._functions:
            raise ValueError(f"Unknown function {job.function_name!r} on this worker")
        fn = self.worker._functions[name]
        async with self.slots:
            self.active += 1
            try:
                payload = _request_bytes(job.request_payload)
                if fn.request is None and payload:
                    raise ValueError(f"{name} takes no request")
                request = (
                    fn.request.adapter.validate_json(payload, strict=True) if fn.request else None
                )

                async def write_log(message: str, level: int) -> None:
                    # Python's DEBUG through CRITICAL are 10..50; TickerQ uses 1..5.
                    severity = max(0, min(5, level // 10))
                    await self.send(
                        log_line=wire.LogLine(
                            dispatch_id=job.request_id,
                            ticker_id=job.ticker_id,
                            ticker_type=job.type,
                            function_name=job.function_name,
                            source="sdk",
                            category="TickerQ.Python",
                            message=str(message)[:8192],
                            level=severity,
                            unix_ms=int(time.time() * 1000),
                        )
                    )

                context = JobContext(
                    job.ticker_id,
                    job.function_name,
                    request,
                    job.parent_id or None,
                    _parent_result(job),
                    job.scheduled_for.ToDatetime(tzinfo=timezone.utc),
                    job.retry_count,
                    write_log,
                    job.run_id or job.request_id,
                )
                value = await fn.handler(context)
                if fn.result is None:
                    if value is not None:
                        raise ValueError(f"{name} returned a value without a declared result type")
                    return None
                data = fn.result.encode(value)
                if len(data) > _MAX_RESULT:
                    raise ValueError("Result exceeds 1 MiB")
                return wire.ResultEnvelope(
                    payload=data,
                    envelope_version=1,
                    media_type=MEDIA_TYPE,
                    contract_id=fn.result.fingerprint,
                    contract_type=fn.result.type_name,
                )
            finally:
                self.active -= 1
