"""Wire contracts shared by the worker manifest and the dashboard payload editor."""

import hashlib
import json
import math
from collections.abc import Callable
from dataclasses import dataclass
from typing import Any

from pydantic import TypeAdapter

DIALECT = "https://json-schema.org/draft/2020-12/schema"
MEDIA_TYPE = "application/json"
MISSING = object()


def _canonical(value: Any, depth: int = 0) -> Any:
    # Core sorts by UTF-16 code units and normalizes only JSON-safe integers.
    if depth > 64:
        raise ValueError("Schema nesting exceeds 64 levels")
    if isinstance(value, dict):
        keys = sorted(value, key=lambda key: key.encode("utf-16-be"))
        return {key: _canonical(value[key], depth + 1) for key in keys}
    if isinstance(value, list):
        return [_canonical(item, depth + 1) for item in value]
    if type(value) in (int, float):
        if not math.isfinite(value) or abs(value) > 2**53 - 1 or int(value) != value:
            raise ValueError("TickerQ contract schemas support only JSON-safe integer constraints")
        return int(value)
    return value


def _json(value: Any) -> str:
    return json.dumps(value, ensure_ascii=False, allow_nan=False, separators=(",", ":"))


class Contract:
    def __init__(self, model: Any, *, result: bool):
        self.adapter = TypeAdapter(model)
        schema = self.adapter.json_schema(mode="serialization" if result else "validation")
        self.type_name = schema.get("title") or getattr(model, "__name__", str(model))
        canonical = _canonical(schema)
        identity = _json(
            {
                "contractVersion": 1,
                "mediaType": MEDIA_TYPE,
                "required": not result,
                "schema": canonical,
            }
        )
        self.fingerprint = "sha256:" + hashlib.sha256(identity.encode()).hexdigest()
        self.manifest = {
            "typeName": self.type_name,
            "mediaType": MEDIA_TYPE,
            "schemaDialect": DIALECT,
            "schemaJson": _json(canonical),
            "fingerprint": self.fingerprint,
        }
        if not result:
            self.manifest["required"] = True

    def encode(self, value: Any) -> bytes:
        validated = self.adapter.validate_python(value, strict=True)
        return self.adapter.dump_json(validated, by_alias=True)


@dataclass
class Function:
    name: str
    handler: Callable
    request: Contract | None
    result: Contract | None
    example: Any
    priority: int

    def manifest(self) -> dict:
        entry = {"functionName": self.name, "taskPriority": self.priority, "contractVersion": 1}
        if self.request:
            contract = self.request.manifest.copy()
            if self.example is not MISSING:
                example = self.request.adapter.validate_python(self.example)
                value = self.request.encode(example).decode()
                contract["examples"] = [{"key": "default", "valueJson": value}]
                entry["requestExampleJson"] = value
            entry.update(requestType=self.request.type_name, requestContract=contract)
        if self.result:
            entry["resultContract"] = self.result.manifest
        return entry
