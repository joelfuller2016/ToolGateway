import contextlib
import hashlib
import http.client
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
import io
import json
import os
from pathlib import Path
import re
import subprocess
import tarfile
import tempfile
import threading
import unittest
from unittest import mock
import run_dell_agent
import stage_dell_agent
from stage_dell_agent import (CREDENTIAL_KEYS, STARTUP_SWITCHES, candidate_config, candidate_credentials, file_hashes,
                              publish_release, release_manifest, runtime_environment, snapshot)
from verify_remote_agent import extract_stream, main, uses_https, validate_base, verify

SOURCE = Path(__file__).resolve().parents[1] / "src"
TEMPLATE = SOURCE / "ToolGateway.Host/appsettings.json"


def switch_settings(config_class):
    """Return the Enabled and *AutoStart settings that a plugin config class in src/ declares."""
    for path in SOURCE.rglob("*.cs"):
        body = re.search(rf"^[^\n]*\bclass {config_class}\b.*?(?=^[^\s/][^\n]*\b(?:class|record|struct|interface|enum) \w|\Z)",
                         path.read_text(encoding="utf-8"), re.S | re.M)
        if body and "/Tests/" not in path.as_posix():
            return {name for name in re.findall(r"public bool (\w+) \{ get; set; \}", body[0])
                    if name == "Enabled" or name.endswith("AutoStart")}
    raise AssertionError(config_class + " is not declared in src/")


@contextlib.contextmanager
def fake_agent(state):
    """Serve the agent's /v1 routes on loopback; state shapes the completions it returns."""

    class Handler(BaseHTTPRequestHandler):
        def log_message(self, *_):
            pass

        def handle_request(self, post=False):
            state.setdefault("seen", []).append(self.command + " " + self.path)
            if self.headers.get("Authorization") != "Bearer tgk_fixture":
                self.send_response(401); self.end_headers(); return
            status, content_type, stream = 200, "application/json", False
            if post:
                request = json.loads(self.rfile.read(int(self.headers["Content-Length"])))
                state["requests"].append(request)
                state.setdefault("accept", []).append(self.headers.get("Accept"))
                stream = request["stream"]
                if stream and state.get("truncate"):
                    # Announce a 256-byte chunk, send part of it, and let the server close the connection.
                    self.send_response(200); self.send_header("Transfer-Encoding", "chunked"); self.end_headers()
                    self.wfile.write(b"100\r\ndata: "); return
                model, finish = state.get("model", request["model"]), state.get("finish", "stop")
                trace = state.get("trace") or {"inference_calls": 2, "calls": [{"name": "gateway__gateway_status", "is_error": False}] if state["tool"] else []}
                if stream:
                    content_type = state.get("sse_type", "text/event-stream")
                    chunks = [{"id": "chatcmpl-fixture", "model": model,
                               "choices": [{"index": 0, "delta": {"role": "assistant", "content": "Ready"}, "finish_reason": None}]},
                              {"id": "chatcmpl-fixture", "model": model,
                               "choices": [{"index": 0, "delta": {}, "finish_reason": finish}], "tool_trace": trace}]
                    body = "".join("data: " + json.dumps(chunk) + "\n\n" for chunk in chunks) + "data: [DONE]\n\n"
                else:
                    content_type = state.get("json_type", "application/json")
                    choice = {"index": 0, "message": {"role": "assistant", "content": "Ready"}, "finish_reason": finish}
                    result = {"model": model, "choices": state.get("json_choices", lambda choice: [choice])(choice), "tool_trace": trace}
                    if state.get("json_error"):
                        result["error"] = {"message": "Upstream inference failed.", "type": "upstream_error"}
                    body = json.dumps(result)
            else:
                content_type = state.get("models_type", "application/json")
                listing = {"object": "list", "data": [{"id": "dell-gpt-oss"}, {"id": "dell-qwen"}]}
                if state.get("models_error"):
                    listing["error"] = {"message": "The tool agent is not available.", "type": "service_unavailable"}
                body = json.dumps(listing)
            data = body.encode()
            self.send_response(status); self.send_header("Content-Type", content_type)
            # Streams end when the connection closes, unless a test announces more bytes than it sends.
            if not stream or state.get("short"):
                self.send_header("Content-Length", str(10_000 if stream else len(data)))
            self.end_headers()
            self.wfile.write(data)

        def do_GET(self):
            self.handle_request()

        def do_POST(self):
            self.handle_request(True)

    server = ThreadingHTTPServer(("127.0.0.1", 0), Handler)
    thread = threading.Thread(target=server.serve_forever, daemon=True); thread.start()
    try:
        yield f"http://127.0.0.1:{server.server_port}/v1"
    finally:
        server.shutdown(); server.server_close(); thread.join(timeout=5)


def agent_checks(report):
    return {check["check"]: check["passed"] for check in report["checks"] if check["check"].startswith("agent_")}


def write_json(path, value):
    path.write_text(json.dumps(value), encoding="utf-8")


