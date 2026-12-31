#!/usr/bin/env python3
"""Looks for leaked secrets, packages with known flaws, and unsafe workflows.

The same checks run here and in CI, for a public repository or a private one. Each scanner is a container pinned by
its digest (scripts/scanners/Dockerfile). It gets a read-only copy of what it reads and nothing else, and only the
package scan may use the network, to ask about the packages. Needs Docker.

Usage: security.py [secrets] [packages] [workflows]    # default: all three
"""
from __future__ import annotations

import json
import re
import shutil
import subprocess
import sys
import tempfile
from pathlib import Path

ROOT = Path(__file__).resolve().parent.parent
SERIOUS = 7.0  # CVSS: 7 and above is high or critical


def images() -> dict[str, str]:
    text = (ROOT / "scripts/scanners/Dockerfile").read_text(encoding="utf-8")
    return {name: image for image, name in re.findall(r"^FROM (\S+@sha256:[0-9a-f]{64}) AS (\S+)$", text, re.M)}


def git(*args: str) -> str:
    return subprocess.run(["git", "-C", str(ROOT), *args], capture_output=True, text=True, encoding="utf-8", check=True).stdout


def scan(scanner: str, mount: Path, *args: str, at: str = "/scan", network: str = "none", env: tuple[str, ...] = (), capture: bool = False):
    return subprocess.run(
        ["docker", "run", "--rm", "--network", network, "--cap-drop", "ALL", "--cap-add", "DAC_OVERRIDE",
         "--security-opt", "no-new-privileges", "--mount", f"type=bind,source={mount},target={at},readonly",
         "--workdir", "/scan", *(part for pair in env for part in ("--env", pair)), images()[scanner], *args],
        capture_output=capture, text=True, encoding="utf-8", errors="replace")


def secrets() -> bool:
    """Every commit, because a secret that a later one removed is still public."""
    if git("rev-parse", "--is-shallow-repository").strip() == "true":
        print("security: this copy of the repository has no history to scan. Fetch all of it.", file=sys.stderr)
        return False
    history = (ROOT / git("rev-parse", "--git-common-dir").strip()).resolve()
    # The owner of the files is not the container's user, which git refuses unless told.
    trust = ("GIT_CONFIG_COUNT=1", "GIT_CONFIG_KEY_0=safe.directory", "GIT_CONFIG_VALUE_0=*")
    return scan("gitleaks", history, "git", "--no-banner", "--redact", "--verbose", "/scan", env=trust).returncode == 0


def workflows() -> bool:
    done = scan("zizmor", ROOT / ".github", "--offline", "--no-progress", "--color=never", "/scan", at="/scan/.github", capture=True)
    print(done.stdout + done.stderr)
    # It passes over a folder it does not recognize, and says that all is well.
    unread = [p.name for p in (ROOT / ".github/workflows").glob("*.yml") if f"completed /scan/.github/workflows/{p.name}" not in done.stderr]
    if unread:
        print(f"security: zizmor did not read {', '.join(unread)}", file=sys.stderr)
    return done.returncode == 0 and not unread


def fixed_in(vulnerability: dict, package: str) -> list[str]:
    return [event["fixed"] for affected in vulnerability.get("affected", []) if affected["package"]["name"] == package
            for versions in affected.get("ranges", []) for event in versions.get("events", []) if "fixed" in event]


def judge(report: dict) -> tuple[list[str], list[str]]:
    """What blocks a merge, and what is only worth knowing. A serious flaw blocks once it has a fix; malware always."""
    blocking, notes = [], []
    for source in report.get("results") or []:
        for entry in source["packages"]:
            package, known = entry["package"], {v["id"]: v for v in entry.get("vulnerabilities", [])}
            for group in entry.get("groups", []):
                found = [known[i] for i in group["ids"] if i in known]
                score = float(group.get("max_severity") or 0)
                rated = {str(v.get("database_specific", {}).get("severity", "")).upper() for v in found}
                fixes = sorted({fix for v in found for fix in fixed_in(v, package["name"])})
                malware = any(i.startswith("MAL-") for i in group["ids"])
                serious = score >= SERIOUS or bool(rated & {"HIGH", "CRITICAL"})
                line = (f"{package['name']} {package['version']}: {', '.join(group['ids'])}, "
                        f"{'malware' if malware else f'severity {score or chr(63)}'}, "
                        f"{'fixed in ' + ' or '.join(fixes) if fixes else 'no fix yet'} ({source['source']['path'].removeprefix('/scan/')})")
                (blocking if malware or serious and fixes else notes).append(line)
    return blocking, notes


def packages() -> bool:
    # Only the lock files go in: this scan has the network, and the folder can hold passwords that git ignores.
    locks = [p for p in git("ls-files", "*packages.lock.json", "*package-lock.json").splitlines() if p]
    with tempfile.TemporaryDirectory() as folder:
        for path in [*locks, "osv-scanner.toml"]:
            copy = Path(folder, path)
            copy.parent.mkdir(parents=True, exist_ok=True)
            shutil.copyfile(ROOT / path, copy)
        done = scan("osv-scanner", Path(folder), "scan", "source", "--format", "json", "--config", "/scan/osv-scanner.toml",
                    *(f"--lockfile=/scan/{path}" for path in locks), network="bridge", capture=True)
    if done.returncode not in (0, 1):  # 1 is "found something"
        print(done.stderr, file=sys.stderr)
        return False
    blocking, notes = judge(json.loads(done.stdout))
    for line in notes:
        print(f"security: note: {line}")
    for line in blocking:
        print(f"security: update this: {line}", file=sys.stderr)
    print(f"security: {len(locks)} lock files, {len(blocking)} serious flaws with a fix, {len(notes)} others")
    return not blocking


SCANS = {"secrets": secrets, "packages": packages, "workflows": workflows}


def main() -> int:
    for stream in (sys.stdout, sys.stderr):
        stream.reconfigure(errors="replace")  # a Windows terminal cannot print every character a scanner does
    chosen = sys.argv[1:] or list(SCANS)
    if set(chosen) - set(SCANS):
        print(__doc__.strip().splitlines()[-1], file=sys.stderr)
        return 2
    results = {}
    for name in chosen:
        print(f"security: {name}", flush=True)
        results[name] = SCANS[name]()
    for name, passed in results.items():
        print(f"security: {'ok  ' if passed else 'FAIL'} {name}")
    return 0 if all(results.values()) else 1


if __name__ == "__main__":
    raise SystemExit(main())
