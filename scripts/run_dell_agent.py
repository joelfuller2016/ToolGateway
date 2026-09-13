"""Run a staged candidate in the foreground, without changing public routing or boot tasks."""
import argparse
import hashlib
import json
from pathlib import Path
import subprocess
from stage_dell_agent import runtime_environment


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("release", type=Path)
    parser.add_argument("--check", action="store_true", help="Check published DLL hashes and exit")
    args = parser.parse_args()
    root = args.release.resolve()
    manifest = json.loads((root / "release.json").read_text(encoding="utf-8"))
    for relative, digest in manifest["dll_sha256"].items():
        path = (root / relative).resolve()
        if not path.is_relative_to(root) or hashlib.sha256(path.read_bytes()).hexdigest() != digest:
            raise SystemExit("Published assembly verification failed")
    if not manifest["dll_sha256"] or not (root / "ToolGateway.Host.dll").exists():
        raise SystemExit("No published host assemblies")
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
