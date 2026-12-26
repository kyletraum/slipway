#!/usr/bin/env python3
"""Refuses secrets and personal data before they enter the repository.

It runs twice. As a pre-commit hook it prevents a leak. In CI it can only detect one: once a
commit is pushed, rewriting history does not remove it, because it stays reachable by its SHA,
in forks, and through any pull request that mentions it.

A false positive costs a minute and an ALLOWLIST entry with a reason. A miss is permanent.

Usage:
    hygiene.py --staged         # pre-commit: scan the staged files
    hygiene.py --range A..B     # CI: scan every commit in a range, each at its own content
    hygiene.py --all            # scan every tracked file
"""
from __future__ import annotations

import argparse
import re
import subprocess
import sys

# (name, pattern, why). The first group is always checked.
SECRET_RULES: list[tuple[str, str, str]] = [
    (
        "private-key",
        r"-----BEGIN (?:RSA |EC |OPENSSH |PGP )?PRIVATE KEY-----",
        "is a private key header",
    ),
    (
        "jwt",
        r"\beyJ[A-Za-z0-9_-]{10,}\.[A-Za-z0-9_-]{10,}\.[A-Za-z0-9_-]{10,}",
        "has the structure of a JWT",
    ),
    (
        "api-key-prefix",
        r"\b(?:sk-[A-Za-z0-9]{16,}|ghp_[A-Za-z0-9]{20,}|github_pat_[A-Za-z0-9_]{20,}"
        r"|xox[baprs]-[A-Za-z0-9-]{10,}|AKIA[0-9A-Z]{16})",
        "matches a known credential prefix",
    ),
    (
        "connection-string-password",
        r"(?i)(?:password|pwd)\s*=\s*(?!\s*[;\"']?\s*$)(?!\{)(?!\$)[^\s;\"']{3,}",
        "is a connection string carrying a password",
    ),
]

# These are checked only on lines without a reason to hold a long number (see BENIGN_NUMBERS).
NUMBER_RULES: list[tuple[str, str, str]] = [
    (
        "card-number",
        r"\b(?:4\d{3}|5[1-5]\d{2}|3[47]\d{2}|6011)[ \-]?\d{4}[ \-]?\d{4}[ \-]?\d{4}\b",
        "matches a payment-card shape",
    ),
    ("ssn", r"\b\d{3}-\d{2}-\d{4}\b", "matches a US SSN shape"),
    (
        "account-number",
        r"\b\d{8,17}\b(?![.\-]\d)",
        "looks like an account number (8-17 consecutive digits)",
    ),
]

# It excuses a line from the number rules only. A connection string usually names a port, so
# excusing the whole line would let its password through.
BENIGN_NUMBERS = re.compile(
    r"(?i)\bsha(?:256|512)?\b|integrity\s*=|[0-9a-f]{40,}"  # hashes
    r"|\bversion\b|\d+\.\d+\.\d+"  # versions
    r"|\buuid\b|[0-9a-f]{8}-[0-9a-f]{4}-"  # uuids
    r"|\bport\b|\b\d{4}-\d{2}-\d{2}\b"  # ports, ISO dates
)

# Paths that must never be committed, whatever they contain.
FORBIDDEN_PATHS = [
    (re.compile(r"(^|/)\.env($|\.)(?!example)"), "an environment file"),
    (re.compile(r"\.(?:zip|tar\.gz|tgz|7z|rar)$"), "an archive (the scan cannot see inside one)"),
    (re.compile(r"\.(?:dump|bak)$|\.sql\.gz$|\.tar\.gpg$"), "a database dump or backup"),
    (re.compile(r"(^|/)(?:test-results|playwright-report|blob-report)/"), "a test artifact"),
    (re.compile(r"(^|/)appsettings\..*\.local\.json$"), "a local settings file"),
    (re.compile(r"(^|/)secrets\.json$"), "a secrets file"),
]

# Files exempt from content scanning, each with its reason. Never a wildcard.
ALLOWLIST: dict[str, str] = {
    "scripts/hygiene.py": "contains the patterns it searches for",
}


