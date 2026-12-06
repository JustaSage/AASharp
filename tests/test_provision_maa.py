import hashlib
import io
import os
from pathlib import Path
import sys
import tempfile
import unittest
from unittest import mock
import zipfile

sys.path.insert(0, str(Path(__file__).resolve().parents[1] / "maa-arknights-assistant/scripts"))
import provision_maa as p


def package(names=p.REQUIRED):
    output = io.BytesIO()
    with zipfile.ZipFile(output, "w") as z:
        for name in names:
            z.writestr(name, b"fixture")
    return output.getvalue()


class ProvisionTest(unittest.TestCase):
    def setUp(self):
        folder = tempfile.TemporaryDirectory()
        self.addCleanup(folder.cleanup)
        self.root = Path(folder.name).resolve()
        self.dest = self.root / "Programs" / "MAA"
        self.report = {"ok": True, "shared_app": "unset", "maa": {"status": "not_found_in_searched_locations"}}
        self.zip = self.root / "test.zip"
        self.data = package()
        self.zip.write_bytes(self.data)
        for name, patcher in [
            ("win", mock.patch.object(p.sys, "platform", "win32")),
            ("assets", mock.patch.dict(p.ASSETS, x64=(len(self.data), hashlib.sha256(self.data).hexdigest()))),
            ("fetch", mock.patch.object(p.urllib.request, "urlopen", return_value=io.BytesIO(self.data))),
            ("running", mock.patch.object(p, "running_windows", return_value=[])),
            ("inspect", mock.patch.object(p.environment_check, "inspect_environment", return_value=self.report)),
        ]:
            setattr(self, name, patcher.start())
            self.addCleanup(patcher.stop)

    def test_no_download_if_existing_or_uncertain(self):
        self.report["ok"] = False
        self.assertEqual(p.provision(self.dest, "x64")["state"], "check_registration")
        self.report["ok"] = True
        for status, expected in [("found", "existing_maa"), ("incomplete", "check_existing_maa")]:
            self.report["maa"]["status"] = status
            self.assertEqual(p.provision(self.dest, "x64")["state"], expected)
        self.fetch.assert_not_called()
        self.assertFalse(self.dest.parent.exists())

    def test_recheck_before_rename(self):
        self.running.side_effect = [[], [(999, None)]]
        self.assertEqual(p.provision(self.dest, "x64")["state"], "check_running_maa")
        self.assertEqual(list(self.dest.parent.iterdir()), [])

    def test_download_and_no_overwrite(self):
        result = p.provision(self.dest, "x64")
        self.assertTrue(result["ok"])
        self.fetch.assert_called_once_with(p.RELEASE + "/v6.23.3/MAA-v6.23.3-win-x64.zip", timeout=60)
        self.assertEqual(Path(result["path"]).read_bytes(), b"fixture")
        self.assertEqual(p.provision(self.dest, "x64")["state"], "destination_occupied")
        self.fetch.assert_called_once()

    def test_local_archive_checked_before_extraction(self):
        for data, expected in [(self.data[:-1], "size_mismatch"), (self.data + b"x", "size_mismatch"),
                               (b"x" + self.data[1:], "digest_mismatch")]:
            self.zip.write_bytes(data)
            self.assertEqual(p.provision(self.dest, "x64", self.zip)["state"], expected)
            self.assertFalse(self.dest.exists())
        self.fetch.assert_not_called()

    def test_incomplete_archive(self):
        data = package(["MAA.exe", "MAA.dll"])
        self.zip.write_bytes(data)
        with mock.patch.dict(p.ASSETS, x64=(len(data), hashlib.sha256(data).hexdigest())):
            self.assertEqual(p.provision(self.dest, "x64", self.zip)["state"], "incomplete_package")
        self.assertFalse(self.dest.exists())

    def test_native_machine_precedes_process_architecture(self):
        with mock.patch.dict(os.environ, PROCESSOR_ARCHITEW6432="ARM64"):
            self.assertEqual(p.architecture(), "arm64")
        self.assertEqual(p.provision(self.dest, "x86")["state"], "unsupported")
        self.fetch.assert_not_called()
