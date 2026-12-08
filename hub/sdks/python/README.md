# TickerQ Python worker SDK

Run async Python jobs on a TickerQ application through its existing gRPC worker endpoint.
Core holds the schedules and execution history. The worker opens an outbound connection using the
API key configured with `AddSdkWorkers`.

[Run your first Python worker with tickerq-sdk](https://tickerq.net/docs/5.x/workers/python) to install the package from PyPI, register a typed function, and see the result in the dashboard.

## Run the sample

From the TickerQ repository root, install the SDK into an environment running Python 3.10 or later.
Set `TICKERQ_NODE_KEY` to the same key as the running scheduler.

```sh
python3 -m venv .venv
. .venv/bin/activate
python -m pip install ./hub/sdks/python
python samples/TickerQ.Sample.PythonGrpcWorker/worker.py
```

The sample connects to `http://localhost:5341`. Set `TICKERQ_GRPC_URL` to your scheduler's HTTPS gRPC
address for a remote deployment. The SDK uses gRPC’s default trust roots for HTTPS and accepts custom CA
bytes through `root_certificates`.

In the dashboard, open **Cluster → Python workers → analytics-worker**. Create a time or cron job
for **Analytics.Report**, or add it to a chain alongside .NET and Node.js functions. The report
includes its direct parent's greeting when available. Use **Analytics.Wait** to try cancellation.

## Define a job

```python
import asyncio
import os

from pydantic import BaseModel
from tickerq import JobContext, Worker

worker = Worker(name="reports", endpoint=os.environ["TICKERQ_GRPC_URL"],
                api_key=os.environ["TICKERQ_NODE_KEY"])

class ReportRequest(BaseModel):
    name: str

@worker.function("Billing.Report", request=ReportRequest, result=str, example={"name": "TickerQ"})
async def report(ctx: JobContext[ReportRequest]) -> str:
    await ctx.log(f"Preparing report for {ctx.request.name}")
    return f"Report for {ctx.request.name}"

asyncio.run(worker.run())
```

The decorator registers the request and result JSON schemas with Core. Omit `request` for functions
that take no input and omit `result` for functions that return no value. Access the direct parent's
decoded JSON via `ctx.parent_result`. A successful result may contain up to 1 MiB of UTF-8 JSON.
The dashboard uses the request schema for creation, duplication, and reruns.

Each worker serves up to `max_concurrency` async handlers at once (default 4). Dashboard cancellation
cancels the handler's asyncio task. Use `try/finally` for cleanup and allow cancellation to propagate.
On a connection loss the worker cancels work for that stream and reconnects with backoff.
Core records retry counts and the configured delay in run history. A retry gets a fresh
validated request and the same `ctx.run_id`. Pass that ID to external services that support
idempotent operations.

## Schedule jobs from Python

A connected worker with the scheduling permission can create, update and remove time and
cron jobs using `worker.jobs`. Pass the request as a JSON-compatible Python value.
This example can run inside a handler. For a producer that runs alongside `worker.run()`,
await `worker.wait_connected()` before scheduling.

```python
from datetime import datetime, timezone
from uuid import uuid4

job_id = str(uuid4())
await worker.jobs.add_time([{
    "id": job_id,
    "function": "Billing.Report@reports",
    "executionTime": datetime.now(timezone.utc).isoformat(),
    "request": {"name": "September"},
}])
```

Use `update_time`, `remove_time`, `add_cron`, `update_cron`, and `remove_cron` for the
other mutations. Each returns the number of affected rows. With request-read permission,
`get_time_request(id)` and `get_occurrence_request(id)` return the stored JSON bytes, or
`None` when absent. If a connection is lost while waiting for a mutation, check its assigned
ID in Core before issuing it again.

## Development

Run `python -m unittest discover -s hub/sdks/python/tests` after installing the package. To rebuild
the checked-in protobuf bindings, install `grpcio-tools==1.71.0` and run this from the repository root:

```sh
python -m grpc_tools.protoc \
  -Itickerq/_proto=hub/remoteExecutor/TickerQ.RemoteExecutor/Protos \
  --python_out=hub/sdks/python/src --pyi_out=hub/sdks/python/src \
  --grpc_python_out=hub/sdks/python/src \
  hub/remoteExecutor/TickerQ.RemoteExecutor/Protos/worker_service.proto
```

## License

The Python worker SDK is covered by the [TickerQ Software License Agreement](LICENSE.md) under Schedule A.
