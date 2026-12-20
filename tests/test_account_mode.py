"""Exercise two real account workers; no database, HTTP, or gateway mocks.

Publish the host and set TOOLGATEWAY_ASSEMBLY, then run this file with Python 3.10+.
"""

import concurrent.futures
from contextlib import closing
import http.client
import json
import os
from pathlib import Path
import queue
import secrets
import sqlite3
import subprocess
import tempfile
import threading
from typing import Any
import urllib.parse
import uuid


# Every plugin the host registers; account mode forces the same startup flags off.
PLUGINS = ["OpenCli", "FlareSolverr", "JobSpy", "ResumeMatcherAI", "AiCounsel", "LinkedInMcp", "LinkedInEasyApply",
           "JobFunnel", "JobSync", "LinkedInJobsScraper", "SelfImprover", "JobOps", "RxResume", "ToolAgent"]


def isolated_environment(home: Path, values: dict[str, str]) -> dict[str, str]:
    """Return a child environment that inherits no host configuration in any letter case.

    On Windows os.environ upper-cases inherited names, so a copied MCP__APIKEY would sit beside a
    test's Mcp__ApiKey and .NET could read either one. Plugin startup is off, so a host that starts
    by mistake cannot update, install into, or run anything from the real plugin checkouts.
    """
    env = {name: value for name, value in os.environ.items()
           if name.upper() in {"PATH", "SYSTEMROOT", "WINDIR", "COMSPEC", "PATHEXT", "DOTNET_ROOT"}}
    env.update({"ASPNETCORE_ENVIRONMENT": "Production", "DOTNET_CLI_TELEMETRY_OPTOUT": "1",
                "HOME": str(home), "USERPROFILE": str(home), "APPDATA": str(home), "LOCALAPPDATA": str(home)})
    env.update({f"Plugins__{plugin}__{flag}": "false" for plugin in PLUGINS
                for flag in ["Enabled", "DaemonAutoStart", "ContainerAutoStart", "AutoStart"]})
    for name, value in values.items():
        for existing in [key for key in env if key.upper() == name.upper()]:
            del env[existing]
        env[name] = value
    return env


class Worker:
    """A published host with one private account directory and access key."""

    def __init__(self, directory: Path, assembly: Path, key: str | None = None) -> None:
        self.directory = directory
        self.key = key or secrets.token_urlsafe(32)
        self.directory.mkdir(parents=True, exist_ok=True)
        self.log = (directory / "test-host.log").open("a", encoding="utf-8")
        env = isolated_environment(directory, {
            "TOOLGATEWAY_ACCOUNT_ID": directory.name,
            "TOOLGATEWAY_ACCOUNT_DIRECTORY": str(directory),
            "TOOLGATEWAY_ACCOUNT_KEY": self.key,
            # Curated account configuration must override inherited host settings. The inherited
            # plugin path stays inside the account directory, so it never names a real checkout.
            "Mcp__ApiKey": "inherited-key-must-not-work",
            "Plugins__OpenCli__Enabled": "true",
            "Plugins__OpenCli__DaemonAutoStart": "true",
            "Plugins__OpenCli__LocalPath": str(directory / "inherited-opencli"),
            "Proxy__Apis__0__Name": "inherited-private-api",
            "Proxy__Apis__0__BaseUrl": "http://127.0.0.1:1",
        })
        self.process = subprocess.Popen(
            [os.environ.get("DOTNET_EXECUTABLE", "dotnet"), str(assembly), "--contentRoot", str(assembly.parent)],
            cwd=directory, env=env, stdin=subprocess.DEVNULL, stdout=subprocess.PIPE,
            stderr=subprocess.STDOUT, text=True, encoding="utf-8", errors="replace",
            creationflags=subprocess.CREATE_NO_WINDOW if os.name == "nt" else 0,
        )
        ready = queue.Queue()

        def read_output():
            for line in self.process.stdout:
                self.log.write(line)
                if line.startswith("ACCOUNT_READY "):
                    ready.put(json.loads(line[len("ACCOUNT_READY "):]))
            ready.put(None)

        self.reader = threading.Thread(target=read_output, daemon=True)
        self.reader.start()
        try:
            record = ready.get(timeout=90)
            assert record and record["accountId"] == directory.name, "Host did not report account readiness"
            self.port = record["port"]
        except BaseException:
            self.close()
            raise

    def request(self, route: str, body: Any = None, method: str = "GET", expected: int = 200,
                key: str | None = None, scheme: str = "Bearer") -> Any:
        """Send a real worker request and check the expected access decision."""
        connection = http.client.HTTPConnection("127.0.0.1", self.port, timeout=20)
        headers = {"Authorization": scheme + " " + (self.key if key is None else key),
                   "Accept": "application/json, text/event-stream"}
        if body is not None:
            headers["Content-Type"] = "application/json"
        try:
            connection.request(method, route, json.dumps(body) if body is not None else None, headers)
            response = connection.getresponse()
            data = response.read().decode("utf-8")
            assert response.status == expected, f"{method} {route}: expected {expected}, got {response.status}"
            try:
                return json.loads(data)
            except json.JSONDecodeError:
                return data
        finally:
            connection.close()

    def close(self) -> None:
        """Stop the child and close handles before removing its Windows directory."""
        if self.process.poll() is None:
            self.process.terminate()
            try:
                self.process.wait(timeout=10)
            except subprocess.TimeoutExpired:
                self.process.kill()
                self.process.wait(timeout=10)
        self.reader.join(timeout=5)
        self.process.stdout.close()
        self.log.close()


