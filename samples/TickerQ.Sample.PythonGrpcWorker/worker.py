import asyncio
import logging
import os

from pydantic import BaseModel, ConfigDict, Field

from tickerq import JobContext, Worker


class ReportRequest(BaseModel):
    model_config = ConfigDict(extra="forbid")
    name: str = Field(min_length=1)


class ReportResult(BaseModel):
    message: str
    upstream_message: str | None = None


worker = Worker(
    endpoint=os.getenv("TICKERQ_GRPC_URL", "http://localhost:5341"),
    api_key=os.environ["TICKERQ_NODE_KEY"],
    name="analytics-worker",
)


@worker.function(
    "Analytics.Report", request=ReportRequest, result=ReportResult, example={"name": "TickerQ"}
)
async def report(ctx: JobContext[ReportRequest]) -> ReportResult:
    await ctx.log(f"Preparing a Python report for {ctx.request.name}")
    upstream = ctx.parent_result.get("message") if isinstance(ctx.parent_result, dict) else None
    return ReportResult(message=f"Hello {ctx.request.name} from Python", upstream_message=upstream)


@worker.function("Analytics.Wait")
async def wait(ctx: JobContext[None]) -> None:
    await ctx.log("Waiting for 60 seconds")
    await asyncio.sleep(60)


if __name__ == "__main__":
    logging.basicConfig(level=logging.INFO)
    asyncio.run(worker.run())
