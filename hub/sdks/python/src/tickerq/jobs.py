"""Job operations on the worker's authenticated Core connection."""

import base64
import json
import uuid
from collections.abc import Mapping, Sequence
from typing import Any

from ._proto import worker_service_pb2 as wire


class Jobs:
    def __init__(self, request):
        self._request = request

    async def _write(self, field, message, jobs):
        entities = []
        for job in jobs:
            entity = dict(job)
            if "request" in entity:
                entity["request"] = base64.b64encode(
                    json.dumps(entity["request"], ensure_ascii=False, allow_nan=False).encode()
                ).decode()
            entities.append(entity)
        reply = await self._request(field, message(entities_json=json.dumps(entities).encode()))
        return reply.affected

    async def add_time(self, jobs: Sequence[Mapping[str, Any]]) -> int:
        return await self._write("add_time_tickers", wire.AddTimeTickersRequest, jobs)

    async def update_time(self, jobs: Sequence[Mapping[str, Any]]) -> int:
        return await self._write("update_time_tickers", wire.UpdateTimeTickersRequest, jobs)

    async def remove_time(self, ids: Sequence[str]) -> int:
        reply = await self._request("remove_time_tickers", wire.RemoveTimeTickersRequest(ids=ids))
        return reply.affected

    async def add_cron(self, jobs: Sequence[Mapping[str, Any]]) -> int:
        return await self._write("insert_cron_tickers", wire.InsertCronTickersRequest, jobs)

    async def update_cron(self, jobs: Sequence[Mapping[str, Any]]) -> int:
        return await self._write("update_cron_tickers", wire.UpdateCronTickersRequest, jobs)

    async def remove_cron(self, ids: Sequence[str]) -> int:
        reply = await self._request("remove_cron_tickers", wire.RemoveCronTickersRequest(ids=ids))
        return reply.affected

    async def get_time_request(self, ticker_id: str) -> bytes | None:
        reply = await self._request("get_time_ticker_request",
                                    wire.GetTimeTickerRequestRequest(ticker_id=str(uuid.UUID(ticker_id))))
        return reply.payload if reply.found else None

    async def get_occurrence_request(self, occurrence_id: str) -> bytes | None:
        reply = await self._request("get_cron_occurrence_request",
                                    wire.GetCronTickerOccurrenceRequestRequest(ticker_id=str(uuid.UUID(occurrence_id))))
        return reply.payload if reply.found else None
