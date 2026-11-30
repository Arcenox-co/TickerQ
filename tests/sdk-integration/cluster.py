"""Disposable Core/SQLite cluster and real SDK processes for the integration tests."""

import base64
import json
import os
import secrets
import socket
import subprocess
import sys
import tempfile
import time
from contextlib import ExitStack
from pathlib import Path
from urllib.error import HTTPError, URLError
from urllib.request import Request, urlopen

HERE = Path(__file__).resolve().parent
ROOT = HERE.parents[1]
SAMPLES = ROOT / "samples"
RUNTIMES = {"dotnet": "billing-worker", "nodejs": "node-demo", "python": "analytics-worker"}


class DashboardError(AssertionError):
    def __init__(self, method, path, status, body):
        super().__init__(f"{method} {path} returned {status}: {body[:700]!r}")
        self.status = status
        self.body = body


def until(description, check, timeout=45):
    end = time.monotonic() + timeout
    while True:
        value = check()
        if value:
            return value
        if time.monotonic() >= end:
            raise AssertionError(f"Timed out waiting for {description}")
        time.sleep(0.15)


class Cluster:
    def __init__(self, stack: ExitStack):
        self.stack = stack
        self.directory = Path(stack.enter_context(tempfile.TemporaryDirectory(prefix="tickerq-sdk-")))
        target = Path("bin/Debug") / os.getenv("TICKERQ_TEST_TFM", "net10.0")
        self.core = SAMPLES / "TickerQ.Sample.NodeGrpc" / target / "TickerQ.Sample.NodeGrpc.dll"
        self.dotnet = Path(os.environ.get("TICKERQ_TEST_DOTNET", HERE / "dotnet" / target / "WorkerFixture.dll"))
        for binary in (self.core, self.dotnet, ROOT / "hub/sdks/node/dist/index.js"):
            if not binary.is_file():
                raise FileNotFoundError(f"Build {binary} first (see docs/node-grpc-workers.md).")
        with socket.socket() as http, socket.socket() as grpc:
            http.bind(("127.0.0.1", 0))
            grpc.bind(("127.0.0.1", 0))
            http_port, grpc_port = http.getsockname()[1], grpc.getsockname()[1]
        self.api_url = f"http://127.0.0.1:{http_port}/tickerq/dashboard/api/dashboard"
        self.env = dict(
            os.environ,
            TICKERQ_NODE_KEY=secrets.token_hex(32),
            TICKERQ_EXECUTOR_KEY=secrets.token_hex(32),
            TICKERQ_PRODUCER_KEY=secrets.token_hex(32),
            TICKERQ_DASHBOARD_PORT=str(http_port),
            TICKERQ_GRPC_PORT=str(grpc_port),
            TICKERQ_GRPC_URL=f"http://127.0.0.1:{grpc_port}",
            Logging__LogLevel__Default="Information",
        )
        self.env["Logging__LogLevel__Microsoft"] = "Warning"
        self.processes = {}

    @staticmethod
    def stop(proc):
        if proc.poll() is None:
            proc.terminate()
            try:
                proc.wait(timeout=8)
            except subprocess.TimeoutExpired:
                proc.kill()
                proc.wait(timeout=5)

    def start(self, name, *command, env=None):
        log = self.stack.enter_context((self.directory / (name + ".log")).open("a"))
        proc = subprocess.Popen(
            command, cwd=self.directory, env={**self.env, **(env or {})}, stdout=log, stderr=subprocess.STDOUT
        )
        self.processes[name] = proc
        self.stack.callback(self.stop, proc)
        return proc

    def ready(self):
        if not self.env.get("TICKERQ_LICENSE_PATH"):
            with (self.directory / "core.log").open() as log:
                if "execution is disabled until a valid certificate" in log.read(32768):
                    raise RuntimeError(
                        "Set TICKERQ_LICENSE_PATH to a development license that permits job execution."
                    )
        for name, proc in self.processes.items():
            if proc.poll() is not None:
                tail = (self.directory / (name + ".log")).read_text(errors="replace")[-2500:]
                raise RuntimeError(f"{name} exited with {proc.returncode}\n{tail}")
        try:
            workers = self.api("/cluster")["workers"]
        except (URLError, ConnectionError):
            return False
        healthy = {
            w["runtime"]: w["name"]
            for w in workers
            if w["healthStatus"] == "Healthy" and w["name"] in RUNTIMES.values()
        }
        return healthy == RUNTIMES

    def add_replica(self):
        peer = Cluster(self.stack)
        peer.directory = self.directory
        peer.env.update({k: self.env[k] for k in ("TICKERQ_NODE_KEY", "TICKERQ_EXECUTOR_KEY", "TICKERQ_PRODUCER_KEY")})
        self.env.update(TICKERQ_CORE_NAME="core-a", TICKERQ_CORE_PEERS=peer.env["TICKERQ_GRPC_URL"])
        peer.env.update(TICKERQ_CORE_NAME="core-b", TICKERQ_CORE_PEERS=self.env["TICKERQ_GRPC_URL"])
        return peer

    def launch(self):
        self.start("core", "dotnet", self.core)
        def listening():
            try:
                self.api("/cluster")
                return True
            except (URLError, ConnectionError):
                return False
        until("Core accepting registrations", listening, 65)
        self.start("dotnet", "dotnet", self.dotnet)
        self.start("nodejs", "node", self.env.get("TICKERQ_TEST_NODE", SAMPLES / "TickerQ.Sample.NodeGrpc/worker.mjs"))
        self.start("python", sys.executable, HERE / "python-worker.py",
                   env={"TICKERQ_NODE_KEY": self.env["TICKERQ_EXECUTOR_KEY"]})
        until("three SDK registrations", self.ready, 65)

    def restart_core(self):
        self.stop(self.processes["core"])
        self.start("core", "dotnet", self.core)
        until("all three SDKs to reconnect", self.ready, 65)

    def api(self, path, data=None, *, method=None, expected=None, authenticated=True):
        headers = {"Content-Type": "application/json"}
        if authenticated:
            headers["Authorization"] = "Basic " + base64.b64encode(b"admin:admin").decode()
        request = Request(
            self.api_url + path,
            headers=headers,
            method=method,
            data=json.dumps(data).encode() if data is not None else None,
        )
        try:
            response = urlopen(request, timeout=8)
        except HTTPError as error:
            response = error
        with response:
            status, raw = response.status, response.read()
        if (expected is not None and status != expected) or (
            expected is None and not 200 <= status < 300
        ):
            raise DashboardError(request.get_method(), path, status, raw)
        if status < 400 and raw:
            return json.loads(raw)
        return None
