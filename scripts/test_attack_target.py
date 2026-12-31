import tempfile
import unittest
from pathlib import Path

import attack_target
from attack_target import SLUG, belongs

RUN = f"{SLUG}-attack-demo-0a1b2c3d"


class Removing(unittest.TestCase):
    def test_only_the_copies_it_started_are_removed(self):
        self.assertTrue(belongs(f"{RUN}-api", [RUN]))
        self.assertTrue(belongs(f"{RUN}-extra-postgres", [RUN]))
        for other in (f"aspire-{SLUG}-0a1b2c3d-api-1", f"{SLUG}-run-postgres", f"{SLUG}-attack-demo-ffffffff-api", "postgres"):
            self.assertFalse(belongs(other, [RUN]), other)

    def test_an_edited_list_cannot_reach_anything_else(self):
        for run in ("", SLUG, f"aspire-{SLUG}", f"{SLUG}-attack", f"{SLUG}-attack-demo-"):
            self.assertFalse(belongs(f"{run}-api", [run]), run)
            self.assertFalse(belongs(f"aspire-{SLUG}-0a1b2c3d-postgres-1", [run]), run)


class Starting(unittest.TestCase):
    def test_the_folder_is_new_and_outside_the_repository(self):
        with self.assertRaises(SystemExit):
            attack_target.start(attack_target.images.ROOT / "attack")
        with tempfile.TemporaryDirectory() as folder:
            (Path(folder) / "something").write_text("kept", encoding="utf-8")
            with self.assertRaises(SystemExit):
                attack_target.start(Path(folder))


if __name__ == "__main__":
    unittest.main()
