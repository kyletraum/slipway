import unittest

from security import images, judge


def report(score="", severity="", fixed=None, ids=("GHSA-aaaa",), name="a-package"):
    events = [{"introduced": "0"}] + ([{"fixed": fixed}] if fixed else [])
    return {"results": [{"source": {"path": "web/package-lock.json"}, "packages": [{
        "package": {"name": name, "version": "1.0.0"},
        "groups": [{"ids": list(ids), "max_severity": score}],
        "vulnerabilities": [{"id": i, "database_specific": {"severity": severity},
                             "affected": [{"package": {"name": name}, "ranges": [{"events": events}]}]} for i in ids],
    }]}]}


class Judge(unittest.TestCase):
    def counts(self, **found):
        return tuple(len(lines) for lines in judge(report(**found)))

    def test_a_serious_flaw_with_a_fix_blocks(self):
        self.assertEqual((1, 0), self.counts(score="7.0", fixed="1.0.1"))
        self.assertEqual((1, 0), self.counts(severity="HIGH", fixed="1.0.1"))

    def test_one_without_a_fix_is_a_note(self):
        self.assertEqual((0, 1), self.counts(score="9.8"))

    def test_a_lesser_one_is_a_note(self):
        self.assertEqual((0, 1), self.counts(score="6.9", severity="MODERATE", fixed="1.0.1"))

    def test_malware_blocks_with_no_score_and_no_fix(self):
        self.assertEqual((1, 0), self.counts(ids=("MAL-2026-1",)))

    def test_nothing_found_is_nothing_to_say(self):
        self.assertEqual(([], []), judge({"results": None}))


class Images(unittest.TestCase):
    def test_every_scanner_is_pinned_by_its_digest(self):
        self.assertEqual({"gitleaks", "osv-scanner", "zizmor"}, set(images()))


if __name__ == "__main__":
    unittest.main()
