"""Exercise the comparison through the built Doctor CLI on local synthetic files."""
import hashlib
import json
import subprocess
import sys
import tempfile
import unittest
from pathlib import Path


DOTNET, DOCTOR = map(lambda value: str(Path(value).resolve()), sys.argv[1:])
sys.argv[1:] = []
TARGET = ".NETCoreApp,Version=v10.0/win-x64"


class ComparisonTests(unittest.TestCase):
    def setUp(self):
        self.scratch = tempfile.TemporaryDirectory()
        self.addCleanup(self.scratch.cleanup)
        self.root = Path(self.scratch.name)
        self.baseline = self.root / "baseline"
        self.current = self.root / "current"
        for folder in (self.baseline, self.current):
            folder.mkdir()
            (folder / "Sample.dll").write_bytes(b"Synthetic byte-inventory fixture")
            self.runtime(folder, "10.0.15")
            self.deps(folder, {"Synthetic.Lib/1.0.0": {}})

    def runtime(self, folder, version):
        (folder / "Sample.runtimeconfig.json").write_text(json.dumps({"runtimeOptions": {
            "framework": {"name": "Microsoft.NETCore.App", "version": version}}}), encoding="utf-8")

    def deps(self, folder, packages):
        (folder / "Sample.deps.json").write_text(json.dumps({
            "runtimeTarget": {"name": TARGET},
            "targets": {TARGET: {"Sample/1.0.0": {"runtime": {"Sample.dll": {}}}, **packages}},
            "libraries": {identity: {} for identity in ["Sample/1.0.0", *packages]},
        }), encoding="utf-8")

    def run_compare(self, output="report", code=0, *, baseline=None, entry="Sample.dll"):
        path = self.root / output
        proc = subprocess.run([DOTNET, DOCTOR, "compare", str(baseline or self.baseline),
                               str(self.current), str(path), "--entry", entry, "--rid", "win-x64"],
                              capture_output=True, check=False, timeout=30)
        self.assertEqual(proc.returncode, code, proc.stderr.decode(errors="replace"))
        receipt = json.loads(proc.stdout)
        self.assertEqual(receipt["schema"], "release-doctor-comparison-v1")
        self.assertEqual(receipt["exitCode"], code)
        if (path / "summary.json").is_file():
            self.assertEqual(json.loads((path / "summary.json").read_bytes()), receipt)
        return receipt

    def test_identical_packages(self):
        receipt = self.run_compare()
        self.assertTrue(receipt["complete"])
        self.assertEqual(receipt["outcome"], "identical")
        self.assertEqual(receipt["reason"], "NO_PACKAGE_CHANGES")
        self.assertEqual(receipt["changes"], [])
        self.assertEqual(receipt["startup"], "NOT_EXECUTED")

    def test_changes_and_byte_determinism(self):
        self.runtime(self.current, "10.0.16")
        self.deps(self.baseline, {"Synthetic.Removed/1.0.0": {}, "Synthetic.Lib/1.0.0": {}})
        self.deps(self.current, {"Synthetic.Lib/2.0.0": {}, "Synthetic.Added/1.0.0": {}})
        (self.baseline / "gone.txt").write_bytes(b"Gone")
        (self.current / "new.txt").write_bytes(b"New")
        (self.baseline / "changed.txt").write_bytes(b"Old")
        (self.current / "changed.txt").write_bytes(b"New")
        inputs = {p: p.read_bytes() for folder in (self.baseline, self.current) for p in folder.iterdir()}
        receipt = self.run_compare()
        self.assertEqual(receipt["outcome"], "changed")
        self.assertEqual(receipt["reason"], "PACKAGE_CHANGES_FOUND")
        changes = {item["name"]: item for item in receipt["changes"]}
        expected = {
            "Microsoft.NETCore.App": ("FRAMEWORK_VERSION_CHANGED", "10.0.15", "10.0.16"),
            "Synthetic.Added": ("DEPENDENCY_ADDED", None, "1.0.0"),
            "Synthetic.Lib": ("DEPENDENCY_VERSION_CHANGED", "1.0.0", "2.0.0"),
            "Synthetic.Removed": ("DEPENDENCY_REMOVED", "1.0.0", None),
            "changed.txt": ("FILE_CONTENT_CHANGED", hashlib.sha256(b"Old").hexdigest(),
                            hashlib.sha256(b"New").hexdigest()),
            "gone.txt": ("FILE_REMOVED", hashlib.sha256(b"Gone").hexdigest(), None),
            "new.txt": ("FILE_ADDED", None, hashlib.sha256(b"New").hexdigest()),
        }
        self.assertEqual(len(receipt["changes"]), 9)  # The two changed metadata files also appear in the inventory.
        for name, values in expected.items():
            self.assertEqual(tuple(changes[name][key] for key in ("code", "before", "after")), values)
        self.assertEqual(receipt, self.run_compare("repeated report"))
        for filename in ("summary.json", "report.txt"):
            first = (self.root / "report" / filename).read_bytes()
            self.assertEqual(first, (self.root / "repeated report" / filename).read_bytes())
        plain = (self.root / "report" / "report.txt").read_text(encoding="utf-8")
        for name, (reason, _, _) in expected.items():
            self.assertIn(f"{reason} {name}:", plain)
        self.assertTrue(all(path.read_bytes() == original for path, original in inputs.items()))

    def test_malformed_current_metadata_yields_no_partial_diff(self):
        self.runtime(self.current, "10.0.16")
        (self.current / "Sample.deps.json").write_text('{"runtimeTarget":', encoding="utf-8")
        receipt = self.run_compare(code=1)
        self.assertEqual((receipt["reason"], receipt["input"]), ("JSON_INVALID", "current"))
        self.assertFalse(receipt["complete"])
        self.assertEqual(receipt["changes"], [])

    def test_duplicate_dependency_identity_yields_no_partial_diff(self):
        self.deps(self.baseline, {"Synthetic.Lib/1.0.0": {}, "Synthetic.Lib/2.0.0": {}})
        receipt = self.run_compare(code=1)
        self.assertEqual((receipt["reason"], receipt["input"]), ("AMBIGUOUS_DEPENDENCY", "baseline"))
        self.assertEqual(receipt["changes"], [])

    def test_missing_input_path(self):
        receipt = self.run_compare(code=1, baseline=self.root / "absent")
        self.assertEqual((receipt["reason"], receipt["input"]), ("INPUT_DIRECTORY_REQUIRED", "baseline"))

    def test_unsafe_entry_and_nested_output(self):
        receipt = self.run_compare(code=1, entry="../Sample.dll")
        self.assertEqual(receipt["reason"], "PATH_UNSUPPORTED")
        receipt = self.run_compare("current/nested", code=1)
        self.assertEqual(receipt["reason"], "INPUT_REPORT_COLLISION")
        self.assertFalse((self.current / "nested").exists())

    def test_cannot_overwrite_existing_report(self):
        self.run_compare()
        report = self.root / "report" / "summary.json"
        first = report.read_bytes()
        proc = subprocess.run([DOTNET, DOCTOR, "compare", str(self.baseline), str(self.current),
                               str(report.parent), "--rid", "win-x64", "--entry", "Sample.dll"],
                              capture_output=True, check=False, timeout=30)
        self.assertEqual(proc.returncode, 1, proc.stderr)
        self.assertEqual(json.loads(proc.stdout)["reason"], "OUTPUT_EXISTS")
        self.assertEqual(first, report.read_bytes())


if __name__ == "__main__":
    unittest.main(verbosity=2)