def finding_in(line: str) -> tuple[str, str] | None:
    """(rule, why) for the first rule the line breaks."""
    for name, pattern, why in SECRET_RULES:
        if re.search(pattern, line):
            return name, why
    if BENIGN_NUMBERS.search(line):
        return None
    for name, pattern, why in NUMBER_RULES:
        for match in re.finditer(pattern, line):
            # 100000000 is a round literal, not an identifier: a real one has varied digits.
            if len(set(re.sub(r"\D", "", match.group(0)))) > 2:
                return name, why
    return None


def _git(*args: str) -> str:
    # Explicit UTF-8: the default on Windows is cp1252, and a byte it cannot read loses the file.
    return subprocess.run(
        ["git", *args], capture_output=True, text=True, check=True,
        encoding="utf-8", errors="replace",
    ).stdout


def _paths(*args: str) -> list[str]:
    # -z: without it git quotes and escapes a path that is not plain ASCII, and nothing opens it.
    return [p for p in _git(*args).split("\0") if p]


def targets(mode: str, rev_range: str) -> list[tuple[str, str, str]]:
    """(label, path, object) for every file version to scan.

    `object` is what `git show` reads: ':path' for the index, 'sha:path' for a commit.

    A range is scanned commit by commit, not as one net diff, because a value added and then
    removed by a later commit is still published. A merge is compared with its first parent.
    """
    if mode == "all":
        return [(p, p, f":{p}") for p in _paths("ls-files", "-z")]
    if mode == "staged":
        return [(p, p, f":{p}") for p in _paths("diff", "--cached", "--name-only", "-z", "--diff-filter=d")]

    found: list[tuple[str, str, str]] = []
    for sha in _git("rev-list", "--reverse", rev_range).split():
        parents = _git("rev-list", "--parents", "-n", "1", sha).split()[1:]
        base = [parents[0]] if parents else ["--root"]
        changed = _paths("diff-tree", "-r", "-z", "--name-only", "--diff-filter=d", "--no-commit-id", *base, sha)
        found += [(f"{sha[:10]} {p}", p, f"{sha}:{p}") for p in changed]
    return found


def scan(mode: str, rev_range: str) -> int:
    findings: list[str] = []
    files = targets(mode, rev_range)
    for label, path, obj in files:
        findings += [f"{label}: is {why}" for pattern, why in FORBIDDEN_PATHS if pattern.search(path)]
        if path in ALLOWLIST:
            continue
        text = _git("show", obj)
        if "\0" in text[:2048]:
            continue  # binary
        for lineno, line in enumerate(text.splitlines(), 1):
            if found := finding_in(line):
                # The value itself is not printed: CI logs are public too.
                findings.append(f"{label}:{lineno}: [{found[0]}] {found[1]}")

    if not findings:
        # The count makes a "clean" result over nothing visible as such.
        print(f"hygiene: clean ({len(files)} file versions)")
        return 0

    print("\nRefusing this change.\n", file=sys.stderr)
    for finding in findings:
        print(f"  {finding}", file=sys.stderr)
    print(
        "\nIf this is a false positive, add the file to ALLOWLIST in scripts/hygiene.py with a reason."
        "\n\nA finding that names a commit is in that commit, even if a later one removed it."
        "\nIf the value is real and was pushed, treat it as published and replace it.\n",
        file=sys.stderr,
    )
    return 1


def main() -> int:
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    group = parser.add_mutually_exclusive_group(required=True)
    group.add_argument("--staged", action="store_true", help="scan the staged files")
    group.add_argument("--range", dest="rev_range", help="scan every commit in a range, e.g. main..HEAD")
    group.add_argument("--all", action="store_true", help="scan every tracked file")
    args = parser.parse_args()
    mode = "staged" if args.staged else "all" if args.all else "range"
    try:
        return scan(mode, args.rev_range or "")
    except subprocess.CalledProcessError as error:
        # What git cannot read is not clean.
        print(f"hygiene: git failed ({' '.join(error.cmd[1:3])}): {error.stderr.strip()}", file=sys.stderr)
        return 2


if __name__ == "__main__":
    sys.exit(main())
