#!/usr/bin/env python3
"""Fails when something from the app this platform was extracted from is still here.

The original was a finance app. Three things must not follow it:
its names, which could attach this app to the other one's data; its domain; and citations of its
specs and rulings, which nobody can look up here.

Usage: leftovers.py    # checks the path and content of every tracked file
"""
from __future__ import annotations

import re
import subprocess
import sys

PATTERNS = [
    ("old name", re.compile(r"portfolio", re.I)),
    (
        "finance term",
        # Not a bare "account": a person who signs in has one. "Load balancer" is fine too.
        re.compile(
            r"balances?(?![a-z])|institution|ingest|(?<!con)currency|brokerage|money|net.?worth"
            r"|account_|/accounts\b|Account(?:Source|Balance|Response|Id)\b",
            re.I,
        ),
    ),
    (
        "citation of an old ruling",
        re.compile(
            r"\b(?:R\d-)?(?:SRC|TST|DBS|SCO|CHK|SAV|CC|N?FR|GT|[CGMS]\d?)-(?:\d+[a-z]?|[A-Z])\b"
            r"|\b[Ss]lice[ -]0\d|\([DR]\d+\)|\bEXECUTED\b|\bconstitution\b|\bDoD \d|\bSpike [A-Z]\b"
        ),
    ),
]

# These must spell out what the check looks for.
EXEMPT = ("scripts/leftovers.py", "scripts/test_leftovers.py")


def is_prose(path: str) -> bool:
    """Documentation may discuss the old domain, but may not use the old name."""
    return path.endswith(".md")


def leftovers_in(text: str, prose: bool = False) -> list[tuple[str, str]]:
    patterns = PATTERNS[:1] if prose else PATTERNS
    return [(kind, match.group(0)) for kind, pattern in patterns for match in pattern.finditer(text)]


def main() -> int:
    listing = subprocess.run(["git", "ls-files", "-z"], capture_output=True, check=True).stdout
    paths = [p for p in listing.decode().split("\0") if p and not p.startswith(EXEMPT)]
    findings = []
    for path in paths:
        findings += [f"{path}: {kind} in the path: {text}" for kind, text in leftovers_in(path, is_prose(path))]
        if path.endswith("package-lock.json"):
            continue  # third-party package names
        with open(path, "rb") as file:
            content = file.read()
        if b"\0" in content[:2048]:
            continue
        for number, line in enumerate(content.decode("utf-8", "replace").splitlines(), 1):
            findings += [f"{path}:{number}: {kind}: {text}" for kind, text in leftovers_in(line, is_prose(path))]

    for finding in findings:
        print(finding, file=sys.stderr)
    print(f"leftovers: {len(findings)} found in {len(paths)} files")
    return 1 if findings else 0


if __name__ == "__main__":
    sys.exit(main())
