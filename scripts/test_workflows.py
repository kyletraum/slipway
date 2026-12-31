import re
import unittest
from pathlib import Path

from github_protections import REQUIRED_CHECKS

WORKFLOWS = Path(__file__).resolve().parent.parent / ".github/workflows"

# What a job may use while it can ask for a cloud's token. Each is pinned to an exact commit, which zizmor checks.
TRUSTED_ACTIONS = {"actions/checkout", "actions/download-artifact", "azure/login"}

# Whatever could start code from a package, an image or a build. Such a job copies images and does not start them.
RUNS_OTHER_CODE = re.compile(
    r"\b(dotnet|aspire|npm|npx|node|python3?|pip|make|eval|source)\b|\bdocker (run|load|build|compose)\b|(^|\s)(ba)?sh\s|\./|scripts/")


def without_comments(text: str) -> str:
    return re.sub(r"(^|\s)#.*$", "", text, flags=re.M)


def problems(workflow: str) -> list[str]:
    """Where a job that can sign in to a cloud could be made to run somebody else's code."""
    head, _, body = without_comments(workflow).partition("\njobs:\n")
    found = []
    if re.search(r"id-token: *write|write-all", head):
        found.append("every job can ask for the token")
    for job in re.split(r"\n(?=  [\w-]+:\n)", "\n" + body):
        name = job.strip().split(":")[0]
        if not re.search(r"id-token: *write|write-all", job):
            continue
        if not re.search(r"^    environment: \S", job, re.M):
            found.append(f"{name}: no environment, so nobody approves it")
        for action in re.findall(r"uses: ([^@\s]+)", job):
            if action not in TRUSTED_ACTIONS:
                found.append(f"{name}: uses {action}")
        found += [f"{name}: runs {line.strip()}" for line in job.splitlines()
                  if "uses:" not in line and RUNS_OTHER_CODE.search(line)]
    return found


JOB = """
name: x
permissions:
  contents: read
jobs:
  deploy:
    environment: demo
    permissions:
      id-token: write
    steps:
      - uses: azure/login@abc
      - run: skopeo copy a b
"""


class CloudToken(unittest.TestCase):
    def test_a_job_that_can_sign_in_to_a_cloud_runs_no_code_from_packages(self):
        texts = {path.name: path.read_text(encoding="utf-8") for path in WORKFLOWS.glob("*.y*ml")}
        self.assertTrue(any("id-token: write" in text for text in texts.values()), "no job asks for a token")
        self.assertEqual({}, {name: found for name, text in texts.items() if (found := problems(text))})

    def test_a_job_that_runs_other_code_is_seen(self):
        self.assertEqual([], problems(JOB))
        for line in ("dotnet build", "aspire do build", "npm ci", "python3 scripts/check_images.py", "docker run api",
                     "docker load -i a.tar", "./deploy.sh", "bash x.sh"):
            self.assertEqual(1, len(problems(JOB + f"      - run: {line}\n")), line)
        self.assertEqual(1, len(problems(JOB + "      - uses: somebody/else@abc\n")))
        self.assertEqual(1, len(problems(JOB.replace("    environment: demo\n", ""))))
        self.assertIn("every job can ask for the token", problems(JOB.replace("  contents: read", "  id-token: write")))


class Names(unittest.TestCase):
    def test_only_the_checks_of_a_pull_request_have_their_names(self):
        """A run of another workflow must not pass for a check that a merge needs."""
        for path in WORKFLOWS.glob("*.y*ml"):
            if path.name not in ("ci.yml", "hygiene.yml"):
                names = set(re.findall(r"^    name: (.+)$", path.read_text(encoding="utf-8"), re.M))
                self.assertEqual(set(), names & set(REQUIRED_CHECKS), path.name)


if __name__ == "__main__":
    unittest.main()
