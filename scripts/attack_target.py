#!/usr/bin/env python3
"""Start two throwaway copies of the built app for somebody to attack, and remove them afterward.

One runs as a public demo and one as a normal copy, with invented data and no named volume. The folder
gets the committed code and a target.json that says where the copies are and how to get in. The attack-review
skill in .claude/skills says how to use them. Build the images first: `aspire do build`.

    python scripts/attack_target.py start <a new folder outside the repository>
    python scripts/attack_target.py stop  <the same folder>
"""
import io
import json
import re
import secrets
import subprocess
import sys
import zipfile
from pathlib import Path

import check_images as images

SLUG = images.constant("src/Naming/AppNames.cs", "Slug")
RUN = re.compile(rf"{re.escape(SLUG)}-attack-(demo|normal)-[0-9a-f]{{8}}")
MODES = {"demo": "Demo", "normal": "Production"}
PARTS = ("postgres", "migrator", "api")


def belongs(name: str, runs: list[str]) -> bool:
    """Whether a container is one of these copies', or an extra one the attacker started beside them."""
    return any(RUN.fullmatch(run) and name.startswith(run + "-") for run in runs)


def environment(container: str) -> dict[str, str]:
    return dict(entry.split("=", 1) for entry in json.loads(images.docker("inspect", "--format", "{{json .Config.Env}}", container)))


def start(folder: Path) -> None:
    if folder.resolve().is_relative_to(images.ROOT):
        raise SystemExit("attack: choose a folder outside the repository, or its passwords could be committed")
    if folder.exists() and any(folder.iterdir()):
        raise SystemExit(f"attack: {folder} is not empty")
    (folder / "work").mkdir(parents=True)
    code = subprocess.run(["git", "archive", "--format=zip", "HEAD"], cwd=images.ROOT, capture_output=True, check=True).stdout
    with zipfile.ZipFile(io.BytesIO(code)) as archive:
        archive.extractall(folder / "code")

    runs = {mode: f"{SLUG}-attack-{mode}-{secrets.token_hex(4)}" for mode in MODES}
    target = {"runs": list(runs.values()), "copies": {}}
    # Written before anything starts, so that `stop` can clean up after a start that failed.
    (folder / "target.json").write_text(json.dumps(target, indent=1), encoding="utf-8")
    for mode, run in runs.items():
        port = images.start(run, "api:latest", "migrator:latest", MODES[mode], mailbox=True)
        images.wait_until_ready(images.Visitor(port))
        api, database = environment(f"{run}-api"), environment(f"{run}-postgres")
        target["copies"][mode] = {
            "containers": run,
            "url": f"http://127.0.0.1:{port}",
            "mailbox_of_everybody": "http://" + images.docker("port", f"{run}-postgres", "8025/tcp").splitlines()[0],
            "setup_code": api["Enrollment__SetupCode"],
            "allowed_origin": api["Auth__AllowedOrigins"],
            "api_database_login": api["ConnectionStrings__app"],
            "database_owner_password_for_checking_results_only": database["POSTGRES_PASSWORD"],
            "images": {part: images.docker("inspect", "--format", "{{.Image}}", f"{run}-{part}") for part in PARTS},
        }
        (folder / "target.json").write_text(json.dumps(target, indent=1), encoding="utf-8")
        print(f"attack: the {mode} copy is at http://127.0.0.1:{port}")


def stop(folder: Path) -> None:
    runs = json.loads((folder / "target.json").read_text(encoding="utf-8"))["runs"]
    names = [name for name in images.docker("ps", "-a", "--format", "{{.Names}}").splitlines() if belongs(name, runs)]
    for name in names:
        # -v takes the unnamed volume PostgreSQL's image declares, and no other.
        images.docker("rm", "-f", "-v", name)
        print(f"attack: removed {name}")
    print(f"attack: {len(names)} containers removed. The folder is left, with the attacker's scripts in it")


def main() -> int:
    if len(sys.argv) != 3 or sys.argv[1] not in ("start", "stop"):
        print(__doc__, file=sys.stderr)
        return 2
    {"start": start, "stop": stop}[sys.argv[1]](Path(sys.argv[2]))
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
