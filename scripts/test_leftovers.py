import unittest

from leftovers import leftovers_in


class Leftovers(unittest.TestCase):
    def test_finds_what_the_old_app_left(self):
        for text in [
            "__Host-portfolio-challenge",
            "PortfolioDbContext",
            "INSERT ON account_balance",
            "current_balance_id",
            "ImportIngestion",
            "/api/accounts",
            "as decided (SRC-7)",
            "R2-DBS-2",
            "C4-14",
            "S-25b",
            "GT-W",
            "slice-04.md",
            "Slice 04 step 1a",
            "CHK-1",
            "no redirect (D11)",
            "Spike J",
        ]:
            with self.subTest(text):
                self.assertTrue(leftovers_in(text))

    def test_leaves_ordinary_text_alone(self):
        for text in [
            "Explore the demo without an account",
            "the load balancer",
            "balanced",
            "concurrency:",
            "UTC-8",
            "UTF-8",
            "SHA-256",
            "docs/slices/01-extract-the-platform.md",
            "X-CSRF-TOKEN",
        ]:
            with self.subTest(text):
                self.assertEqual([], leftovers_in(text))

    def test_documentation_may_discuss_the_domain_but_not_use_the_name(self):
        self.assertEqual([], leftovers_in("Leave behind accounts, balances and Slice 04", prose=True))
        self.assertTrue(leftovers_in("from the portfolio app", prose=True))


if __name__ == "__main__":
    unittest.main()