@contextlib.contextmanager
def staged_release():
    """Write release/ and runtime/ the way stage_dell_agent.py does, with stand-in assemblies that cannot run."""
    with tempfile.TemporaryDirectory() as folder:
        root, runtime = Path(folder) / "release", Path(folder) / "runtime"
        root.mkdir()
        runtime.mkdir()
        config = candidate_config(json.loads(TEMPLATE.read_text(encoding="utf-8-sig")), runtime, "tgk_fixture")
        for name in ["ToolGateway.Host.dll", "Dependency.dll"]:
            (root / name).write_bytes(name.encode())
        write_json(root / "appsettings.json", config)
        write_json(root / "release.json", release_manifest(root, "0" * 40, config))
        write_json(runtime / "credentials.json", candidate_credentials("router-fixture", "mcp-fixture"))
        yield root, config


def stage(base):
    """Run staging with git, the snapshot, dotnet and icacls replaced; return the output, dotnet calls and snapshots."""
    (base / "router.txt").write_text("router-fixture-token", encoding="utf-8")
    write_json(base / "gateway.json", {"gateway_token": "gateway-fixture-token"})
    output, calls, snapshots = base / "candidate", [], []

    def fake_snapshot(repo, revision, folder):
        snapshots.append(folder)
        (folder / "src/ToolGateway.Host").mkdir(parents=True)
        write_json(folder / "src/ToolGateway.Host/appsettings.json",
                   {**json.loads(TEMPLATE.read_text(encoding="utf-8-sig")), "SnapshotMarker": revision})

    def run(command, **kwargs):
        if command[0] == "dotnet":
            calls.append((command[1], kwargs["cwd"]))
            if command[1] == "publish":
                (Path(command[command.index("-o") + 1]) / "ToolGateway.Host.dll").write_bytes(b"host")

    argv = ["stage_dell_agent.py", "--revision", "0" * 40, "--output", str(output),
            "--router-token-file", str(base / "router.txt"), "--gateway-secrets-file", str(base / "gateway.json")]
    with (mock.patch("sys.argv", argv), mock.patch("subprocess.check_output", lambda command, **_: "0" * 40 if "rev-parse" in command else ""),
          mock.patch("stage_dell_agent.snapshot", fake_snapshot), mock.patch("subprocess.run", run),
          contextlib.redirect_stdout(io.StringIO())):
        stage_dell_agent.main()
    return output, calls, snapshots


def launch(root, *options):
    """Run the launcher on root's candidate folder with the process start replaced; return its exit value and starts."""
    started = []

    class Process:
        def __init__(self, command, **options):
            started.append({"command": command, **options})

        def wait(self, timeout=None):
            return 0

        def poll(self):
            return 0

    with (mock.patch("sys.argv", ["run_dell_agent.py", str(root.parent), *options]), mock.patch("subprocess.Popen", Process),
          contextlib.redirect_stdout(io.StringIO())):
        try:
            run_dell_agent.main()
            code = None
        except SystemExit as exited:
            code = exited.code
    return code, started


