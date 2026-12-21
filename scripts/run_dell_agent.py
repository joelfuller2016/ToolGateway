"""Run a staged candidate in the foreground, without changing public routing or boot tasks."""
import argparse
import json
from pathlib import Path
import re
import shutil
import subprocess
from stage_dell_agent import CREDENTIAL_KEYS, STARTUP_SWITCHES, candidate_port, file_hashes, runtime_environment


def configuration_arguments(key, value):
    """Flatten a staged JSON value into the --Key=value form of .NET command-line configuration."""
    if isinstance(value, dict):
        return [argument for name, item in value.items() for argument in configuration_arguments(f"{key}:{name}", item)]
    if isinstance(value, list):
        return [argument for index, item in enumerate(value) for argument in configuration_arguments(f"{key}:{index}", item)]
    return [f"--{key}=" + ("" if value is None else str(value).lower() if isinstance(value, bool) else str(value))]


def isolation_arguments(listener, config, runtime):
    """Pin the isolation settings on the command line, which outranks every file and environment variable."""
    # The candidate's own database, wherever a setting or the Heystack hub's HEYSTACK_DATA_DIR would put another.
    arguments = ["--urls", listener, f"--Database:Path={runtime / 'toolgateway.db'}"]
    # Only settings the plugin has: ToolAgent fails on an unknown one, such as an AutoStart flag it does not have.
    for name in config["Plugins"]:
        arguments.append(f"--Plugins:{name}:Enabled={str(name == 'ToolAgent').lower()}")
        arguments += [f"--Plugins:{name}:{switch}=false" for switch in STARTUP_SWITCHES.get(name, ())]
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


def environment_files(names):
    """Return the appsettings.<environment>.json names the host would layer over appsettings.json."""
    return [name for name in names if re.fullmatch(r"appsettings\..+\.json", name, re.IGNORECASE)]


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
    if environment_files(actual):
        raise SystemExit("The release contains an environment configuration file")
    config = json.loads((root / "appsettings.json").read_text(encoding="utf-8"))
    # --urls takes the hashed Urls value; the unhashed release.json may only repeat it.
    listener = config.get("Urls")
    port = re.fullmatch(r"http://127\.0\.0\.1:([0-9]{1,5})", listener) if isinstance(listener, str) else None
    if not port or not candidate_port(int(port[1])) or manifest.get("listener") != listener:
        raise SystemExit("The listener must be the staged loopback address on an allowed candidate port")
    # Kestrel endpoints replace --urls, and later configuration cannot remove them, so none may be staged.
    if any(key == "kestrel" or key.startswith("kestrel:") for key in configuration_keys(config)):
        raise SystemExit("The staged configuration defines Kestrel settings")
    # Staging never stages a Database setting: the launcher pins the candidate's database to runtime/.
    if any(key == "database" or key.startswith("database:") for key in configuration_keys(config)):
        raise SystemExit("The staged configuration defines Database settings")
    return config


def check_runtime(runtime):
    """Return the protected runtime folder's credentials as environment variables for the host."""
    path = runtime / "credentials.json"
    if not path.is_file():
        raise SystemExit("Runtime credentials are missing")
    credentials = json.loads(path.read_text(encoding="utf-8"))
    if (not isinstance(credentials, dict) or sorted(credentials) != sorted(CREDENTIAL_KEYS)
            or not all(isinstance(value, str) and value.strip() for value in credentials.values())):
        raise SystemExit("Runtime credentials must hold exactly the staged keys")
    # runtime/ is the host's content root, so an environment file there would be layered over the settings.
    if environment_files(item.name for item in runtime.iterdir()):
        raise SystemExit("The runtime folder contains an environment configuration file")
    # Environment variables outrank the JSON files and, unlike arguments, are not visible to other users.
    return {key.replace(":", "__"): value for key, value in credentials.items()}


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("candidate", type=Path, help="Staged output folder holding release/ and runtime/")
    parser.add_argument("--check", action="store_true", help="Check the release files and runtime credentials, then exit")
    args = parser.parse_args()
    release, runtime = args.candidate.resolve() / "release", args.candidate.resolve() / "runtime"
    manifest = json.loads((release / "release.json").read_text(encoding="utf-8"))
    config = check_release(release, manifest)
    credentials = check_runtime(runtime)
    if args.check:
        print(json.dumps({"revision": manifest["revision"], "files_verified": len(manifest["files_sha256"])}))
        return
    # The host reads its settings from its content root, so it gets a fresh copy of the verified file each time.
    settings = runtime / "appsettings.json"
    settings.unlink(missing_ok=True)
    shutil.copyfile(release / "appsettings.json", settings)
    with (runtime / "candidate.log").open("a", encoding="utf-8") as log:
        process = subprocess.Popen(["dotnet", str(release / "ToolGateway.Host.dll"), "--contentRoot", str(runtime),
                                    "--webroot", str(release / "wwwroot"), *isolation_arguments(config["Urls"], config, runtime)],
                                   cwd=runtime, env=runtime_environment() | credentials, stdout=log, stderr=subprocess.STDOUT)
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
