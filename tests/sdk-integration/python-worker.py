import asyncio
import runpy
from pathlib import Path

from pydantic import BaseModel

from tickerq import JobContext

sample = Path(__file__).resolve().parents[2] / "samples/TickerQ.Sample.PythonGrpcWorker/worker.py"
worker = runpy.run_path(str(sample))["worker"]


@worker.function("Test.Transient", result=int)
async def transient(context: JobContext[None]) -> int:
    await context.log(f"Attempt {context.retry_count}")
    if context.retry_count == 0:
        raise RuntimeError("Temporary downstream outage")
    return context.retry_count


class Receipt(BaseModel):
    wait_for_reply: bool


def append_receipt(run_id):
    with Path("receipts.txt").open("a") as receipts:
        receipts.write(run_id + "\n")


@worker.function("Test.WriteReceipt", request=Receipt, result=str)
async def write_receipt(context: JobContext[Receipt]) -> str:
    # The receipt is external to Core's store and survives both Core and worker restarts.
    await asyncio.to_thread(append_receipt, context.run_id)
    if context.request.wait_for_reply:
        try:
            await asyncio.sleep(120)
        except asyncio.CancelledError:
            await asyncio.to_thread(Path("receipt-cancelled.txt").write_text, context.run_id)
            raise
    return context.run_id


@worker.function("Test.CheckPermissions", result=int)
async def permissions(context: JobContext[None]) -> int:
    denied = 0
    for operation in (worker.jobs.get_time_request(context.ticker_id),
                      worker.jobs.remove_time([context.ticker_id])):
        try:
            await operation
        except RuntimeError as error:
            if "permission" not in str(error):
                raise
            denied += 1
    return denied


@worker.function("Test.LongRunning", result=str)
async def long_running(context: JobContext[None]) -> str:
    await context.log("Started long-running reconciliation")
    await asyncio.sleep(305)
    return context.run_id


if __name__ == "__main__":
    asyncio.run(worker.run())
