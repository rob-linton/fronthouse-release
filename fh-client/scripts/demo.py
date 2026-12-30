#!/usr/bin/env python3
"""Exercise the built Rust proxy on loopback. No Redis or external clients."""
import collections
import contextlib
import http.client
import http.server
import json
import pathlib
import re
import socketserver
import subprocess
import tempfile
import threading
import time

ROOT = pathlib.Path(__file__).resolve().parents[1]
HOST = "127.0.0.1"


class LocalServer(socketserver.TCPServer):
    # Rebind A after shutdown. Avoid a reverse DNS lookup on every restart.
    allow_reuse_address = True


class Handler(http.server.BaseHTTPRequestHandler):
    def do_GET(self):
        body = self.server.label.encode()
        self.send_response(200)
        self.send_header("Content-Length", str(len(body)))
        self.end_headers()
        self.wfile.write(body)

    def log_message(self, *args):
        pass


@contextlib.contextmanager
def backend(label, port=0):
    server = LocalServer((HOST, port), Handler)
    server.label = label
    thread = threading.Thread(target=server.serve_forever, args=(0.05,), daemon=True)
    thread.start()
    try:
        yield server.server_address[1]
    finally:
        server.shutdown()
        thread.join()
        server.server_close()


@contextlib.contextmanager
def run_proxy(executable, a, b):
    with tempfile.TemporaryDirectory() as tmp:
        path = pathlib.Path(tmp)
        (path / "fh-client.config").write_text(f"""
[server]
listen_address = "{HOST}:0"
[redis]
enabled = false
connection_string = "redis://127.0.0.1:6379"
[loadbalancer]
failures_until_dead = 1
dead_upstream_cooldown = 2
max_retries = 1
max_body_size = 4096
[[routes]]
path_prefix = "/"
upstreams = [
  {{ url = "http://{HOST}:{a}", weight = 3 }},
  {{ url = "http://{HOST}:{b}", weight = 1 }}
]
health_check_path = "/ping"
health_check_interval = 1
""")
        log = path / "proxy.log"
        with log.open("wb") as out:
            proc = subprocess.Popen([executable], cwd=tmp, stdout=out, stderr=out)
        try:
            deadline = time.monotonic() + 15
            while time.monotonic() < deadline and proc.poll() is None:
                match = re.search(r"Listening on 127\.0\.0\.1:(\d+)", log.read_text())
                if match:
                    yield int(match[1])
                    return
                time.sleep(0.05)
            raise RuntimeError("Proxy did not start.\n" + log.read_text()[-1200:])
        finally:
            proc.terminate()
            try:
                proc.wait(timeout=3)
            except subprocess.TimeoutExpired:
                proc.kill()
                proc.wait()


def request(port, method="GET", data=None):
    with contextlib.closing(http.client.HTTPConnection(HOST, port, timeout=3)) as conn:
        conn.request(method, "/demo", data)
        response = conn.getresponse()
        return response.status, response.read().decode()


def sample(port, phase, expected_a):
    results = collections.Counter(request(port) for _ in range(16))
    a, b = results[200, "A"], results[200, "B"]
    print(f"{phase:16}  A={a:2}  B={b:2}", flush=True)
    if (a, b) != (expected_a, 16 - expected_a):
        raise RuntimeError(f"Unexpected results in {phase}: {results}")


def main():
    subprocess.run(["cargo", "build", "--locked", "--quiet"], cwd=ROOT, check=True)
    metadata = json.loads(subprocess.check_output(
        ["cargo", "metadata", "--locked", "--no-deps", "--format-version", "1"], cwd=ROOT
    ))
    exe = pathlib.Path(metadata["target_directory"]) / "debug" / "fh-client"
    with contextlib.ExitStack() as stack:
        first = stack.enter_context(contextlib.ExitStack())
        second = stack.enter_context(contextlib.ExitStack())
        a = first.enter_context(backend("A"))
        b = second.enter_context(backend("B"))
        port = stack.enter_context(run_proxy(exe, a, b))
        if request(port, "POST", b"x" * 4097)[0] != 413:
            raise RuntimeError("Oversized request body was accepted")
        sample(port, "Both available", 12)
        first.close()
        sample(port, "A stopped", 0)
        restored = stack.enter_context(contextlib.ExitStack())
        restored.enter_context(backend("A", a))
        time.sleep(2.2)  # The configured cooldown is two seconds.
        sample(port, "A restored", 12)
        # The first request discovers the outage. Further calls should fail fast.
        second.close()
        restored.close()
        statuses = [request(port)[0] for _ in range(2)]
        print(f"Both stopped      HTTP {statuses[0]} then {statuses[1]}")
        if statuses != [502, 503]:
            raise RuntimeError(f"Unexpected outage handling: {statuses}")


if __name__ == "__main__":
    main()
