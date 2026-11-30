"""Install SDK distributions into empty consumer directories and run their workers against Core.

Run after the Debug Core/worker builds. Pass --previous with a directory containing an earlier
wheel, npm tarball and a dotnet/WorkerFixture.dll distribution to exercise an upgrade baseline.
"""
import argparse
import json
import os
import shutil
import subprocess
import sys
import tempfile
import xml.etree.ElementTree as ET
import zipfile
from contextlib import ExitStack
from pathlib import Path

from cluster import HERE, ROOT, SAMPLES


def run(*args, cwd=None, env=None):
    subprocess.run(args, check=True, cwd=cwd, env=env)


def packages(directory):
    feed = directory / "feed"
    feed.mkdir()
    for project in ("src/TickerQ.Utilities", "src/TickerQ", "hub/sdks/dotnet/TickerQ.SDK"):
        run("dotnet", "pack", ROOT / project, "-c", "Debug", "--no-build", "--no-restore", "-o", feed)
    with zipfile.ZipFile(next(feed.glob("TickerQ.SDK.*.nupkg"))) as package:
        spec = ET.fromstring(package.read("TickerQ.SDK.nuspec"))
        version = spec.find(".//{*}version").text
    worker = directory / "dotnet"
    worker.mkdir()
    for name in ("Program.cs", "BillingJobs.cs"):
        shutil.copy(SAMPLES / "TickerQ.Sample.DotNetGrpcWorker" / name, worker)
    shutil.copy(HERE / "dotnet/ProducerJob.cs", worker)
    project = worker / "WorkerFixture.csproj"
    tfm = os.getenv("TICKERQ_TEST_TFM", "net10.0")
    project.write_text(f"""<Project Sdk="Microsoft.NET.Sdk">
      <PropertyGroup><TargetFramework>{tfm}</TargetFramework><OutputType>Exe</OutputType>
        <ImplicitUsings>enable</ImplicitUsings><Nullable>enable</Nullable></PropertyGroup>
      <ItemGroup><FrameworkReference Include="Microsoft.AspNetCore.App"/>
        <PackageReference Include="TickerQ" Version="{version}"/>
        <PackageReference Include="TickerQ.SDK" Version="{version}"/></ItemGroup>
    </Project>""")
    config = ET.Element("configuration")
    sources = ET.SubElement(config, "packageSources")
    ET.SubElement(sources, "clear")
    # Reuse downloaded third-party packages when available, keeping the TickerQ source pinned.
    cache = Path(os.environ.get("NUGET_PACKAGES", Path.home() / ".nuget/packages"))
    for name, url in (("packed", feed), ("cache", cache), ("nuget.org", "https://api.nuget.org/v3/index.json")):
        ET.SubElement(sources, "add", key=name, value=str(url))
    mapping = ET.SubElement(config, "packageSourceMapping")
    for name, pattern in (("packed", "TickerQ*"), ("cache", "*"), ("nuget.org", "*")):
        ET.SubElement(ET.SubElement(mapping, "packageSource", key=name), "package", pattern=pattern)
    conf = directory / "NuGet.Config"
    ET.ElementTree(config).write(conf)
    run("dotnet", "restore", project, "--packages", directory / "packages", "--configfile", conf,
        "-p:NuGetAudit=false", "--ignore-failed-sources")
    run("dotnet", "build", project, "--no-restore", "-o", worker / "bin")
    node = ROOT / "hub/sdks/node"
    run("npm", "run", "build", cwd=node)
    run("npm", "pack", "--pack-destination", directory, cwd=node)
    run(sys.executable, "-m", "build", "--wheel", "--no-isolation", "--outdir", directory, ROOT / "hub/sdks/python")
    return worker / "bin/WorkerFixture.dll"


def consumers(directory, distributions, binary, previous=False):
    py = directory / "python"
    run(sys.executable, "-m", "pip", "install", "--no-index", "--no-deps", "--target", py,
        next(distributions.glob("*.whl")))
    node = directory / "node"
    node.mkdir()
    (node / "package.json").write_text(json.dumps({"private": True}))
    run("npm", "install", "--ignore-scripts", "--no-audit", "--no-fund", "--package-lock=false",
        next(distributions.glob("*.tgz")), cwd=node)
    for path in (SAMPLES / "TickerQ.Sample.NodeGrpc/worker.mjs", HERE / "node-producer.mjs"):
        (node / path.name).write_text(path.read_text().replace("../../hub/sdks/node/dist/index.js", "@tickerq/sdk"))
    env = dict(os.environ, PYTHONPATH=str(py), TICKERQ_TEST_NODE=str(node / "worker.mjs"),
               TICKERQ_TEST_NODE_PRODUCER=str(node / "node-producer.mjs"), TICKERQ_TEST_DOTNET=str(binary))
    # Older wheels lack producer methods and attempt telemetry. Exercise their actual wire contract.
    cases = ["DirectWorkerTests.test_concurrent_reports", "DirectWorkerTests.test_cancellation",
             "DirectWorkerTests.test_z_scheduler_restart_preserves_history_and_restores_dispatch"] if previous else []
    run(sys.executable, HERE / "test_direct_sdks.py", *cases, env=env)
    return {name: env[name] for name in ("PYTHONPATH", "TICKERQ_TEST_NODE", "TICKERQ_TEST_DOTNET")}


def rolling_upgrade(previous, current):
    from cluster import RUNTIMES, Cluster, until
    from test_direct_sdks import REPORTS, DirectWorkerTests

    with ExitStack() as stack:
        cluster = Cluster(stack)
        cluster.env.update(previous)
        cluster.dotnet = Path(previous["TICKERQ_TEST_DOTNET"])
        cluster.launch()
        checks = DirectWorkerTests()
        checks.cluster = cluster
        for runtime in ("python", "dotnet", "nodejs"):
            name = RUNTIMES[runtime]

            def registration(name=name):
                return next((w["instanceId"] for w in cluster.api("/cluster")["workers"]
                             if w["name"] == name and w["healthStatus"] == "Healthy"), None)

            old_epoch = registration()
            cluster.stop(cluster.processes[runtime])
            if runtime == "python":
                cluster.start("python", sys.executable, HERE / "python-worker.py", env={
                    "PYTHONPATH": current["PYTHONPATH"], "TICKERQ_NODE_KEY": cluster.env["TICKERQ_EXECUTOR_KEY"]})
            elif runtime == "dotnet":
                cluster.start("dotnet", "dotnet", current["TICKERQ_TEST_DOTNET"])
            else:
                cluster.start("nodejs", "node", current["TICKERQ_TEST_NODE"])
            until(runtime + " package replacement", lambda old_epoch=old_epoch: (epoch := registration()) and epoch != old_epoch)
            for language, (fn, _, _) in REPORTS.items():
                job = checks.submit(fn, {"name": "rolling upgrade"})
                checks.check_greeting(job, language, "rolling upgrade")
            print("Rolling package replacement passed for", runtime, flush=True)


if __name__ == "__main__":
    parser = argparse.ArgumentParser()
    parser.add_argument("--previous", type=Path)
    args = parser.parse_args()
    with tempfile.TemporaryDirectory(prefix="tickerq-package-test-") as temp:
        directory = Path(temp)
        binary = packages(directory)
        current = consumers(directory, directory, binary)
        if args.previous:
            old = directory / "previous"
            old.mkdir()
            previous = consumers(old, args.previous.resolve(), args.previous.resolve() / "dotnet/WorkerFixture.dll", previous=True)
            rolling_upgrade(previous, current)