def main() -> None:
    """Verify account boundaries, host-operation denial, and restart persistence."""
    assembly = Path(os.environ["TOOLGATEWAY_ASSEMBLY"]).resolve(strict=True)
    with tempfile.TemporaryDirectory(prefix="toolgateway-account-tests-") as temporary:
        root = Path(temporary).resolve()
        workers = []
        try:
            # Both startups must fail validation; their environments cannot reach real plugin checkouts.
            invalid = subprocess.run([os.environ.get('DOTNET_EXECUTABLE', 'dotnet'), str(assembly)],
                cwd=root, env=isolated_environment(root, {'TOOLGATEWAY_ACCOUNT_ID': 'invalid'}),
                stdin=subprocess.DEVNULL, stdout=subprocess.PIPE, stderr=subprocess.STDOUT,
                timeout=20, creationflags=subprocess.CREATE_NO_WINDOW if os.name == 'nt' else 0,
                check=False)
            assert invalid.returncode != 0 and b'Invalid account worker configuration' in invalid.stdout, \
                'Partial account configuration must fail startup'
            weak = subprocess.run([os.environ.get('DOTNET_EXECUTABLE', 'dotnet'), str(assembly)],
                cwd=root, env=isolated_environment(root, {'Mcp__ApiKey': '1'}),
                stdin=subprocess.DEVNULL, stdout=subprocess.PIPE, stderr=subprocess.STDOUT,
                timeout=20, creationflags=subprocess.CREATE_NO_WINDOW if os.name == 'nt' else 0, check=False)
            assert weak.returncode != 0 and b'Mcp:ApiKey' in weak.stdout, 'Weak legacy MCP credentials must fail startup'
            # A worker key must be a bearer token the header parser hands back; others pass startup, then get 401.
            account = str(uuid.uuid4())
            for bad_key in ["k" * 32 + ",k", "k" * 32 + '"', "k" * 32 + "\u00e9"]:
                bad = subprocess.run([os.environ.get('DOTNET_EXECUTABLE', 'dotnet'), str(assembly)], cwd=root,
                    env=isolated_environment(root, {'TOOLGATEWAY_ACCOUNT_ID': account,
                        'TOOLGATEWAY_ACCOUNT_DIRECTORY': str(root / account), 'TOOLGATEWAY_ACCOUNT_KEY': bad_key}),
                    stdin=subprocess.DEVNULL, stdout=subprocess.PIPE, stderr=subprocess.STDOUT,
                    timeout=20, creationflags=subprocess.CREATE_NO_WINDOW if os.name == 'nt' else 0, check=False)
                assert bad.returncode != 0 and b'Invalid account worker configuration' in bad.stdout, \
                    'A worker key the bearer parser cannot hand back must fail startup'
            for label in ["ALICE", "BOB"]:
                # Bob's key also uses the other RFC 6750 bearer characters, which must authenticate as well.
                worker = Worker(root / str(uuid.uuid4()), assembly,
                                key=secrets.token_urlsafe(32) + "+/~.==" if label == "BOB" else None)
                workers.append(worker)
                assert worker.request("/api/account-context") == {
                    "accountId": worker.directory.name, "hostExecutionEnabled": False}
                assert worker.request('/health/live', scheme='bEaReR') == 'Healthy'
                for route in ['/health', '/health/ready', '/health/plugins']:
                    worker.request(route, expected=403)
                for category in ['Setup', 'Usage', 'Configuration', 'Troubleshooting', 'Api']:
                    assert isinstance(worker.request('/api/instructions/' + category), list)
                worker.request('/api/instructions/Unknown', expected=403)
                assert worker.request("/api/proxy/apis") == [], "Host connection seeds must not reach new accounts"
                worker.request("/api/settings", {"key": "private-note", "value": label, "category": "Personal"}, "POST")
                worker.request("/api/proxy/apis", {"name": "mine", "baseUrl": "https://example.test", "enabled": True}, "POST")
                assert worker.request("/api/proxy/apis")[0]["enabled"] is False
                worker.request("/api/settings", key="", expected=401)
                worker.request("/api/settings", key="inherited-key-must-not-work", expected=401)
                for route in ["/", "/_blazor/negotiate", "/api/local-apps", "/api/local-apps/scan",
                              "/api/tests/run", "/api/admin/update/opencli", "/proxy/mine/anything"]:
                    worker.request(route, {}, "POST", expected=403)
                listing = worker.request("/mcp", {"jsonrpc": "2.0", "id": 1, "method": "tools/list", "params": {}}, "POST")
                assert "gateway_status" in json.dumps(listing)
                status = worker.request("/mcp", {"jsonrpc": "2.0", "id": 2, "method": "tools/call",
                    "params": {"name": "gateway_plugins", "arguments": {}}}, "POST")
                if isinstance(status, str):
                    status = json.loads(next(line[6:] for line in status.splitlines() if line.startswith('data: ')))
                plugin_data = json.loads(status['result']['content'][0]['text'])
                assert plugin_data and all(not plugin['enabled'] and plugin['status'] in ('Unloaded', 'Disabled')
                                           for plugin in plugin_data), "Plugins must remain disabled and uninitialized"

            alice, bob = workers
            # A saved name must stay readable and deletable, so names the worker could not route back are refused.
            # The literal GET /api/settings/categories wins over {key} in any ASCII letter case, Kestrel answers
            # 414 to long request lines before the worker sees them, and the account portal forwards decoded
            # paths: its filter refuses spaces, and '?' or '#' would end the path early (office?A -> office).
            limit = 4096  # AccountMode.MaxEncodedIdentifierLength, in URL-encoded bytes
            longest = "\u00e9" * (limit // 6) + "k" * (limit % 6)  # each \u00e9 encodes to %C3%A9
            assert len(urllib.parse.quote(longest, safe="")) == limit
            for route, field, body, refused, accepted in [
                    ("/api/settings", "key", {"value": "50", "category": "Personal"},
                     ["categories", "Categories", "CATEGORIES"], ["categor\u0131es"]),
                    ("/api/proxy/apis", "name", {"baseUrl": "https://example.test"}, [], ["categories"])]:
                for name in ["Tax%", "QA (50%)", "a/b", "a\\b", ".", "..", "tab\tname", "office?A", "a#b", "a b",
                             "k" * (limit + 1), "\u00e9" * (limit // 6 + 1), *refused]:
                    error = alice.request(route, {field: name, **body}, "POST", expected=400)["error"]
                    assert all(row[field] != name for row in alice.request(route)), f"{route} stored {name[:40]!r}"
                    if len(urllib.parse.quote(name, safe="")) > limit:
                        assert f"at most {limit} bytes" in error, error
                    if name == "office?A":
                        assert all(part in error for part in ["'?'", "'#'", "a space", "a control character"]), error
                for name in ["Q&A-(50_percent)+tax", longest, *accepted]:
                    path = route + "/" + urllib.parse.quote(name, safe="")
                    alice.request(route, {field: name, **body}, "POST")
                    row = alice.request(path)
                    assert isinstance(row, dict) and row[field] == name, f"GET {path} did not return the saved {field}"
                    alice.request(path, method="DELETE")
                    alice.request(path, expected=404)
            # Connections are looked up ignoring case: a second spelling of a saved name is refused, the saved
            # spelling still updates, and a delete in any letter case removes the stored row, not just the cache.
            alice.request("/api/proxy/apis", {"name": "Work", "baseUrl": "https://example.test"}, "POST")
            error = alice.request("/api/proxy/apis", {"name": "work", "baseUrl": "https://example.test"}, "POST",
                                  expected=400)["error"]
            assert "letter case" in error, error
            alice.request("/api/proxy/apis", {"name": "Work", "baseUrl": "https://example.test/v2"}, "POST")
            assert [api["name"] for api in alice.request("/api/proxy/apis") if api["name"].lower() == "work"] == ["Work"]
            assert alice.request("/api/proxy/apis/work")["baseUrl"] == "https://example.test/v2"
            alice.request("/api/proxy/apis/work", method="DELETE")
            alice.request("/api/proxy/apis/Work", expected=404)
            with closing(sqlite3.connect(alice.directory / "toolgateway.sqlite")) as db:
                assert db.execute("SELECT COUNT(*) FROM ProxyApiSettings WHERE lower(Name) = 'work'").fetchone()[0] == 0
            alice.request("/api/settings", key=bob.key, expected=401)
            bob.request("/api/settings", key=alice.key, expected=401)

            def check(index):
                worker, expected = (alice, "ALICE") if index % 2 else (bob, "BOB")
                settings = worker.request("/api/settings")
                assert next(row["value"] for row in settings if row["key"] == "private-note") == expected

            with concurrent.futures.ThreadPoolExecutor(max_workers=4) as pool:
                list(pool.map(check, range(12)))
            for worker, expected in [(alice, "ALICE"), (bob, "BOB")]:
                with closing(sqlite3.connect(worker.directory / "toolgateway.sqlite")) as db:
                    assert db.execute("SELECT Value FROM AppSettings WHERE Key = ?", ("private-note",)).fetchone()[0] == expected
            alice.close()
            workers.remove(alice)
            # An imported single-user database can hold names the portal and worker cannot route back. The worker
            # refuses to start, counting those rows per rule without naming them, until they are renamed.
            database = alice.directory / "toolgateway.sqlite"
            unroutable = ["Tax%", "office?A", "Categories"]
            with closing(sqlite3.connect(database)) as db:
                db.executemany("INSERT INTO AppSettings (Key, Value, Category, LastModified) "
                               "VALUES (?, 'imported', 'Personal', '2026-01-01 00:00:00')", [(key,) for key in unroutable])
                db.executemany("INSERT INTO ProxyApiSettings (Name, BaseUrl, Enabled, TimeoutSeconds, DefaultHeadersJson, "
                               "TagsJson) VALUES (?, 'https://example.test', 1, 30, '{}', '[]')",
                               [("QA (50%)",), ("Team-Wiki",), ("team-wiki",)])
                db.commit()
            log = alice.directory / "test-host.log"
            start = log.stat().st_size
            try:
                unexpected = Worker(alice.directory, assembly)
            except AssertionError:
                unexpected = None
            if unexpected:
                unexpected.close()
                raise AssertionError("A database with unroutable names must fail startup")
            failure = log.read_bytes()[start:].decode("utf-8", "replace")
            for expected in ["2 setting keys cannot contain", "1 setting key must not be 'categories'",
                             "1 connection name cannot contain", "2 connection names must not differ only in letter case"]:
                assert expected in failure, failure
            assert not any(name in failure for name in [*unroutable, "QA (50%)", "Team-Wiki", "team-wiki"]), \
                "Startup errors must not show stored names"
            with closing(sqlite3.connect(database)) as db:
                db.executemany("DELETE FROM AppSettings WHERE Key = ?", [(key,) for key in unroutable])
                db.execute("UPDATE ProxyApiSettings SET Name = 'qa-50-percent' WHERE Name = 'QA (50%)'")
                db.execute("UPDATE ProxyApiSettings SET Name = 'team-wiki-2' WHERE Name = 'team-wiki'")
                db.commit()
            restarted = Worker(alice.directory, assembly)
            workers.append(restarted)
            assert next(row["value"] for row in restarted.request("/api/settings") if row["key"] == "private-note") == "ALICE"
            # The imported connection was stored enabled; account mode reports and keeps it disabled.
            assert restarted.request("/api/proxy/apis/qa-50-percent")["enabled"] is False
            assert all(api["enabled"] is False for api in restarted.request("/api/proxy/apis"))
            # Both formerly colliding connections are separate and readable after the restart.
            assert [restarted.request("/api/proxy/apis/" + name)["name"] for name in ["Team-Wiki", "team-wiki-2"]] == \
                ["Team-Wiki", "team-wiki-2"]
            with closing(sqlite3.connect(database)) as db:
                assert db.execute("SELECT COUNT(*) FROM ProxyApiSettings WHERE Enabled <> 0").fetchone()[0] == 0
            print("PASS: real account workers, authentication, independent databases and caches, inherited configuration rejection, host route denial, routable saved names, imported database checks, MCP, and persistence")
        finally:
            for worker in workers:
                worker.close()


if __name__ == "__main__":
    main()
