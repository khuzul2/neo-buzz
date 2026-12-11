# Fork (AUD2 CR30): tests for tools/gen-machine-presets.py (strict values, one minus sign, switch words) and
# tools/machine-profiler.py's canonical machine-profile.json (a --merge of an unchanged run leaves no diff).
# Run: python3 -m unittest discover -s tools -p "test_gen_presets.py"

import importlib.util
import json
import os
import shutil
import subprocess
import sys
import tempfile
import unittest

HERE = os.path.dirname(os.path.abspath(__file__))
ROOT = os.path.dirname(HERE)


def load(name, file):
    spec = importlib.util.spec_from_file_location(name, os.path.join(HERE, file))
    mod = importlib.util.module_from_spec(spec)
    sys.modules[name] = mod
    spec.loader.exec_module(mod)
    return mod


gen = load("gen_presets", "gen-machine-presets.py")
prof = load("machine_profiler", "machine-profiler.py")

PARAMS = """namespace NeoBuzz.Test
class NeoTestMachine
summary A test machine.

group Main
Mix      "Mix"      0 1000 1000 pct                          | Dry/wet
Gain     "Gain"     0 1000 500  lin -12 12 dB 1              | Level
Pan      "Pan"      0 1000 500  bip                          | Balance
Drive    "Drive"    0 1000 500  pow 0 1 2                    | Drive
Cut      "Cut"      0 1000 500  freq 20 20000                | Cutoff
Steps    "Steps"    0 16   4    int 0 16                     | Steps
Shape    "Shape"    0 2    0    enum Soft -12_dB Hard        | Shape
Sync     "Sync"     0 1    0    switch Free Locked           | Sync
Plain    "Plain"    0 1    0    switch                       | A switch
"""


def param(pid):
    folder = tempfile.mkdtemp(prefix="cr30-")
    try:
        with open(os.path.join(folder, "Params.def"), "w", encoding="utf-8") as f:
            f.write(PARAMS)
        return next(p for p in gen.genparams.parse(os.path.join(folder, "Params.def"))["params"] if p["id"] == pid)
    finally:
        shutil.rmtree(folder, ignore_errors=True)


def run_generator(lines):
    """Runs the generator on a one-preset machine folder; returns (exit code, output)."""
    folder = tempfile.mkdtemp(prefix="cr30-")
    try:
        with open(os.path.join(folder, "Params.def"), "w", encoding="utf-8") as f:
            f.write(PARAMS)
        with open(os.path.join(folder, "Presets.txt"), "w", encoding="utf-8") as f:
            f.write('machine "Neo Test"\npreset "A"\n' + "\n".join(lines) + "\n")
        r = subprocess.run([sys.executable, os.path.join(HERE, "gen-machine-presets.py"), folder], capture_output=True, text=True)
        return r.returncode, r.stdout + r.stderr
    finally:
        shutil.rmtree(folder, ignore_errors=True)


class StrictValueTests(unittest.TestCase):
    def test_percent_over_range_exits_non_zero(self):
        code, out = run_generator(["Mix = 150"])
        self.assertNotEqual(code, 0)
        self.assertIn("outside the range", out)

    def test_misspelt_switch_exits_non_zero(self):
        code, out = run_generator(["Sync = onn"])
        self.assertNotEqual(code, 0)
        self.assertIn("not on or off", out)

    def test_valid_file_exits_zero(self):
        code, out = run_generator(["Mix = 60", "Sync = Locked", "Gain = -6"])
        self.assertEqual(code, 0, out)

    def test_range_ends_are_accepted(self):
        p = param("Mix")
        self.assertEqual(gen.to_raw(p, "0"), 0)
        self.assertEqual(gen.to_raw(p, "100"), 1000)
        self.assertEqual(gen.to_raw(param("Gain"), "12"), 1000)
        self.assertEqual(gen.to_raw(param("Gain"), "-12"), 0)

    def test_out_of_range_everywhere_raises(self):
        for pid, text in (("Mix", "100.5"), ("Mix", "-1"), ("Gain", "13"), ("Gain", "-13"), ("Pan", "101"), ("Pan", "-101"),
                          ("Drive", "2"), ("Drive", "-1"), ("Cut", "10"), ("Cut", "30000"), ("Steps", "17")):
            with self.assertRaises(ValueError, msg=f"{pid} = {text}"):
                gen.to_raw(param(pid), text)

    def test_not_finite_raises(self):
        for pid, text in (("Mix", "nan"), ("Mix", "inf"), ("Gain", "nan"), ("Steps", "nan"), ("Steps", "inf"), ("Cut", "nan")):
            with self.assertRaises(ValueError, msg=f"{pid} = {text}"):
                gen.to_raw(param(pid), text)

    def test_switch_words(self):
        p = param("Sync")
        for text in ("on", "ON", "1", "true", "yes", "Locked", "locked"):
            self.assertEqual(gen.to_raw(p, text), 1, text)
        for text in ("off", "0", "false", "no", "Free", "FREE"):
            self.assertEqual(gen.to_raw(p, text), 0, text)
        for text in ("onn", "", "2", "maybe", "Lock"):
            with self.assertRaises(ValueError, msg=text):
                gen.to_raw(p, text)
        self.assertEqual(gen.to_raw(param("Plain"), "On"), 1)
        with self.assertRaises(ValueError):
            gen.to_raw(param("Plain"), "Locked")


