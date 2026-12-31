import re
import unittest
from pathlib import Path

from github_protections import REQUIRED_CHECKS, covers, ruleset

WORKFLOWS = Path(__file__).resolve().parent.parent / ".github/workflows"


def check_names(workflow: str) -> set[str]:
    """Each job's name, once for each value where it has a matrix."""
    names = set()
    text = (WORKFLOWS / workflow).read_text(encoding="utf-8").split("\njobs:\n")[1]
    for job in re.split(r"\n(?=  [\w-]+:\n)", "\n" + text):
        if not (name := re.search(r"^    name: (.+)$", job, re.M)):
            continue
        if variable := re.search(r"\$\{\{ matrix\.(\w+) \}\}", name[1]):
            values = re.search(rf"^        {variable[1]}: \[(.+?)\]", job, re.M)[1].split(", ")
            names |= {name[1].replace(variable[0], value) for value in values}
        else:
            names.add(name[1])
    return names


class RequiredChecks(unittest.TestCase):
    def test_every_job_must_pass_before_a_merge(self):
        self.assertEqual(check_names("ci.yml") | check_names("hygiene.yml"), set(REQUIRED_CHECKS))

    def test_no_job_passes_when_it_fails(self):
        for workflow in ("ci.yml", "hygiene.yml"):
            self.assertNotIn("continue-on-error", (WORKFLOWS / workflow).read_text(encoding="utf-8"))


class Covers(unittest.TestCase):
    def test_what_github_adds_is_ignored(self):
        self.assertTrue(covers({"a": [{"b": 1}]}, {"a": [{"b": 1, "added": 2}], "id": 3}))

    def test_a_missing_check_is_seen(self):
        less = ruleset(public=True)
        less["rules"][4]["parameters"]["required_status_checks"].pop()
        self.assertFalse(covers(ruleset(public=True), less))

    def test_a_missing_rule_is_seen(self):
        self.assertFalse(covers(ruleset(public=True), ruleset(public=False)))


if __name__ == "__main__":
    unittest.main()
