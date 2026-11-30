#!/usr/bin/env python3
"""Seeds the example scripts and libraries into a running TickerQ dashboard, then publishes the scripts.

    python3 seed-scripts.py [--url http://localhost:5210/tickerq/dashboard] [--user admin:admin] [--with-lodash]

Every *.js next to this file is a script; its *.json sidecar holds the function name, description, request schema,
libraries and limits. libraries/*.js are libraries with their own sidecars. Existing scripts get their draft updated
and republished; existing libraries are left alone (they are immutable).
"""
import argparse
import base64
import json
import pathlib
import sys
import urllib.error
import urllib.request

HERE = pathlib.Path(__file__).resolve().parent
LODASH_URL = "https://cdn.jsdelivr.net/npm/lodash@4.17.21/lodash.min.js"


class Api:
    def __init__(self, base: str, user: str) -> None:
        self.base = base.rstrip("/") + "/api/dashboard"
        self.auth = "Basic " + base64.b64encode(user.encode()).decode()

    def call(self, method: str, path: str, body=None):
        data = None if body is None else json.dumps(body).encode()
        request = urllib.request.Request(self.base + path, data=data, method=method)
        request.add_header("Authorization", self.auth)
        if data is not None:
            request.add_header("Content-Type", "application/json")
        try:
            with urllib.request.urlopen(request, timeout=60) as response:
                text = response.read().decode()
                return response.status, (json.loads(text) if text else None)
        except urllib.error.HTTPError as error:
            text = error.read().decode()
            try:
                return error.code, json.loads(text)
            except json.JSONDecodeError:
                return error.code, {"error": text}


def fail(message: str) -> None:
    print(f"error: {message}", file=sys.stderr)
    sys.exit(1)


def seed_libraries(api: Api, with_lodash: bool) -> None:
    status, listing = api.call("GET", "/scripts/libraries")
    if status != 200 or not listing.get("available"):
        fail("scripting is not available on this dashboard; add TickerQ.Scripting and AddScripting()")
    existing = {library["name"] for library in listing["libraries"]}

    sources = []
    for path in sorted((HERE / "libraries").glob("*.js")):
        meta = json.loads(path.with_suffix(".json").read_text())
        sources.append((meta, path.read_text()))
    if with_lodash:
        try:
            with urllib.request.urlopen(LODASH_URL, timeout=60) as response:
                sources.append(({"name": "lodash", "libraryVersion": "4.17.21",
                                 "description": "lodash UMD build from jsDelivr"}, response.read().decode()))
        except (urllib.error.URLError, OSError) as error:
            print(f"skipping lodash: could not download it ({error})")

    for meta, source in sources:
        if meta["name"] in existing:
            print(f"library {meta['name']}: already there")
            continue
        status, result = api.call("POST", "/scripts/libraries", {**meta, "source": source})
        if status != 201:
            fail(f"adding library {meta['name']} failed with {status}: {result.get('error')}")
        print(f"library {meta['name']}: added, defines {', '.join(result['summary']['globals']) or 'no globals'}")


def seed_scripts(api: Api) -> None:
    status, listing = api.call("GET", "/scripts")
    if status != 200:
        fail(f"listing scripts failed with {status}")
    if not listing.get("canManage"):
        fail("this user may not manage scripts; grant it with AllowScriptManagement")
    existing = {script["name"]: script for script in listing["scripts"]}

    for path in sorted(HERE.glob("*.js")):
        meta = json.loads(path.with_suffix(".json").read_text())
        schema = meta.get("requestSchemaJson")
        draft = {
            "source": path.read_text(),
            "description": meta.get("description", ""),
            "requestSchemaJson": json.dumps(schema) if schema else None,
            "requestRequired": bool(meta.get("requestRequired")),
            "libraries": meta.get("libraries", []),
            "timeoutSeconds": meta.get("timeoutSeconds"),
            "maxStatements": meta.get("maxStatements"),
            "memoryLimitBytes": meta.get("memoryLimitBytes"),
            "maxConcurrency": meta.get("maxConcurrency", 0),
        }
        name = meta["name"]
        if name in existing:
            current = existing[name]
            status, detail = api.call("PUT", f"/scripts/{current['id']}/draft",
                                      {"draft": draft, "expectedVersion": current["version"]})
            action = "updated"
        else:
            status, detail = api.call("POST", "/scripts", {"name": name, "draft": draft})
            action = "created"
        if status not in (200, 201):
            fail(f"{name}: {action.rstrip('d')}ing failed with {status}: {detail.get('error')}")

        validation = detail.get("draftValidation") or {}
        if not validation.get("isValid"):
            problems = "; ".join(f"line {d.get('line')}: {d['message']}" for d in validation.get("diagnostics", []))
            fail(f"{name}: the draft is invalid: {problems}")

        summary = detail["summary"]
        status, published = api.call("POST", f"/scripts/{summary['id']}/publish", {"expectedVersion": summary["version"]})
        if status != 200:
            fail(f"{name}: publishing failed with {status}: {published.get('error')}")
        print(f"script {name}: {action}, published as version {published['summary']['publishedVersion']}")


def main() -> None:
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument("--url", default="http://localhost:5210/tickerq/dashboard", help="the dashboard's base URL")
    parser.add_argument("--user", default="admin:admin", help="user:password for Basic authentication")
    parser.add_argument("--with-lodash", action="store_true", help="also download and add lodash as a library")
    args = parser.parse_args()

    api = Api(args.url, args.user)
    seed_libraries(api, args.with_lodash)
    seed_scripts(api)
    print(f"done; open {args.url}/scripts")


if __name__ == "__main__":
    main()
