"""The UI quality gate refuses what it should (AL1-SPEC-0014 §10.1, T35). Same file in every app repository.

    python -I tools/test_quality_gate.py
"""

import importlib.util
import sys
import unittest
from pathlib import Path
from unittest import mock

_spec = importlib.util.spec_from_file_location("quality_gate", Path(__file__).with_name("quality_gate.py"))
qg = importlib.util.module_from_spec(_spec)
sys.modules["quality_gate"] = qg
_spec.loader.exec_module(qg)

GOOD = {"tree": "t1", "configHash": "c1", "designSystem": "1.0.0", "status": "passed",
        "checks": [{"name": "unit", "required": True, "status": "passed"},
                   {"name": "visual comparison", "required": False, "status": "not_run"}]}


class Refusals(unittest.TestCase):
    def test_a_matching_passing_report_is_accepted(self):
        self.assertEqual(qg.problems_with(GOOD, "t1", "c1", "1.0.0"), [])

    def test_missing_stale_reconfigured_failed_reports_are_refused(self):
        self.assertIn("no UI quality report", qg.problems_with(None, "t1", "c1", "1.0.0")[0])
        self.assertIn("stale report", " ".join(qg.problems_with(GOOD, "t2", "c1", "1.0.0")))
        self.assertIn("configuration", " ".join(qg.problems_with(GOOD, "t1", "c2", "1.0.0")))
        self.assertIn("design-system", " ".join(qg.problems_with(GOOD, "t1", "c1", "1.1.0")))
        failed = {**GOOD, "status": "failed", "checks": [{"name": "unit", "required": True, "status": "failed"}]}
        found = " ".join(qg.problems_with(failed, "t1", "c1", "1.0.0"))
        self.assertIn("not passed", found)
        self.assertIn("required check 'unit' is failed", found)
        skipped = {**GOOD, "checks": [{"name": "unit", "required": True, "status": "not_run"}]}
        self.assertIn("is not_run", " ".join(qg.problems_with(skipped, "t1", "c1", "1.0.0")))

    def test_ui_paths(self):
        cfg = {"uiPaths": ["src/", "index.html"]}
        self.assertTrue(qg.is_ui("src/ui/App.tsx", cfg))
        self.assertTrue(qg.is_ui("index.html", cfg))
        self.assertFalse(qg.is_ui("README.md", cfg))
        self.assertFalse(qg.is_ui("srcx/a.ts", cfg))

    def test_pre_push_checks_only_ui_ranges_and_skips_deletions(self):
        cfg = {"uiPaths": ["src/"]}
        diffs = {"old..new": "src/a.ts", "old2..docs": "README.md"}
        calls = []

        def fake_git(*args, check=True):
            if args[0] == "diff":
                return diffs.get(args[2], "")
            if args[0] == "rev-parse":
                return "tree-of-" + args[1].split("^")[0]
            raise AssertionError(args)

        with mock.patch.object(qg, "git", fake_git), mock.patch.object(qg, "check_tree", lambda c, t: calls.append(t) or 1):
            status = qg.pre_push(cfg, ["refs/heads/a new refs/heads/a old", "refs/heads/b docs refs/heads/b old2",
                                       f"refs/heads/c {qg.ZERO} refs/heads/c old3"])
        self.assertEqual(status, 1)
        self.assertEqual(calls, ["tree-of-new"])


class TreeHash(unittest.TestCase):
    def test_the_config_hash_comes_from_the_tree_not_the_working_copy(self):
        cfg = qg.load_config()
        tree = qg.git("rev-parse", "HEAD^{tree}")
        with mock.patch.object(qg.Path, "read_bytes", side_effect=AssertionError("read the working copy")):
            first = qg.config_hash(cfg, tree)
        self.assertEqual(first, qg.config_hash(cfg, tree))
        self.assertEqual(len(first), 16)

if __name__ == "__main__":
    unittest.main()
