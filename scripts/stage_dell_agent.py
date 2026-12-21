"""Publish a pinned, private candidate. Never starts a service or changes Funnel."""
import argparse
import copy
import hashlib
import json
import os
from pathlib import Path
import re
import secrets
import subprocess
import sys
import tarfile
import tempfile

PROJECT = "src/ToolGateway.Host/ToolGateway.Host.csproj"
# Secrets live only in runtime/credentials.json; the launcher passes them to the host as environment variables.
CREDENTIAL_KEYS = ("Mcp:ApiKey", "Plugins:ToolAgent:Agent:InferenceApiKey",
                   "Plugins:ToolAgent:McpServers:0:Headers:Authorization")
LIVE_PORTS = {3000, 5234, 5123, 8080, 11434}
# Besides Enabled, the switches with which a registered plugin starts something by itself. Only these are settings
# of each plugin (ToolAgent fails on unknown settings); test_remote_agent.py checks this against the config classes.
STARTUP_SWITCHES = {"OpenCli": ("DaemonAutoStart",), "FlareSolverr": ("AutoStart",), "JobSpy": ("DaemonAutoStart",),
                    "JobOps": ("ContainerAutoStart",), "RxResume": ("ContainerAutoStart",)}


def candidate_port(port):
    """Whether a candidate may listen on port: unprivileged and distinct from the live services."""
    return 1024 <= port <= 65535 and port not in LIVE_PORTS


def candidate_config(template, runtime, client_key, port=5235):
    """Return the staged settings, which hold no credentials and are hashed with the release."""
    config = copy.deepcopy(template)
    # The candidate's database stays in runtime/, so no Database setting is staged in any key form (a ':' inside a
    # property name also nests, and keys ignore case); the launcher pins the path and refuses a staged one.
    for key in [key for key in config if key.split(":")[0].lower() == "database"]:
        del config[key]
    config["Urls"] = f"http://127.0.0.1:{port}"
    config["Auth"] = {"Enabled": True, "TrustLoopbackForInternal": False,
                      "ApiKeys": [{"Name": "dell-agent-client", "Enabled": True,
                                   "KeyHash": hashlib.sha256(client_key.encode()).hexdigest(), "Scopes": ["chat"]}]}
    config["Mcp"] = {}
    config["Proxy"] = {"Apis": []}
    for name, plugin in config["Plugins"].items():
        plugin.update(Enabled=False, LocalPath=str(runtime / "plugins" / name))
        plugin.update(dict.fromkeys(STARTUP_SWITCHES.get(name, ()), False))
    config["Plugins"]["ToolAgent"] = {
        "Enabled": True, "ToolCallTimeoutSeconds": 30, "MaxResultChars": 8000,
        "McpServers": [{"Name": "gateway", "Enabled": True, "Transport": "Http",
                        "Url": "http://127.0.0.1:5234/mcp",
                        "IncludeTools": ["gateway_status", "gateway_plugins", "gateway_instructions"]}],
        "Agent": {"Enabled": True, "InferenceBaseUrl": "http://127.0.0.1:3000/v1", "InferenceTimeoutSeconds": 600,
                  "RequestTimeoutSeconds": 900, "MaxModelCalls": 3, "MaxToolRounds": 2,
                  "MaxToolsPerRequest": 3, "MaxToolCallsPerRound": 2, "MaxInvalidToolCalls": 1,
                  "EmbeddingBaseUrl": None, "EmbeddingModel": None,
                  "AlwaysIncludeTools": ["gateway__gateway_status"],
                  "DefaultModelId": "dell-gpt-oss", "AllowUnlistedModels": False,
                  "Models": [{"Id": "dell-gpt-oss", "InferenceModel": "gpt-oss:20b"},
                             {"Id": "dell-qwen", "InferenceModel": "qwen3.6:35b"}]}}
    return config


def candidate_credentials(router_token, mcp_token):
    """Return the outbound credentials and the candidate's own MCP key, keyed as CREDENTIAL_KEYS."""
    return dict(zip(CREDENTIAL_KEYS, [secrets.token_hex(32), router_token, "Bearer " + mcp_token]))


def private_directory(path):
    path.mkdir(mode=0o700, parents=False, exist_ok=False)
    if os.name == "nt":
        account = os.environ["USERDOMAIN"] + "\\" + os.environ["USERNAME"]
        subprocess.run(["icacls", str(path), "/inheritance:r", "/grant:r",
                        account + ":(OI)(CI)F", "*S-1-5-18:(OI)(CI)F", "*S-1-5-32-544:(OI)(CI)F"],
                       check=True, stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL)


def snapshot(repo, revision, folder):
    """Extract the tracked files of one commit into folder."""
    with subprocess.Popen(["git", "archive", "--format=tar", revision], cwd=repo, stdout=subprocess.PIPE) as archive:
        with tarfile.open(fileobj=archive.stdout, mode="r|") as tar:
            tar.extractall(folder, filter="data")
    if archive.returncode:
        raise subprocess.CalledProcessError(archive.returncode, archive.args)


def publish_release(source, target):
    """Publish into target/release, inside the new private target directory."""
    # A fresh snapshot has no obj/project.assets.json, which --no-restore requires. Restoring before the
    # directory exists means a failed restore leaves nothing behind to block a retry with the same path.
    subprocess.run(["dotnet", "restore", PROJECT], cwd=source, check=True, stdout=sys.stderr)
    private_directory(target)
    release = target / "release"
    release.mkdir()
    with (release / "publish.log").open("w", encoding="utf-8") as output:
        subprocess.run(["dotnet", "publish", PROJECT, "-c", "Release", "--no-restore", "--nologo", "-o", str(release)],
                       cwd=source, check=True, stdout=output, stderr=subprocess.STDOUT)


