import unittest

from hygiene import FORBIDDEN_PATHS, finding_in

# Joined here, so this file never carries the shapes the scan refuses.
PASSWORD = "Pass" + "word=hunter22"


class Hygiene(unittest.TestCase):
    def rule(self, line):
        found = finding_in(line)
        return found and found[0]

    def test_refuses_secrets_and_personal_numbers(self):
        for rule, line in [
            ("private-key", "-----BEGIN " + "PRIVATE KEY-----"),
            ("api-key-prefix", "ghp_" + "a1B2" * 6),
            ("connection-string-password", "Host=db;" + PASSWORD),
            ("card-number", "4111 " + "1111 1234 5678"),
            ("ssn", "123-" + "45-6789"),
            ("account-number", "12345" + "6789"),
        ]:
            with self.subTest(rule):
                self.assertEqual(rule, self.rule(line))

    def test_a_port_or_a_date_does_not_hide_a_password(self):
        self.assertEqual("connection-string-password", self.rule("Host=db;Port=5432;" + PASSWORD))
        self.assertEqual("connection-string-password", self.rule("2026-01-01 " + PASSWORD))

    def test_leaves_ordinary_lines_alone(self):
        for line in ["Password={apiLogin}", "Password=${API_DB_PASSWORD}", "LIMIT 100000000", "released 2026-12-26"]:
            with self.subTest(line):
                self.assertIsNone(self.rule(line))

    def test_refuses_environment_files_but_not_the_example(self):
        def refused(path):
            return any(pattern.search(path) for pattern, _ in FORBIDDEN_PATHS)

        self.assertTrue(refused("deploy/.env"))
        self.assertTrue(refused("deploy/.env.production"))
        self.assertFalse(refused("deploy/.env.example"))


if __name__ == "__main__":
    unittest.main()
