"""The Windows design lint and the UI gate's picture reader do what they should (AL1-SPEC-0014 §11; negative fixtures).

    python -I tools/test_design_lint.py
"""

import copy
import importlib.util
import struct
import sys
import tempfile
import unittest
import zlib
from pathlib import Path


def _load(name):
    spec = importlib.util.spec_from_file_location(name, Path(__file__).with_name(name + ".py"))
    module = importlib.util.module_from_spec(spec)
    sys.modules[name] = module
    spec.loader.exec_module(module)
    return module


dl = _load("design_lint")
gate = _load("ui_gate")


def png(path: Path, width: int, height: int, pixel: bytes) -> None:
    rows = b"".join(b"\x00" + pixel * width for _ in range(height))
    chunk = lambda kind, data: struct.pack(">I", len(data)) + kind + data + struct.pack(">I", zlib.crc32(kind + data))
    path.write_bytes(b"\x89PNG\r\n\x1a\n" + chunk(b"IHDR", struct.pack(">IIBBBBB", width, height, 8, 6, 0, 0, 0))
                     + chunk(b"IDAT", zlib.compress(rows)) + chunk(b"IEND", b""))


class DesignLint(unittest.TestCase):
    def setUp(self):
        self.ds = dl.load()

    def test_the_app_passes(self):
        self.assertEqual(dl.main(), 0)

    def test_theme_values_are_checked_against_tokens(self):
        themes = {t: dl.brushes(p.read_text(encoding="utf-8-sig")) for t, p in dl.THEMES.items()}
        themes["dark"]["TextBrush"] = "#FFFFFF"
        themes["light"]["NewBrush"] = "#123456"
        found = "\n".join(dl.theme_problems(self.ds, themes))
        self.assertIn("dark: TextBrush is #FFFFFF, the design system gives #ECEBF5", found)
        self.assertIn("light: NewBrush #123456 is not in design/token-map.json", found)
        self.assertIn("define different brushes", found)

    def test_alpha_forced_theme_and_bare_exceptions(self):
        self.assertEqual(dl.resolve("surface@B3", "light", self.ds, "x"), "#B3FFFFFF")
        self.assertEqual(dl.resolve("danger.light", "dark", self.ds, "x"), "#C42B1C")
        with self.assertRaisesRegex(ValueError, "needs its reason"):
            dl.resolve({"value": "#123456"}, "light", self.ds, "x")
        ds = copy.deepcopy(self.ds)
        ds["tokens"]["color"]["page"]["status"] = "candidate"
        with self.assertRaisesRegex(ValueError, "not approved"):
            dl.resolve("page", "light", ds, "x")

    def test_contrast_failures_are_reported(self):
        themes = {t: dl.brushes(p.read_text(encoding="utf-8-sig")) for t, p in dl.THEMES.items()}
        themes["light"]["MutedBrush"] = "#AAAAAA"
        found = dl.contrast_problems(self.ds, themes, dl.tag_palette())
        self.assertTrue(any(p.startswith("light: MutedBrush #AAAAAA on SurfaceBrush") for p in found), found)

    def test_literal_patterns(self):
        self.assertTrue(dl.CS_LITERAL.search("Foreground = Brushes.White"))
        self.assertTrue(dl.CS_LITERAL.search("Color.FromRgb(1, 2, 3)"))
        self.assertFalse(dl.CS_LITERAL.search("TagRules.Colors.Skip(1)"))
        self.assertTrue(dl.XAML_HEX.search('Background="#C2410C"'))


class Pictures(unittest.TestCase):
    def test_identical_pictures_pass_and_changed_ones_fail(self):
        with tempfile.TemporaryDirectory() as d:
            a, b, c = Path(d, "a.png"), Path(d, "b.png"), Path(d, "c.png")
            png(a, 20, 10, b"\x10\x20\x30\xff")
            png(b, 20, 10, b"\x10\x20\x30\xff")
            png(c, 20, 10, b"\x90\x20\x30\xff")
            self.assertEqual(gate.read_png(a)[:2], (20, 10))
            self.assertIsNone(gate.visual_problem(a, b))
            self.assertIn("100.00 % of pixels differ", gate.visual_problem(a, c))
            self.assertIn("no reviewed baseline", gate.visual_problem(a, Path(d, "missing.png")))

    def test_the_dataset_document_is_stable(self):
        first, second = gate.todo_document(), gate.todo_document()
        self.assertEqual(first, second)
        self.assertEqual(len(first["lists"]), 5)
        self.assertTrue(any(t["title"] == "Check passports" and t["dueDate"] == "2026-12-03" for t in first["tasks"]))
        water = next(t for t in first["tasks"] if t["title"] == "Water the plants")
        self.assertEqual(("2026-11-30", "Weekly"), (water["dueDate"], water["recurrence"]["frequency"]))


if __name__ == "__main__":
    unittest.main()
