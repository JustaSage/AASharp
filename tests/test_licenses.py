# SPDX-License-Identifier: CC0-1.0
"""Check reviewed source paths, boundaries and the isolated CC0 example."""
import importlib.util
import json
from pathlib import Path
import shutil
import sys
import tempfile
import unittest
import zipfile


ROOT = Path(__file__).resolve().parents[1]
if sys.version_info >= (3, 11):
    spec = importlib.util.spec_from_file_location("check_licenses", ROOT / "tools/check_licenses.py")
    audit = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(audit)


@unittest.skipUnless(sys.version_info >= (3, 11), "Developer license audit requires tomllib")
class LicenseTests(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        cls.entries = audit.audit()

    def test_complete_map_and_safe_subset(self):
        self.assertEqual(set(self.entries) | set(audit.META), audit.files(ROOT))
        allowed = audit.cc0_paths(self.entries)
        self.assertTrue(audit.SAMPLE <= allowed)
        excluded = audit.ADAPTERS | {
            audit.LAYOUT, "site/index.html", audit.NOTICES + "SimpleLauncher.txt",
            audit.NOTICES + "MAA-AGPL-3.0.txt", "LICENSES/AGPL-3.0-only.txt", "LICENSES/BSD-2-Clause.txt",
        }
        self.assertFalse(allowed & excluded)
        for path in ("README.md", "site/keycap.webp", "packaging/install.ps1", "tests/test_accounts.py",
                     audit.APP + "scripts/accounts.py", audit.APP + "cli/AccountsVision.ps1",
                     audit.APP + "bridge/service/Observation.cs", audit.APP + "bridge/windows/HostPage.xaml"):
            self.assertIn(path, allowed)

    def test_no_blanket_grants_or_overrides(self):
        source = (ROOT / "REUSE.toml").read_text(encoding="utf-8")
        for edit in ['"**"', '"site/*"', '"../other"', '"LICENSE"', '"README.md", "README.md"']:
            with self.subTest(edit=edit), self.assertRaises(ValueError):
                audit.inventory(source.replace('"README.md"', edit, 1))
        with self.assertRaises(ValueError):
            audit.inventory(source.replace('"aggregate"', '"override"', 1))

    def test_source_archive_changes_require_review(self):
        with tempfile.TemporaryDirectory() as folder:
            root = Path(folder)
            for name in set(self.entries) | set(audit.META):
                path = root / name
                path.parent.mkdir(exist_ok=True, parents=True)
                shutil.copyfile(ROOT / name, path)
            self.assertEqual(audit.audit(root), self.entries)
            extra = root / "other.cs"
            extra.write_text("/* unreviewed */")
            with self.assertRaisesRegex(ValueError, "Unclassified"):
                audit.audit(root)
            extra.unlink()
            manifest = root / "tests/standalone/Export.toml"
            correct = manifest.read_bytes()
            manifest.write_bytes(correct.replace(b"cli/AccountsNames.cs", b"cli/Program.cs"))
            with self.assertRaisesRegex(ValueError, "Embedded example manifest"):
                audit.audit(root)
            manifest.write_bytes(correct)
            for name, text in [
                ("site/keycap.webp", b"unreviewed replacement"),
                ("README.md", ("<!-- SPDX-License-" + "Identifier: AGPL-3.0-only -->\n").encode()),
                (audit.LAYOUT, json.dumps({"license": audit.CC0}).encode()),
                ("LICENSES/AGPL-3.0-only.txt", b"altered"),
            ]:
                with self.subTest(path=name):
                    (root / name).write_bytes(text)
                    with self.assertRaises(ValueError):
                        audit.audit(root)
                    shutil.copyfile(ROOT / name, root / name)
            (root / "README.md").unlink()
            with self.assertRaisesRegex(ValueError, "Missing"):
                audit.audit(root)

    def test_standalone_export_is_minimal_and_never_overwrites(self):
        with tempfile.TemporaryDirectory() as folder:
            path = Path(folder) / "example.zip"
            audit.export_sample(path)
            with self.assertRaises(FileExistsError):
                audit.export_sample(path)
            with zipfile.ZipFile(path) as sample:
                included = audit.SAMPLE | {"LICENSE", "LICENSES/CC0-1.0.txt", "LICENSES/AGPL-3.0-only.txt"}
                self.assertCountEqual(sample.namelist(), included | {"REUSE.toml"})
                self.assertEqual(sample.namelist(), sorted(sample.namelist()))
                for entry in sample.infolist():
                    self.assertEqual(entry.date_time, (1980,1,1,0,0,0))
                    self.assertEqual(entry.create_system, 0)
                    self.assertEqual(entry.external_attr, 0x20)
                    self.assertEqual(entry.compress_type, zipfile.ZIP_STORED)
                self.assertEqual(sample.read("REUSE.toml"), (ROOT / "tests/standalone/Export.toml").read_bytes().replace(b"\r\n",b"\n"))
                for name in included:
                    self.assertEqual(sample.read(name), (ROOT / name).read_bytes().replace(b"\r\n",b"\n"))
                entries = audit.inventory(sample.read("REUSE.toml").decode())
                self.assertEqual(entries, {n: self.entries[n] for n in audit.SAMPLE})
                self.assertTrue(set(entries) <= audit.cc0_paths(entries))

    def test_text_exports_match_across_checkout_line_endings(self):
        with tempfile.TemporaryDirectory() as folder:
            base = Path(folder)
            repo = base / "checkout"
            audit.export_sample(base / "original.zip")
            mutable = audit.SAMPLE | {"tests/standalone/Export.toml"}
            for name in self.entries | audit.META:
                target = repo / name
                target.parent.mkdir(exist_ok=True, parents=True)
                data = (ROOT / name).read_bytes()
                if name in mutable:
                    data = data.replace(b"\r\n", b"\n").replace(b"\n", b"\r\n")
                target.write_bytes(data)
            audit.export_sample(base / "checkout.zip", repo)
            self.assertEqual((base / "original.zip").read_bytes(), (base / "checkout.zip").read_bytes())


if __name__ == "__main__":
    unittest.main()