def file_hashes(release):
    """SHA-256 of every file in the release folder except the manifest itself."""
    hashes = {}
    for path in release.rglob("*"):
        name = path.relative_to(release).as_posix()
        if path.is_file() and name != "release.json":
            hashes[name] = hashlib.sha256(path.read_bytes()).hexdigest()
    return hashes


def release_manifest(release, revision, config):
    # The launcher refuses any release whose files are not exactly these.
    return {"revision": revision, "state": "staged-not-deployed", "listener": config["Urls"],
            "models": config["Plugins"]["ToolAgent"]["Agent"]["Models"], "files_sha256": file_hashes(release)}


def configuration_key(name):
    """Return the .NET configuration key an environment variable sets, in lower case."""
    key = name.lower()
    for prefix in ("dotnet_", "aspnetcore_"):
        if key.startswith(prefix):
            key = key[len(prefix):]
            break
    return key.replace("__", ":")


def runtime_environment():
    # Candidate settings must not inherit production credential/listener overrides in any form .NET reads:
    # Section:Key, Section__Key, or either with the DOTNET_ or ASPNETCORE_ prefix. Database settings and the Heystack
    # hub's HEYSTACK_DATA_DIR, which the host reads by name, would move the candidate's database out of runtime/.
    sections = {"auth", "mcp", "plugins", "proxy", "kestrel", "database"}
    blocked = {"urls", "http_ports", "https_ports", "environment", "heystack_data_dir"}
    env = {}
    for name, value in os.environ.items():
        key = configuration_key(name)
        if not name.lower().startswith("aspnetcore_") and key.split(":")[0] not in sections and key not in blocked:
            env[name] = value
    env["ASPNETCORE_ENVIRONMENT"] = "Production"
    return env


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--revision", required=True, help="Full 40-character SHA of the clean checkout")
    parser.add_argument("--output", required=True, type=Path, help="New directory outside any Git checkout")
    parser.add_argument("--router-token-file", required=True, type=Path)
    parser.add_argument("--gateway-secrets-file", required=True, type=Path, help="Protected JSON containing gateway_token")
    parser.add_argument("--port", type=int, default=5235)
    args = parser.parse_args()
    repo = Path(__file__).resolve().parents[1]
    git = lambda *items: subprocess.check_output(["git", *items], cwd=repo, text=True).strip()
    if not re.fullmatch(r"[0-9a-f]{40}", args.revision) or git("rev-parse", "HEAD") != args.revision:
        parser.error("Check out the requested full revision before staging")
    # status.showUntrackedFiles=no would hide untracked sources that the SDK's default globs still compile.
    if git("status", "--porcelain", "--untracked-files=all"):
        parser.error("Commit or isolate changes before staging a revision")
    target = args.output.resolve()
    if any((parent / ".git").exists() for parent in [target, *target.parents]):
        parser.error("Candidate configuration contains credentials and must be outside Git")
    if not candidate_port(args.port):
        parser.error("Select an unused candidate port distinct from the live services")
    router_token = args.router_token_file.read_text(encoding="utf-8-sig").strip()
    mcp_token = json.loads(args.gateway_secrets_file.read_text(encoding="utf-8-sig"))["gateway_token"]
    if not router_token or not isinstance(mcp_token, str) or not mcp_token.strip():
        parser.error("Required outbound credentials are empty")
    # The checks above pin this script to the revision; the snapshot pins what is built. Ignored files, such as a
    # source file under a nested bin/ that the SDK still compiles, and edits made during the build stay out.
    with tempfile.TemporaryDirectory(prefix="tg-stage-", ignore_cleanup_errors=True) as folder:
        source = Path(folder)
        snapshot(repo, args.revision, source)
        publish_release(source, target)
        template = json.loads((source / "src/ToolGateway.Host/appsettings.json").read_text(encoding="utf-8-sig"))
    # release/ holds only hashed, secret-free artifacts. runtime/ is the host's content root and holds the
    # credentials, the database and the client key handoff file, which can be deleted once the key is delivered.
    release, runtime = target / "release", target / "runtime"
    client_key = "tgk_" + secrets.token_hex(32)
    config = candidate_config(template, runtime, client_key, args.port)
    (release / "appsettings.json").write_text(json.dumps(config, indent=2) + "\n", encoding="utf-8")
    runtime.mkdir()
    credentials = candidate_credentials(router_token, mcp_token)
    (runtime / "credentials.json").write_text(json.dumps(credentials, indent=2) + "\n", encoding="utf-8")
    (runtime / "client-key.txt").write_text(client_key, encoding="utf-8")
    manifest = release_manifest(release, args.revision, config)
    (release / "release.json").write_text(json.dumps(manifest, indent=2) + "\n", encoding="utf-8")
    print(json.dumps({"revision": args.revision, "state": manifest["state"], "output": str(target)}))


if __name__ == "__main__":
    try:
        main()
    except (OSError, ValueError, KeyError, subprocess.SubprocessError, tarfile.TarError) as error:
        raise SystemExit("Staging failed (" + type(error).__name__ + "); no service was activated.") from None
