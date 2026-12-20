"""Run a staged candidate in the foreground, without changing public routing or boot tasks."""
import argparse
import hashlib
import json
from pathlib import Path
import re
import subprocess
from stage_dell_agent import runtime_environment

STARTUP_FLAGS = ("Enabled", "AutoStart", "DaemonAutoStart", "ContainerAutoStart")


def check_isolation(root, manifest):
    """Refuse a release whose staged settings would not keep the host on loopback with only ToolAgent on."""
    # The host treats appsettings.json as optional and falls back to code defaults, which enable OpenCli with a
    # checkout in the user's profile, so the staged file must exist and state every isolation setting.
    path = root / "appsettings.json"
    if not path.is_file():
        raise SystemExit("Staged configuration is missing")
    config = json.loads(path.read_text(encoding="utf-8"))
    listener = manifest["listener"]
    if (not re.fullmatch(r"http://127\.0\.0\.1:[0-9]+", listener) or config.get("Urls") != listener
            or "kestrel" in {key.lower() for key in config}):
        raise SystemExit("Candidate listener is not the staged loopback address")
    plugins, staged = config.get("Plugins"), manifest.get("plugins")
    if not isinstance(plugins, dict) or not isinstance(staged, list) or not set(staged) <= plugins.keys():
        raise SystemExit("Staged plugin settings are missing")
    for name, plugin in plugins.items():
        if name != "ToolAgent" and not (isinstance(plugin, dict) and all(plugin.get(flag) is False for flag in STARTUP_FLAGS)):
            raise SystemExit("Plugin " + name + " must set Enabled and every AutoStart flag to false")


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("release", type=Path)
    parser.add_argument("--check", action="store_true", help="Check published DLL hashes and exit")
    args = parser.parse_args()
    root = args.release.resolve()
    manifest = json.loads((root / "release.json").read_text(encoding="utf-8"))
    # The assembly that runs must itself be hashed; dependency entries alone prove nothing about it.
    if "ToolGateway.Host.dll" not in manifest["dll_sha256"]:
        raise SystemExit("The host assembly has no manifest entry")
    for relative, digest in manifest["dll_sha256"].items():
        path = (root / relative).resolve()
        if not path.is_relative_to(root) or not path.is_file() or hashlib.sha256(path.read_bytes()).hexdigest() != digest:
            raise SystemExit("Published assembly verification failed")
    check_isolation(root, manifest)
    if args.check:
        print(json.dumps({"revision": manifest["revision"], "assemblies_verified": len(manifest["dll_sha256"])}))
        return
    with (root / "candidate.log").open("a", encoding="utf-8") as log:
        process = subprocess.Popen(["dotnet", str(root / "ToolGateway.Host.dll"), "--contentRoot", str(root),
                                    "--urls", manifest["listener"]], cwd=root, env=runtime_environment(),
                                   stdout=log, stderr=subprocess.STDOUT)
        try:
            raise SystemExit(process.wait())
        finally:
            if process.poll() is None:
                process.terminate()
                try:
                    process.wait(timeout=15)
                except subprocess.TimeoutExpired:
                    process.kill()
                    process.wait(timeout=15)


if __name__ == "__main__":
    main()
