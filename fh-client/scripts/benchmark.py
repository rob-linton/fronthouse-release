"""Compare one local HTTP origin with the same origin behind fh-client.

Requires Python 3.9+, stable Cargo, Node.js and wrk 4.2.0. Only the two
temporary loopback listeners created here can receive benchmark requests.
Standard output is CSV. Run on an otherwise idle machine. Discard the
series if the script exits with an error, even if some rows were written.
"""
import asyncio
import contextlib
import csv
import http.client
import json
from pathlib import Path
import re
import subprocess
import sys
import tempfile

ROOT = Path(__file__).resolve().parents[1]
HOST = "127.0.0.1"
# Keep the default series below the per-host idle connection limit in proxy.rs.
CONNECTIONS = (1, 8)
ORIGIN = """
const body = Buffer.alloc(1024, 120);
const server = require('node:http').createServer((request, response) => {
    response.writeHead(200, {'Content-Length': body.length});
    response.end(body);
});
server.listen(0, '127.0.0.1', () => console.log('Listening on 127.0.0.1:' + server.address().port));
"""


async def discard_logs(stream):
    # The proxy logs each request. Keep draining the pipe throughout the test.
    while await stream.read(65536):
        pass


@contextlib.asynccontextmanager
async def listener(command, directory):
    process = await asyncio.create_subprocess_exec(
        *command, cwd=directory, stdout=asyncio.subprocess.PIPE
    )
    try:
        async def ready():
            async for line in process.stdout:
                match = re.search(rb"Listening on 127\.0\.0\.1:(\d+)", line)
                if match:
                    return int(match[1])
            raise RuntimeError("Listener exited during startup")

        port = await asyncio.wait_for(ready(), 15)
        drain = asyncio.create_task(discard_logs(process.stdout))
        try:
            yield port
        finally:
            drain.cancel()
            with contextlib.suppress(asyncio.CancelledError):
                await drain
    finally:
        if process.returncode is None:
            process.terminate()
        try:
            await asyncio.wait_for(process.communicate(), 3)
        except asyncio.TimeoutError:
            process.kill()
            await process.communicate()


def check_body(port):
    with contextlib.closing(http.client.HTTPConnection(HOST, port, timeout=3)) as conn:
        conn.request("GET", "/bench")
        response = conn.getresponse()
        if response.status != 200 or response.read() != b"x" * 1024:
            raise RuntimeError("Expected HTTP 200 with the synthetic 1 KiB body")


async def sample(port, connections, seconds):
    process = await asyncio.create_subprocess_exec(
        "wrk", "-t1", f"-c{connections}", f"-d{seconds}s", "--latency",
        f"http://{HOST}:{port}/bench", stdout=asyncio.subprocess.PIPE,
        stderr=asyncio.subprocess.STDOUT,
    )
    try:
        data, _ = await asyncio.wait_for(process.communicate(), seconds + 10)
    finally:
        if process.returncode is None:
            process.kill()
            await process.wait()
    report = data.decode()
    if process.returncode or "Socket errors" in report or "Non-2xx" in report:
        raise RuntimeError(report)

    def capture(pattern):
        match = re.search(pattern, report, re.MULTILINE)
        if not match:
            raise RuntimeError(report)
        return match.groups()

    def latency_us(percentile):
        value, unit = capture(rf"^\s*{percentile}%\s+([\d.]+)(us|ms|s)\b")
        return round(float(value) * {"us": 1, "ms": 1000, "s": 1000000}[unit], 2)

    count, = capture(r"(\d+) requests in")
    rate, = capture(r"^Requests/sec:\s+([\d.]+)")
    if int(count) == 0:
        raise RuntimeError(report)
    return count, rate, latency_us(50), latency_us(99)


async def compare(direct, proxy):
    writer = csv.writer(sys.stdout, lineterminator="\n")
    writer.writerow(["connections", "round", "path", "requests", "requests_s", "p50_us", "p99_us"])
    paths = [("direct", direct), ("proxy", proxy)]
    for connections in CONNECTIONS:
        for _, port in paths:
            await sample(port, connections, 2)
        for trial in range(1, 5):
            for label, port in paths if trial % 2 else reversed(paths):
                await asyncio.to_thread(check_body, port)
                row = await sample(port, connections, 5)
                writer.writerow([connections, trial, label, *row])
                sys.stdout.flush()


async def main():
    subprocess.run(["cargo", "build", "--release", "--locked"], cwd=ROOT, check=True)
    metadata = json.loads(subprocess.check_output(
        ["cargo", "metadata", "--locked", "--no-deps", "--format-version", "1"], cwd=ROOT
    ))
    exe = Path(metadata["target_directory"]) / "release" / "fh-client"
    with tempfile.TemporaryDirectory() as tmp:
        async with listener(["node", "-e", ORIGIN], tmp) as origin:
            Path(tmp, "fh-client.config").write_text(f"""
[server]
listen_address = "{HOST}:0"
[redis]
enabled = false
connection_string = "redis://127.0.0.1:6379"
[[routes]]
path_prefix = "/"
upstreams = [{{ url = "http://{HOST}:{origin}", weight = 1 }}]
""")
            async with listener([exe], tmp) as proxy:
                await compare(origin, proxy)


if __name__ == "__main__":
    asyncio.run(main())
