"""Run a staged candidate in the foreground, without changing public routing or boot tasks."""
import argparse
import json
from pathlib import Path
import re
import subprocess
from stage_dell_agent import file_hashes, runtime_environment

STARTUP_FLAGS = ("Enabled", "AutoStart", "DaemonAutoStart", "ContainerAutoStart")


def configuration_arguments(key, value):
    """Flatten a staged JSON value into the --Key=value form of .NET command-line configuration."""
    if isinstance(value, dict):
        return [argument for name, item in value.items() for argument in configuration_arguments(f"{key}:{name}", item)]
    if isinstance(value, list):
        return [argument for index, item in enumerate(value) for argument in configuration_arguments(f"{key}:{index}", item)]
    return [f"--{key}=" + ("" if value is None else str(value).lower() if isinstance(value, bool) else str(value))]


def isolation_arguments(listener, config):
    """Pin the isolation settings on the command line, which outranks every file and environment variable."""
    arguments = ["--urls", listener]
    for name in config["Plugins"]:
        for flag in STARTUP_FLAGS:
            arguments.append(f"--Plugins:{name}:{flag}={str(name == 'ToolAgent' and flag == 'Enabled').lower()}")
    # An empty authority keeps JWT bearer off, as staged; a staged Jwt entry would follow and take precedence.
    return arguments + ["--Auth:Jwt:Authority="] + configuration_arguments("Auth", config["Auth"])


def configuration_keys(value, prefix=""):
    """Yield the lowercase keys .NET reads from a JSON value; a ':' inside a property name also nests."""
    if isinstance(value, dict):
        for name, item in value.items():
            yield from configuration_keys(item, prefix + name.lower() + ":")
    elif isinstance(value, list):
        for index, item in enumerate(value):
            yield from configuration_keys(item, f"{prefix}{index}:")
    else:
        yield prefix[:-1]


def check_release(root, manifest):
    """Return the staged configuration of a release whose files are exactly the ones staging recorded."""
    expected, actual = manifest["files_sha256"], file_hashes(root)
    if not {"ToolGateway.Host.dll", "appsettings.json"} <= expected.keys():
        raise SystemExit("The manifest does not cover the host assembly and its configuration")
    if actual != expected:
        missing, extra = sorted(expected.keys() - actual.keys()), sorted(actual.keys() - expected.keys())
        changed = sorted(name for name in expected.keys() & actual.keys() if expected[name] != actual[name])
        raise SystemExit(f"Release files differ from the manifest (missing {missing}, extra {extra}, changed {changed})")
    # Staging writes only appsettings.json; the host would layer an environment file over it.
    if any(re.fullmatch(r"appsettings\..+\.json", name, re.IGNORECASE) for name in actual):
        raise SystemExit("The release contains an environment configuration file")
    if not re.fullmatch(r"http://127\.0\.0\.1:[0-9]+", manifest["listener"]):
        raise SystemExit("Candidate listener is not a loopback address")
    config = json.loads((root / "appsettings.json").read_text(encoding="utf-8"))
    # Kestrel endpoints replace --urls, and later configuration cannot remove them, so none may be staged.
    if any(key == "kestrel" or key.startswith("kestrel:") for key in configuration_keys(config)):
        raise SystemExit("The staged configuration defines Kestrel settings")
    return config


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("release", type=Path)
    parser.add_argument("--check", action="store_true", help="Check every release file against the manifest and exit")
    args = parser.parse_args()
    root = args.release.resolve()
    manifest = json.loads((root / "release.json").read_text(encoding="utf-8"))
    config = check_release(root, manifest)
    if args.check:
        print(json.dumps({"revision": manifest["revision"], "files_verified": len(manifest["files_sha256"])}))
        return
    with (root / "candidate.log").open("a", encoding="utf-8") as log:
        process = subprocess.Popen(["dotnet", str(root / "ToolGateway.Host.dll"), "--contentRoot", str(root),
                                    *isolation_arguments(manifest["listener"], config)], cwd=root, env=runtime_environment(),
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
