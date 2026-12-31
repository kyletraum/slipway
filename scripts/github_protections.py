#!/usr/bin/env python3
"""Reports which of GitHub's protections are missing from this repository, and turns them on.

They are settings and not files, so a project made from this one starts without them. Needs the GitHub CLI, signed in
as an administrator of the repository.

Usage:
    github_protections.py            # says what is missing, and changes nothing
    github_protections.py --apply    # turns on what is missing

GitHub's free plan has fewer of them for a private repository. What the plan refuses is reported and not hidden:
the scans in scripts/security.py run either way, but nothing then stops a merge while they fail.
"""
from __future__ import annotations

import json
import subprocess
import sys

RULESET = "Protect main"
ACTIONS_APP = 15368  # GitHub Actions itself, so that no other app can report a check under one of these names

# Every job in ci.yml and hygiene.yml, as GitHub names its check. A test compares them.
REQUIRED_CHECKS = [
    "Nothing left from the old app",
    "Build and test",
    "Time zone Pacific/Kiritimati",
    "Time zone Pacific/Pago_Pago",
    "Contract",
    "Build and try the images",
    "Web build (type-checks the generated client)",
    "Secrets, packages and workflows",
    "No secrets or personal data",
]


class Refused(Exception):
    pass


def api(method: str, path: str, body: dict | None = None):
    command = ["gh", "api", "-X", method, f"repos/{{owner}}/{{repo}}{path}"]
    done = subprocess.run(command + (["--input", "-"] if body is not None else []), text=True, encoding="utf-8",
                          input=None if body is None else json.dumps(body), capture_output=True)
    if done.returncode:
        raise Refused(done.stderr.strip().splitlines()[0] if done.stderr.strip() else "no reason given")
    return json.loads(done.stdout) if done.stdout.strip() else None


def ruleset(public: bool) -> dict:
    rules = [
        {"type": "deletion"},
        {"type": "non_fast_forward"},
        {"type": "required_linear_history"},
        {"type": "pull_request", "parameters": {
            "required_approving_review_count": 0, "dismiss_stale_reviews_on_push": False,
            "require_code_owner_review": False, "require_last_push_approval": False,
            "required_review_thread_resolution": False, "allowed_merge_methods": ["squash"]}},
        {"type": "required_status_checks", "parameters": {
            "strict_required_status_checks_policy": True, "do_not_enforce_on_create": False,
            "required_status_checks": [{"context": c, "integration_id": ACTIONS_APP} for c in REQUIRED_CHECKS]}},
    ]
    if public:
        # CodeQL's own check passes when it finds something of medium severity. This rule reads the findings.
        rules.append({"type": "code_scanning", "parameters": {"code_scanning_tools": [
            {"tool": "CodeQL", "security_alerts_threshold": "medium_or_higher", "alerts_threshold": "errors"}]}})
    return {"name": RULESET, "target": "branch", "enforcement": "active", "bypass_actors": [],
            "conditions": {"ref_name": {"include": ["~DEFAULT_BRANCH"], "exclude": []}}, "rules": rules}


def covers(wanted, actual) -> bool:
    """Everything asked for is there. GitHub adds settings of its own, which are not our business."""
    if isinstance(wanted, dict):
        return isinstance(actual, dict) and all(k in actual and covers(v, actual[k]) for k, v in wanted.items())
    if isinstance(wanted, list):
        return isinstance(actual, list) and len(wanted) == len(actual) and all(any(covers(w, a) for a in actual) for w in wanted)
    return wanted == actual


def current_ruleset() -> dict | None:
    found = [r["id"] for r in api("GET", "/rulesets") if r["name"] == RULESET]
    return api("GET", f"/rulesets/{found[0]}") if found else None


def apply_ruleset(public: bool) -> None:
    now = current_ruleset()
    api("PUT" if now else "POST", f"/rulesets/{now['id']}" if now else "/rulesets", ruleset(public))


def answers(path: str) -> bool:
    try:
        api("GET", path)
        return True
    except Refused:
        return False


def security(name: str) -> bool:
    return ((api("GET", "").get("security_and_analysis") or {}).get(name) or {}).get("status") == "enabled"


def turn_on(*names: str) -> None:
    api("PATCH", "", {"security_and_analysis": {name: {"status": "enabled"} for name in names}})


def protections(public: bool) -> list[tuple]:
    """(what, whether it holds, how to turn it on)"""
    everywhere = [
        ("main changes only by a pull request that passes every check",
         lambda: covers(ruleset(public), current_ruleset()), lambda: apply_ruleset(public)),
        ("alerts for packages with known flaws",
         lambda: answers("/vulnerability-alerts"), lambda: api("PUT", "/vulnerability-alerts")),
        ("pull requests that fix them",
         lambda: api("GET", "/automated-security-fixes")["enabled"], lambda: api("PUT", "/automated-security-fixes")),
        ("workflows use actions pinned by commit only",
         lambda: api("GET", "/actions/permissions").get("sha_pinning_required") is True,
         lambda: api("PUT", "/actions/permissions", {"enabled": True, "sha_pinning_required": True,
                                                    "allowed_actions": api("GET", "/actions/permissions")["allowed_actions"]})),
        ("workflows can only read by default, and approve nothing",
         lambda: covers({"default_workflow_permissions": "read", "can_approve_pull_request_reviews": False},
                        api("GET", "/actions/permissions/workflow")),
         lambda: api("PUT", "/actions/permissions/workflow",
                     {"default_workflow_permissions": "read", "can_approve_pull_request_reviews": False})),
    ]
    public_only = [
        ("scanning for secrets", lambda: security("secret_scanning"), lambda: turn_on("secret_scanning")),
        ("refusing a push that holds a secret", lambda: security("secret_scanning_push_protection"),
         lambda: turn_on("secret_scanning", "secret_scanning_push_protection")),
        ("scanning the code with CodeQL", lambda: api("GET", "/code-scanning/default-setup")["state"] == "configured",
         lambda: api("PATCH", "/code-scanning/default-setup", {"state": "configured", "query_suite": "default"})),
        ("a private way to report a flaw", lambda: api("GET", "/private-vulnerability-reporting")["enabled"],
         lambda: api("PUT", "/private-vulnerability-reporting")),
    ]
    return everywhere + (public_only if public else [])


def main() -> int:
    if sys.argv[1:] not in ([], ["--apply"]):
        print(__doc__.strip(), file=sys.stderr)
        return 2
    apply = bool(sys.argv[1:])
    public = not api("GET", "")["private"]
    missing = 0
    for what, holds, turn_it_on in protections(public):
        try:
            state = "ok" if holds() else "MISSING"
            if state == "MISSING" and apply:
                turn_it_on()
                state = "turned on" if holds() else "MISSING"
        except Refused as refusal:
            state = f"REFUSED by GitHub ({refusal})"
        missing += state not in ("ok", "turned on")
        print(f"protections: {state:9} {what}")
    if not public:
        print("protections: this repository is private, so GitHub does not scan it for secrets or with CodeQL, and no\n"
              "personal plan can hold a deployment for an approval. The README says what that leaves.")
    return 1 if missing else 0


if __name__ == "__main__":
    try:
        raise SystemExit(main())
    except Refused as refusal:
        raise SystemExit(f"protections: GitHub refused: {refusal}")
