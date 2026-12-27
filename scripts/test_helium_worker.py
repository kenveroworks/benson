#!/usr/bin/env python3
"""Exercise the production worker against a disposable profile on macOS."""

import json
import os
from pathlib import Path
import selectors
import subprocess
import tempfile
import threading
import time
import urllib.error
import urllib.parse
import urllib.request
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer


ROOT = Path(__file__).resolve().parents[1]
BROWSER = ROOT / "Sources/Jarvis/Browser"
WORKER = Path.home() / "Library/Application Support/Benson/Benson Browser.app"
HARNESS = r"""import Foundation
@main struct HeliumProbe {
    static func main() async {
        let worker = URL(fileURLWithPath: CommandLine.arguments[1], isDirectory: true)
        let profile = URL(fileURLWithPath: CommandLine.arguments[2], isDirectory: true)
        let helium = DedicatedHelium(worker: worker, profile: profile)
        async let first = helium.port()
        async let second = helium.port()
        let (port, concurrentPort) = await (first, second)
        precondition(port == concurrentPort)
        guard let port else { print("unavailable"); return }
        FileHandle.standardOutput.write(Data("\(port)\n".utf8))
        _ = readLine()
        withExtendedLifetime(helium) {}
    }
}
"""


def get(url, method="GET"):
    with urllib.request.urlopen(urllib.request.Request(url, method=method), timeout=1) as response:
        return json.load(response)


def until(condition, timeout=5):
    deadline = time.monotonic() + timeout
    while time.monotonic() < deadline:
        if result := condition():
            return result
        time.sleep(0.1)
    raise AssertionError("Timed out waiting for the worker")


def port_closed(base):
    try:
        get(base + "/json/version")
    except urllib.error.URLError:
        return True
    return False


def identities():
    lines = subprocess.check_output(
        ["swift", "-e", r'''import AppKit
for id in ["net.imput.helium", "com.kenveroworks.benson.browser"] {
    print(NSRunningApplication.runningApplications(withBundleIdentifier: id).map(\.processIdentifier).sorted())
}'''], text=True,
    ).splitlines()
    return tuple(json.loads(line) for line in lines)


def process_exited(pid):
    try:
        os.kill(pid, 0)
    except ProcessLookupError:
        return True
    return False


class FixturePage(BaseHTTPRequestHandler):
    def do_GET(self):
        body = b"<script>document.title='Benson isolation check'</script>"
        self.send_response(200)
        self.send_header("Content-Type", "text/html")
        self.send_header("Content-Length", str(len(body)))
        self.end_headers()
        self.wfile.write(body)

    def log_message(self, *_):
        pass


def main():
    if not WORKER.is_dir():
        raise SystemExit("Run scripts/prepare_helium_worker.sh first.")
    personal, workers = identities()
    assert not workers, "Quit Benson before running the isolated worker test."
    with (tempfile.TemporaryDirectory(prefix="benson-helium-test-") as directory,
          ThreadingHTTPServer(("127.0.0.1", 0), FixturePage) as fixture):
        threading.Thread(target=fixture.serve_forever, daemon=True).start()
        scratch = Path(directory)
        harness = scratch / "HeliumProbe.swift"
        binary = scratch / "probe"
        harness.write_text(HARNESS)
        subprocess.run(["swiftc", "-swift-version", "6", "-parse-as-library", "-o", binary, harness,
                        BROWSER / "DedicatedHelium.swift", BROWSER / "LocalCDPNoRedirectDelegate.swift"], check=True)
        failure = subprocess.check_output([binary, "/Applications/Helium.app", scratch / "rejected"], text=True)
        assert failure.strip() == "unavailable"
        assert not (scratch / "rejected").exists()
        profile = scratch / "profile"
        for crashing in (False, True, False):
            with subprocess.Popen([binary, WORKER, profile], stdin=subprocess.PIPE, stdout=subprocess.PIPE,
                                  text=True) as host:
                try:
                    with selectors.DefaultSelector() as selector:
                        selector.register(host.stdout, selectors.EVENT_READ)
                        assert selector.select(15), "The worker never started"
                    port = int(host.stdout.readline())
                    def check_identity():
                        normal, workers = identities()
                        assert normal == personal, (personal, normal)
                        assert len(workers) <= 1, workers
                        return workers

                    [worker_pid] = until(check_identity)
                    base = f"http://127.0.0.1:{port}"
                    url = urllib.parse.quote(f"http://127.0.0.1:{fixture.server_port}/", safe="")
                    page = get(base + "/json/new?" + url, "PUT")["id"]
                    until(lambda: any(tab["id"] == page and tab["title"] == "Benson isolation check"
                                      for tab in get(base + "/json/list")))
                    if crashing:
                        host.kill()
                    else:
                        host.stdin.close()
                    host.wait(timeout=5)
                    until(lambda: port_closed(base))
                    until(lambda: process_exited(worker_pid), timeout=15)
                finally:
                    if host.poll() is None:
                        host.kill()
        print("Rejected regular Helium and verified rendering, app identity, and shutdown over three launches.")


if __name__ == "__main__":
    main()