class MinusSignTests(unittest.TestCase):
    def test_both_minus_signs_give_the_same_raw_value(self):
        for pid, ascii_text in (("Gain", "-6"), ("Gain", "-6.5"), ("Pan", "-50"), ("Steps", "-0")):
            self.assertEqual(gen.to_raw(param(pid), ascii_text), gen.to_raw(param(pid), ascii_text.replace("-", "−")), ascii_text)
        self.assertEqual(gen.to_raw(param("Gain"), "−6"), 250)
        self.assertEqual(gen.to_raw(param("Gain"), "-6"), 250)

    def test_negative_infinity_in_all_spellings(self):
        p = {"id": "Level", "min": 0, "max": 100, "kind": "db", "args": ["-60", "6"]}
        for text in ("-inf", "−inf", "-∞", "−∞", "-INF"):
            self.assertEqual(gen.to_raw(p, text), 0, text)
        q = {"id": "Ratio", "min": 0, "max": 100, "kind": "ratio", "args": ["1", "20"]}
        for text in ("inf", "∞", "INF"):
            self.assertEqual(gen.to_raw(q, text), 100, text)

    def test_enum_name_with_a_minus_matches_either_sign(self):
        p = param("Shape")
        for text in ("-12 dB", "−12 dB", "−12 db"):
            self.assertEqual(gen.to_raw(p, text), 1, text)
        p2 = {"id": "Shape", "min": 0, "max": 2, "kind": "enum", "args": ["Soft", "−12_dB", "Hard"]}
        for text in ("-12 dB", "−12 dB"):
            self.assertEqual(gen.to_raw(p2, text), 1, text)

    def test_raw_accepts_a_unicode_minus(self):
        p = {"id": "Level", "min": -5, "max": 5, "kind": "int", "args": [], "def": 0}
        self.assertEqual(gen.to_raw(p, "raw:−3"), -3)


class CanonicalProfileTests(unittest.TestCase):
    def test_committed_profile_is_canonical(self):
        r = subprocess.run([sys.executable, os.path.join(HERE, "machine-profiler.py"), "--check"], capture_output=True, text=True, cwd=ROOT)
        self.assertEqual(r.returncode, 0, r.stdout + r.stderr)

    def test_check_fails_on_a_misordered_file(self):
        folder = tempfile.mkdtemp(prefix="cr30-")
        try:
            os.makedirs(os.path.join(folder, "Machines", "Manifests"))
            data = {"format": "rebuzz-machine-profile/1", "machines": {"Neo B": {"gear": "Neo B"}, "Neo A": {"gear": "Neo A"}}}
            path = os.path.join(folder, "Machines", "Manifests", "machine-profile.json")
            with open(path, "w", encoding="utf-8", newline="\n") as f:
                f.write(prof.json_text(data))
            r = subprocess.run([sys.executable, os.path.join(HERE, "machine-profiler.py"), "--check", "--repo", folder], capture_output=True, text=True)
            self.assertEqual(r.returncode, 1, r.stdout + r.stderr)
        finally:
            shutil.rmtree(folder, ignore_errors=True)

    def test_merge_of_an_unchanged_artifact_changes_nothing(self):
        src = os.path.join(ROOT, "Machines", "Manifests", "machine-profile.json")
        folder = tempfile.mkdtemp(prefix="cr30-")
        try:
            repo = os.path.join(folder, "repo")
            art = os.path.join(folder, "artifact")
            os.makedirs(os.path.join(repo, "Machines", "Manifests"))
            os.makedirs(os.path.join(repo, "docs"))
            os.makedirs(art)
            dst = os.path.join(repo, "Machines", "Manifests", "machine-profile.json")
            shutil.copy(src, dst)
            shutil.copy(src, os.path.join(art, "machine-profile.json"))
            with open(dst, "rb") as f:
                before = f.read()
            r = subprocess.run([sys.executable, os.path.join(HERE, "machine-profiler.py"), "--merge", art, "--repo", repo], capture_output=True, text=True)
            self.assertEqual(r.returncode, 0, r.stdout + r.stderr)
            with open(dst, "rb") as f:
                self.assertEqual(f.read(), before)
        finally:
            shutil.rmtree(folder, ignore_errors=True)

    def test_order_is_case_insensitive_then_by_name_and_stable(self):
        names = ["neo b", "Neo A", "Neo a", "Dye Essence", "Neo Chip"]
        got = list(prof.sorted_machines({n: {} for n in names}))
        self.assertEqual(got, ["Dye Essence", "Neo A", "Neo a", "neo b", "Neo Chip"])
        self.assertEqual(got, list(prof.sorted_machines({n: {} for n in reversed(names)})))


class GeneratedPresetsTests(unittest.TestCase):
    def test_every_prs_xml_is_up_to_date(self):
        r = subprocess.run([sys.executable, os.path.join(HERE, "gen-machine-presets.py"), "--all", "--check"], capture_output=True, text=True)
        self.assertEqual(r.returncode, 0, r.stdout + r.stderr)


if __name__ == "__main__":
    unittest.main()