class CandidateTests(unittest.TestCase):
    def test_profile_has_one_agent_and_private_dependencies(self):
        template = json.loads(TEMPLATE.read_text(encoding="utf-8-sig"))
        config = candidate_config(template, Path("runtime"), "tgk_fixture")
        self.assertEqual(["ToolAgent"], [name for name, value in config["Plugins"].items() if value["Enabled"]])
        # The staged settings are hashed with the release, so they must not carry any credential.
        self.assertEqual({}, config["Mcp"])
        self.assertNotIn("Headers", config["Plugins"]["ToolAgent"]["McpServers"][0])
        self.assertNotIn("InferenceApiKey", config["Plugins"]["ToolAgent"]["Agent"])
        credentials = candidate_credentials("router-fixture", "mcp-fixture")
        self.assertEqual(list(CREDENTIAL_KEYS), list(credentials))
        self.assertEqual(["router-fixture", "Bearer mcp-fixture"], [credentials[key] for key in CREDENTIAL_KEYS[1:]])
        self.assertFalse(config["Auth"]["TrustLoopbackForInternal"])
        self.assertEqual(["chat"], config["Auth"]["ApiKeys"][0]["Scopes"])
        self.assertEqual(hashlib.sha256(b"tgk_fixture").hexdigest(), config["Auth"]["ApiKeys"][0]["KeyHash"])
        agent = config["Plugins"]["ToolAgent"]["Agent"]
        self.assertEqual("http://127.0.0.1:3000/v1", agent["InferenceBaseUrl"])
        self.assertIsNone(agent["EmbeddingBaseUrl"])
        # Each section holds Enabled plus only the start switch its plugin has, all off except ToolAgent itself.
        for name, plugin in config["Plugins"].items():
            with self.subTest(name):
                switches = {key: value for key, value in plugin.items() if key == "Enabled" or key.endswith("AutoStart")}
                self.assertEqual({"Enabled": name == "ToolAgent", **dict.fromkeys(STARTUP_SWITCHES.get(name, ()), False)}, switches)

    def test_publish_restores_before_creating_the_candidate(self):
        with tempfile.TemporaryDirectory() as folder:
            target, steps = Path(folder) / "candidate", []
            with mock.patch("subprocess.run", lambda command, **_: steps.append((command[:2], target.exists()))):
                publish_release(Path(folder), target)
            self.assertEqual([(["dotnet", "restore"], False), (["dotnet", "publish"], True)],
                             [step for step in steps if step[0][0] == "dotnet"])

    def test_failed_restore_leaves_no_candidate_directory(self):
        def fail(command, **_):
            raise subprocess.CalledProcessError(1, command)

        with tempfile.TemporaryDirectory() as folder, mock.patch("subprocess.run", fail):
            with self.assertRaises(subprocess.CalledProcessError):
                publish_release(Path(folder), Path(folder) / "candidate")
            self.assertFalse((Path(folder) / "candidate").exists())

    def test_snapshot_extracts_the_archived_revision(self):
        archive = io.BytesIO()
        with tarfile.open(fileobj=archive, mode="w") as tar:
            entry = tarfile.TarInfo("src/ToolGateway.Host/appsettings.json")
            entry.size = 2
            tar.addfile(entry, io.BytesIO(b"{}"))
        commands = []

        def git_archive(returncode):
            class Archive:
                def __init__(self, command, **kwargs):
                    commands.append((command, kwargs["cwd"]))
                    self.args, self.returncode, self.stdout = command, returncode, io.BytesIO(archive.getvalue())

                def __enter__(self):
                    return self

                def __exit__(self, *_):
                    pass
            return Archive

        with tempfile.TemporaryDirectory() as folder, mock.patch("subprocess.Popen", git_archive(0)):
            snapshot(Path("repo"), "0" * 40, Path(folder))
            self.assertEqual(["src/ToolGateway.Host/appsettings.json"],
                             [path.relative_to(folder).as_posix() for path in Path(folder).rglob("*") if path.is_file()])
        self.assertEqual([(["git", "archive", "--format=tar", "0" * 40], Path("repo"))], commands)
        with (tempfile.TemporaryDirectory() as folder, mock.patch("subprocess.Popen", git_archive(128)),
              self.assertRaises(subprocess.CalledProcessError)):
            snapshot(Path("repo"), "0" * 40, Path(folder))

    def test_staging_builds_and_reads_its_template_from_the_snapshot(self):
        with tempfile.TemporaryDirectory() as folder:
            output, calls, snapshots = stage(Path(folder))
            config = json.loads((output / "release" / "appsettings.json").read_text(encoding="utf-8"))
        self.assertEqual("0" * 40, config["SnapshotMarker"])
        self.assertEqual([("restore", snapshots[0]), ("publish", snapshots[0])], calls)
        self.assertFalse(snapshots[0].exists())

    def test_staging_keeps_credentials_and_the_client_key_out_of_the_release(self):
        with tempfile.TemporaryDirectory() as folder:
            output, _, _ = stage(Path(folder))
            release, runtime = output / "release", output / "runtime"
            published = "".join(path.read_text(encoding="utf-8", errors="replace") for path in release.rglob("*") if path.is_file())
            credentials = json.loads((runtime / "credentials.json").read_text(encoding="utf-8"))
            client_key = (runtime / "client-key.txt").read_text(encoding="utf-8")
            manifest = json.loads((release / "release.json").read_text(encoding="utf-8"))
            self.assertEqual(file_hashes(release), manifest["files_sha256"])
        self.assertEqual(sorted(CREDENTIAL_KEYS), sorted(credentials))
        self.assertEqual(["router-fixture-token", "Bearer gateway-fixture-token"], [credentials[key] for key in CREDENTIAL_KEYS[1:]])
        for secret in [*credentials.values(), "router-fixture-token", "gateway-fixture-token", client_key]:
            self.assertNotIn(secret, published)
        self.assertIn(hashlib.sha256(client_key.encode()).hexdigest(), published)

    def test_staging_counts_untracked_files_as_changes(self):
        commands = []

        def git(command, **_):
            commands.append(command)
            return "0" * 40 if "rev-parse" in command else "?? src/ToolGateway.Host/Untracked.cs\n"

        argv = ["stage_dell_agent.py", "--revision", "0" * 40, "--output", "unused", "--router-token-file", "unused",
                "--gateway-secrets-file", "unused"]
        with (mock.patch("sys.argv", argv), mock.patch("subprocess.check_output", git),
              contextlib.redirect_stderr(io.StringIO()), self.assertRaises(SystemExit)):
            stage_dell_agent.main()
        self.assertIn(["git", "status", "--porcelain", "--untracked-files=all"], commands)

    def test_runtime_environment_drops_overrides_in_every_key_form(self):
        blocked = ["Plugins:OpenCli:DaemonAutoStart", "Auth:ApiKeys:1:Scopes:0", "Plugins__JobSpy__DaemonAutoStart",
                   "DOTNET_URLS", "DOTNET_Kestrel__Endpoints__Public__Url", "DOTNET_Mcp:ApiKey", "DOTNET_ENVIRONMENT",
                   "ASPNETCORE_HTTP_PORTS", "HTTPS_PORTS", "Proxy"]
        kept = ["TG_FIXTURE_SETTING", "DOTNET_TG_FIXTURE_RUNTIME", "PLUGINSFIXTURE"]
        with mock.patch.dict(os.environ, {name: "fixture" for name in blocked + kept}):
            env = runtime_environment()
        names = {name.upper() for name in env}
        self.assertFalse(names & {name.upper() for name in blocked})
        self.assertTrue({name.upper() for name in kept} <= names)
        self.assertEqual("Production", env["ASPNETCORE_ENVIRONMENT"])

    def test_launcher_keeps_the_candidate_database_in_runtime(self):
        # The host keeps its database at Database:Path, else in the Heystack hub's HEYSTACK_DATA_DIR, and only then in
        # its content root, runtime/; an inherited value in any form .NET reads must not reach the candidate.
        dropped = ["Database__Path", "database:path", "DOTNET_Database__Path", "ASPNETCORE_Database:Path", "Database",
                   "HEYSTACK_DATA_DIR", "heystack_data_dir"]
        kept = ["DATABASE_URL", "DatabaseBackup__Path", "HEYSTACK_DATA_DIRECTORY"]
        with (mock.patch.dict(os.environ, {name: r"D:\production\toolgateway.db" for name in dropped + kept}),
              staged_release() as (root, config)):
            code, started = launch(root)
        names = {name.upper() for name in started[0]["env"]}
        self.assertEqual(0, code)
        self.assertEqual(root.parent / "runtime", started[0]["cwd"])
        self.assertFalse(names & {name.upper() for name in dropped})
        self.assertTrue({name.upper() for name in kept} <= names)

    def test_staging_drops_a_template_database_path(self):
        # A Database:Path in the template, in any key form JSON configuration reads, would point the candidate there.
        template = json.loads(TEMPLATE.read_text(encoding="utf-8-sig"))
        outside = "D:/production/toolgateway.db"
        forms = {"Database section": {"Database": {"Path": outside}}, "colon-form key": {"Database:Path": outside},
                 "lower-case section": {"database": {"path": outside}}, "upper-case colon key": {"DATABASE:PATH": outside}}
        for label, setting in forms.items():
            with self.subTest(label):
                config = candidate_config({**template, **setting}, Path("runtime"), "tgk_fixture")
                self.assertEqual([], [key for key in run_dell_agent.configuration_keys(config) if key.split(":")[0] == "database"])
                self.assertNotIn(outside, json.dumps(config))

    def test_launcher_refuses_a_staged_database_setting_and_pins_the_runtime_database(self):
        outside = "D:/production/toolgateway.db"
        changes = {"Database section": lambda config: config.update(Database={"Path": outside}),
                   "colon-form key": lambda config: config.update({"Database:Path": outside}),
                   "lower-case key": lambda config: config.update({"database:path": outside})}
        for label, change in changes.items():
            with self.subTest(label), staged_release() as (root, config):
                # The manifest is rewritten too, so only the Database check can catch these.
                change(config)
                write_json(root / "appsettings.json", config)
                write_json(root / "release.json", release_manifest(root, "0" * 40, config))
                self.assert_refused(root)
        with staged_release() as (root, config):
            code, started = launch(root)
        self.assertEqual(0, code)
        self.assertIn(f"--Database:Path={root.parent / 'runtime' / 'toolgateway.db'}", started[0]["command"])

    def assert_refused(self, root):
        for options in [("--check",), ()]:
            code, started = launch(root, *options)
            self.assertIsInstance(code, str)
            self.assertEqual([], started)

    def test_launcher_starts_a_verified_release_on_its_loopback_listener(self):
        with staged_release() as (root, config):
            runtime = root.parent / "runtime"
            self.assertEqual((None, []), launch(root, "--check"))
            # A relaunch finds the previous run's log, database and settings copy in runtime/, and no client key
            # file, which the operator deletes once the key is delivered.
            (runtime / "candidate.log").write_text("earlier run", encoding="utf-8")
            (runtime / "toolgateway.db").write_bytes(b"candidate database")
            (runtime / "appsettings.json").write_text('{"Plugins": {"OpenCli": {"Enabled": true}}}', encoding="utf-8")
            code, started = launch(root)
            settings = (runtime / "appsettings.json").read_bytes()
            staged = (root / "appsettings.json").read_bytes()
        self.assertEqual(0, code)
        command = started[0]["command"]
        self.assertEqual(config["Urls"], command[command.index("--urls") + 1])
        self.assertEqual([str(root / "ToolGateway.Host.dll"), str(runtime), str(root / "wwwroot")],
                         [command[1], command[command.index("--contentRoot") + 1], command[command.index("--webroot") + 1]])
        self.assertEqual((runtime, staged), (started[0]["cwd"], settings))
        self.assertEqual("router-fixture", started[0]["env"]["Plugins__ToolAgent__Agent__InferenceApiKey"])
        self.assertFalse(any("router-fixture" in argument or "mcp-fixture" in argument for argument in command))

    def test_launcher_takes_the_listener_from_the_hashed_settings(self):
        for listener in ["http://127.0.0.1:3000", "http://127.0.0.1:0", "http://127.0.0.1:99999", "http://127.0.0.1:5236"]:
            with self.subTest(listener), staged_release() as (root, config):
                manifest = json.loads((root / "release.json").read_text(encoding="utf-8"))
                write_json(root / "release.json", {**manifest, "listener": listener})
                self.assert_refused(root)

    def test_launcher_refuses_a_runtime_folder_that_is_not_as_staged(self):
        def credentials(change):
            def apply(runtime):
                values = candidate_credentials("router-fixture", "mcp-fixture")
                change(values)
                write_json(runtime / "credentials.json", values)
            return apply

        changes = {"credentials removed": lambda runtime: (runtime / "credentials.json").unlink(),
                   "credential emptied": credentials(lambda values: values.update({"Mcp:ApiKey": ""})),
                   "setting added": credentials(lambda values: values.update({"Kestrel:Endpoints:Public:Url": "http://0.0.0.0:5235"})),
                   "environment file added": lambda runtime: write_json(runtime / "appsettings.Production.json", {})}
        for label, change in changes.items():
            with self.subTest(label), staged_release() as (root, config):
                change(root.parent / "runtime")
                self.assert_refused(root)

    def test_launcher_pins_the_isolation_settings_on_the_command_line(self):
        with staged_release() as (root, config):
            code, started = launch(root)
        command = set(started[0]["command"])
        plugins = {argument for argument in command if argument.startswith("--Plugins:")}
        expected = {f"--Plugins:{name}:Enabled={str(name == 'ToolAgent').lower()}" for name in config["Plugins"]}
        expected |= {"--Plugins:OpenCli:DaemonAutoStart=false", "--Plugins:FlareSolverr:AutoStart=false",
                     "--Plugins:JobSpy:DaemonAutoStart=false", "--Plugins:JobOps:ContainerAutoStart=false",
                     "--Plugins:RxResume:ContainerAutoStart=false"}
        self.assertEqual(0, code)
        # Exactly Enabled and each plugin's own switches: ToolAgent fails on settings it does not have.
        self.assertEqual(expected, plugins)
        self.assertTrue({"--Auth:Enabled=true", "--Auth:TrustLoopbackForInternal=false", "--Auth:ApiKeys:0:Name=dell-agent-client",
                         "--Auth:ApiKeys:0:Enabled=true", "--Auth:ApiKeys:0:KeyHash=" + config["Auth"]["ApiKeys"][0]["KeyHash"],
                         "--Auth:ApiKeys:0:Scopes:0=chat", "--Auth:Jwt:Authority="} <= command)
        self.assertNotIn("--Auth:ApiKeys:0:Scopes:1", " ".join(started[0]["command"]))

    def test_startup_switches_match_the_registered_plugin_settings(self):
        program = (SOURCE / "ToolGateway.Host/Program.cs").read_text(encoding="utf-8")
        registered = {name: config_class for config_class, name in re.findall(
            r'Configure<(\w+)>\(\s*builder\.Configuration\.GetSection\("Plugins:(\w+)"\)\)', program)}
        registered |= {name: "ToolAgentConfig" for name in re.findall(
            r'AddToolAgentConfig\(\s*builder\.Configuration\.GetSection\("Plugins:(\w+)"\)\)', program)}
        config = candidate_config(json.loads(TEMPLATE.read_text(encoding="utf-8-sig")), Path("runtime"), "tgk_fixture")
        # Every registered plugin is staged, so the launcher pins each one.
        self.assertEqual(sorted(registered), sorted(config["Plugins"]))
        self.assertIn("ToolAgent", registered)
        for name, config_class in registered.items():
            with self.subTest(name):
                self.assertEqual({"Enabled", *STARTUP_SWITCHES.get(name, ())}, switch_settings(config_class))

    def test_launcher_refuses_a_release_whose_files_differ_from_the_manifest(self):
        def rewrite(change):
            def apply(root, config):
                change(config)
                write_json(root / "appsettings.json", config)
            return apply

        changes = {"plugin re-enabled": rewrite(lambda config: config["Plugins"]["OpenCli"].update(Enabled=True, DaemonAutoStart=True)),
                   "model mapping changed": rewrite(lambda config: config["Plugins"]["ToolAgent"]["Agent"]["Models"][1].update(InferenceModel="gpt-oss:20b")),
                   "auth profile widened": rewrite(lambda config: config["Auth"]["ApiKeys"][0]["Scopes"].append("admin")),
                   "configuration removed": lambda root, config: (root / "appsettings.json").unlink(),
                   "environment file added": lambda root, config: write_json(root / "appsettings.Production.json", {}),
                   "unlisted assembly": lambda root, config: (root / "ToolGateway.Plugins.Unlisted.dll").write_bytes(b"unlisted"),
                   "host assembly changed": lambda root, config: (root / "ToolGateway.Host.dll").write_bytes(b"changed host")}
        for label, change in changes.items():
            with self.subTest(label), staged_release() as (root, config):
                change(root, config)
                self.assert_refused(root)

    def test_launcher_refuses_a_staged_release_that_could_leave_loopback(self):
        public = "http://0.0.0.0:5235"
        changes = {"public listener": lambda root, config: config.update(Urls=public),
                   "live service port": lambda root, config: config.update(Urls="http://127.0.0.1:3000"),
                   "port out of range": lambda root, config: config.update(Urls="http://127.0.0.1:99999"),
                   "colon-form Kestrel key": lambda root, config: config.update({"Kestrel:Endpoints:Public:Url": public}),
                   "Kestrel section": lambda root, config: config.update(Kestrel={"Endpoints": {"Public": {"Url": public}}}),
                   "listed environment file": lambda root, config: write_json(root / "appsettings.Production.json", {}),
                   "host assembly not staged": lambda root, config: (root / "ToolGateway.Host.dll").unlink()}
        for label, change in changes.items():
            with self.subTest(label), staged_release() as (root, config):
                # The manifest is rewritten too, so only the remaining semantic checks can catch these.
                change(root, config)
                write_json(root / "appsettings.json", config)
                write_json(root / "release.json", release_manifest(root, "0" * 40, config))
                self.assert_refused(root)

    def test_client_rejects_insecure_remote_or_credential_urls(self):
        for value in ["http://192.0.2.1/v1", "https://user:secret@example.com/v1", "https://example.com/v1?token=secret", "https://example.com/"]:
            with self.subTest(value=value), self.assertRaises(ValueError):
                validate_base(value)

    def test_report_takes_https_from_the_parsed_scheme(self):
        self.assertTrue(uses_https(validate_base("HTTPS://example.com/v1")))
        self.assertFalse(uses_https(validate_base("http://127.0.0.1:5235/v1")))

    def test_stream_requires_done_and_rejects_error(self):
        for body in ['data: {"choices":[]}\n\n', 'data: {"error":{"type":"request_timeout"}}\n\ndata: [DONE]\n\n']:
            with self.assertRaises(ValueError):
                extract_stream(body)

    def test_stream_requires_complete_events_and_one_terminal_done(self):
        chunk = 'data: {"id":"chatcmpl-1","choices":[{"index":0,"delta":{"content":"Ready"}}]}\n\n'
        for body in ["data: [DONE]\n\n" + chunk, chunk.rstrip("\n") + "\ndata: [DONE]\n\n", chunk + "data: [DONE]\n",
                     chunk + "data: [DONE]", chunk + "data: [DONE]\n\n" + chunk, chunk + "data: [DONE]\n\n" * 2,
                     "event: error\n" + chunk + "data: [DONE]\n\n"]:
            with self.subTest(body=body), self.assertRaises(ValueError):
                extract_stream(body)
        body = ": keep-alive\n\n" + chunk.replace("\n", "\r\n") + ": keep-alive\n\ndata: [DONE]\n\n: keep-alive\n\n"
        self.assertEqual("Ready", extract_stream(body)["choices"][0]["message"]["content"])

    def test_stream_keeps_one_choice_per_chunk_and_one_completion(self):
        content = {"id": "chatcmpl-1", "choices": [{"index": 0, "delta": {"content": "Ready"}, "finish_reason": None}]}
        finish = {"id": "chatcmpl-1", "choices": [{"index": 0, "delta": {}, "finish_reason": "stop"}]}
        stream = lambda *chunks: "".join("data: " + json.dumps(chunk) + "\n\n" for chunk in chunks) + "data: [DONE]\n\n"
        choice = extract_stream(stream(content, finish))["choices"][0]
        self.assertEqual(("Ready", "stop"), (choice["message"]["content"], choice["finish_reason"]))
        for chunks in [(content, {**finish, "choices": [{"index": 1, "delta": {}, "finish_reason": "stop"}]}),
                       (content, {**finish, "id": "chatcmpl-2"}), ({**content, "id": None}, {**finish, "id": None}),
                       (content, finish, {"id": "chatcmpl-1", "choices": []}), (content, {"id": "chatcmpl-1"}),
                       ({"id": "chatcmpl-1", "choices": content["choices"] + finish["choices"]},)]:
            with self.subTest(chunks=chunks), self.assertRaises(ValueError):
                extract_stream(stream(*chunks))

    def test_stream_rejects_malformed_deltas(self):
        content = {"id": "chatcmpl-1", "choices": [{"index": 0, "delta": {"content": "Ready"}, "finish_reason": None}]}
        stream = lambda final: ("".join("data: " + json.dumps(chunk) + "\n\n" for chunk in [content, {"id": "chatcmpl-1", "choices": [final]}])
                                + "data: [DONE]\n\n")
        for final in [{"index": 0, "finish_reason": "stop"}, {"index": 0, "delta": None, "finish_reason": "stop"},
                      *({"index": 0, "delta": {"content": value}, "finish_reason": "stop"} for value in [False, 0, []])]:
            with self.subTest(final=final), self.assertRaises(ValueError):
                extract_stream(stream(final))
        for delta in [{}, {"content": None}, {"role": "assistant", "content": ""}]:
            with self.subTest(delta=delta):
                result = extract_stream(stream({"index": 0, "delta": delta, "finish_reason": "stop"}))
                self.assertEqual("Ready", result["choices"][0]["message"]["content"])

    def test_http_verifier_requires_executed_tool_and_final_answer(self):
        state = {"tool": True, "requests": []}
        with fake_agent(state) as base:
            report = verify(base, "tgk_fixture", "dell-gpt-oss", 10, True)
            self.assertTrue(report["passed"])
            self.assertTrue(all("tools" not in request for request in state["requests"]))
            self.assertNotIn("tgk_fixture", json.dumps(report))
            state["tool"] = False
            self.assertFalse(verify(base, "tgk_fixture", "dell-gpt-oss", 10, True)["passed"])

    def test_http_verifier_requires_the_requested_model(self):
        with fake_agent({"tool": True, "requests": []}) as base:
            self.assertTrue(verify(base, "tgk_fixture", "dell-qwen", 10, True)["passed"])
        with fake_agent({"tool": True, "requests": [], "model": "dell-gpt-oss"}) as base:
            report = verify(base, "tgk_fixture", "dell-qwen", 10, True)
        self.assertEqual({"agent_json": False, "agent_sse": False}, agent_checks(report))
        mixed = ('data: {"id":"chatcmpl-1","model":"dell-qwen","choices":[]}\n\n'
                 'data: {"id":"chatcmpl-1","model":"dell-gpt-oss","choices":[]}\n\ndata: [DONE]\n\n')
        with self.assertRaises(ValueError):
            extract_stream(mixed)

    def test_http_verifier_requires_a_stop_finish_reason(self):
        with fake_agent({"tool": True, "requests": [], "finish": "length"}) as base:
            report = verify(base, "tgk_fixture", "dell-gpt-oss", 10, True)
        self.assertEqual({"agent_json": False, "agent_sse": False}, agent_checks(report))
        early = ('data: {"id":"chatcmpl-1","choices":[{"index":0,"delta":{"content":"Ready"},"finish_reason":"stop"}]}\n\n'
                 'data: {"id":"chatcmpl-1","choices":[{"index":0,"delta":{"content":" more"},"finish_reason":null}]}\n\n'
                 'data: [DONE]\n\n')
        with self.assertRaises(ValueError):
            extract_stream(early)

    def test_http_verifier_rejects_malformed_trace_fields_and_keeps_them_out_of_reports(self):
        status, state = {"name": "gateway__gateway_status", "is_error": False}, {"tool": True, "requests": []}
        with fake_agent(state) as base:
            for trace in [{"inference_calls": 2.25, "calls": [status]},
                          {"inference_calls": 2, "calls": [status, {"name": {"arguments": "fixture-arguments"}, "is_error": False}]},
                          {"inference_calls": 2, "calls": [status, {"name": "fixture arguments", "is_error": False}]},
                          {"inference_calls": 2, "calls": [status, {"name": "gateway__gateway_plugins", "is_error": "false"}]}]:
                state["trace"] = trace
                with self.subTest(trace=trace):
                    report = verify(base, "tgk_fixture", "dell-gpt-oss", 10, True)
                    self.assertEqual({"agent_json": False, "agent_sse": False}, agent_checks(report))
                    self.assertNotIn("fixture", json.dumps(report))
            state["trace"] = {"inference_calls": 2, "calls": [{"name": "functions.gateway_status", "is_error": True}, status]}
            report = verify(base, "tgk_fixture", "dell-gpt-oss", 10, True)
        self.assertTrue(report["passed"])
        self.assertEqual([["gateway__gateway_status"]] * 2,
                         [check["executed_tools"] for check in report["checks"] if check["check"].startswith("agent_")])

    def test_http_verifier_requests_and_requires_the_sse_media_type(self):
        state = {"tool": True, "requests": [], "sse_type": "application/json"}
        with fake_agent(state) as base:
            self.assertEqual({"agent_json": True, "agent_sse": False}, agent_checks(verify(base, "tgk_fixture", "dell-gpt-oss", 10, True)))
            state["sse_type"] = "Text/Event-Stream; charset=utf-8"
            self.assertTrue(verify(base, "tgk_fixture", "dell-gpt-oss", 10, True)["passed"])
        self.assertEqual(["application/json", "text/event-stream"] * 2, state["accept"])

    def test_http_verifier_requires_json_media_types_for_models_and_json_completions(self):
        state = {"tool": True, "requests": [], "json_type": "text/html"}
        with fake_agent(state) as base:
            self.assertEqual({"agent_json": False, "agent_sse": True}, agent_checks(verify(base, "tgk_fixture", "dell-gpt-oss", 10, True)))
            state["json_type"] = "Application/JSON; charset=utf-8"
            self.assertTrue(verify(base, "tgk_fixture", "dell-gpt-oss", 10, True)["passed"])
            state["models_type"] = "text/html"
            report = verify(base, "tgk_fixture", "dell-gpt-oss", 10, True)
        self.assertEqual([False], [check["passed"] for check in report["checks"] if check["check"] == "authenticated_model"])
        self.assertEqual({}, agent_checks(report))

    def test_http_verifier_requires_exactly_one_json_choice_at_index_0(self):
        truncated = {"index": 1, "message": {"content": "Re"}, "finish_reason": "length"}
        state = {"tool": True, "requests": []}
        with fake_agent(state) as base:
            for label, choices in {"second, truncated choice": lambda choice: [choice, truncated],
                                   "lone choice at index 2": lambda choice: [{**choice, "index": 2}],
                                   "no choice": lambda choice: []}.items():
                state["json_choices"] = choices
                with self.subTest(label):
                    self.assertEqual({"agent_json": False, "agent_sse": True},
                                     agent_checks(verify(base, "tgk_fixture", "dell-gpt-oss", 10, True)))

    def test_http_verifier_rejects_a_model_list_that_reports_an_error(self):
        state = {"tool": True, "requests": [], "models_error": True}
        with fake_agent(state) as base:
            report = verify(base, "tgk_fixture", "dell-gpt-oss", 10, True)
        self.assertEqual([False], [check["passed"] for check in report["checks"] if check["check"] == "authenticated_model"])
        self.assertEqual([], state["requests"])

    def test_http_verifier_rejects_a_json_completion_that_reports_an_error(self):
        with fake_agent({"tool": True, "requests": [], "json_error": True}) as base:
            self.assertEqual({"agent_json": False, "agent_sse": True}, agent_checks(verify(base, "tgk_fixture", "dell-gpt-oss", 10, True)))

    def test_http_verifier_rejects_a_body_shorter_than_its_content_length(self):
        with fake_agent({"tool": True, "requests": [], "short": True}) as base, self.assertRaises(http.client.IncompleteRead):
            verify(base, "tgk_fixture", "dell-gpt-oss", 10, True)

    def test_cli_reports_an_interrupted_chunked_response(self):
        with tempfile.TemporaryDirectory() as folder, fake_agent({"tool": True, "requests": [], "truncate": True}) as base:
            path = Path(folder) / "report.json"
            argv = ["verify_remote_agent.py", "--base-url", base, "--token-env", "TG_FIXTURE_TOKEN", "--timeout", "10",
                    "--generate", "--report", str(path)]
            with (mock.patch("sys.argv", argv), mock.patch.dict(os.environ, {"TG_FIXTURE_TOKEN": "tgk_fixture"}),
                  contextlib.redirect_stdout(io.StringIO()) as output, self.assertRaises(SystemExit) as exited):
                main()
            self.assertEqual(1, exited.exception.code)
            self.assertEqual({"passed": False, "error": "IncompleteRead"}, json.loads(path.read_text(encoding="utf-8")))
            self.assertEqual({"passed": False, "error": "IncompleteRead"}, json.loads(output.getvalue()))

    def test_cli_refuses_an_unusable_report_path_before_any_request(self):
        state = {"tool": True, "requests": []}
        with tempfile.TemporaryDirectory() as folder, fake_agent(state) as base:
            existing = Path(folder) / "report.json"
            existing.write_text("kept", encoding="utf-8")
            for path in [existing, Path(folder) / "missing" / "report.json"]:
                with self.subTest(path=path.parent.name + "/" + path.name):
                    argv = ["verify_remote_agent.py", "--base-url", base, "--token-env", "TG_FIXTURE_TOKEN", "--timeout", "10",
                            "--generate", "--report", str(path)]
                    with (mock.patch("sys.argv", argv), mock.patch.dict(os.environ, {"TG_FIXTURE_TOKEN": "tgk_fixture"}),
                          contextlib.redirect_stdout(io.StringIO()) as output, self.assertRaises(SystemExit) as exited):
                        main()
                    self.assertIn("nothing was verified", exited.exception.code)
                    self.assertEqual("", output.getvalue())
            self.assertEqual("kept", existing.read_text(encoding="utf-8"))
        self.assertNotIn("seen", state)

    def test_cli_prints_the_result_when_writing_the_report_fails(self):
        with tempfile.TemporaryDirectory() as folder, fake_agent({"tool": True, "requests": []}) as base:
            argv = ["verify_remote_agent.py", "--base-url", base, "--token-env", "TG_FIXTURE_TOKEN", "--timeout", "10",
                    "--generate", "--report", str(Path(folder) / "report.json")]
            with (mock.patch("sys.argv", argv), mock.patch.dict(os.environ, {"TG_FIXTURE_TOKEN": "tgk_fixture"}),
                  mock.patch("json.dump", side_effect=OSError), contextlib.redirect_stdout(io.StringIO()) as output,
                  self.assertRaises(SystemExit) as exited):
                main()
        self.assertIn("Writing the report failed", exited.exception.code)
        self.assertTrue(json.loads(output.getvalue())["passed"])


if __name__ == "__main__":
    unittest.main()
