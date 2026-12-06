"""Offline fixtures for the indexed JSON emitted by MuMuManager info -v all."""
import json
import os
from pathlib import Path
import subprocess
import sys
import tempfile
import unittest
from unittest.mock import patch

sys.path.insert(0, str(Path(__file__).resolve().parents[1] / "maa-arknights-assistant/scripts"))
import mumu_instances as m


def running(index=0, **fields):
    row = dict(index=str(index), is_process_started=True, is_android_started=True, error_code=0,
               adb_host_ip="127.0.0.1", adb_port=16000 + index, pid=123, name="私人名称", main_wnd="PRIVATE")
    row.update(fields)
    return row


def parse(*rows, index=None):
    raw = json.dumps({r["index"]: r for r in rows}, ensure_ascii=False).encode("utf-8-sig")
    return m.parse_instances(raw, index)


class MuMuInstancesTest(unittest.TestCase):
    def test_manager_publisher_is_checked_before_execution(self):
        with patch.dict(os.environ, {"SystemRoot": "windows"}), patch.object(m.subprocess, "run") as run:
            run.return_value.stdout = b"NetEase (Hangzhou) Network Co., Ltd\r\n"
            run.return_value.returncode = 0
            self.assertTrue(m._signed_manager(Path("MuMuManager.exe")))
            self.assertIn("Get-AuthenticodeSignature -LiteralPath", run.call_args.args[0][-1])
            run.return_value.returncode = 1
            self.assertFalse(m._signed_manager(Path("MuMuManager.exe")))
            run.return_value.returncode = 0
            run.return_value.stdout = b"Another publisher"
            self.assertFalse(m._signed_manager(Path("MuMuManager.exe")))

    def test_local_running_and_privacy(self):
        result = parse(running())
        row = dict(index=0, state="running", serial="127.0.0.1:16000")
        self.assertEqual(result, dict(ok=True, state="selected", instances=[row], selected=row))
        raw = json.dumps({"0": running()}, ensure_ascii=False).encode("gb18030")
        self.assertEqual(m.parse_instances(raw), result)

    def test_explicit_choice_includes_stopped_and_never_falls_back(self):
        rows = [running(10), running(2, is_process_started=False, is_android_started=False)]
        result = parse(*rows)
        self.assertEqual(result["state"], "selection_required")
        self.assertNotIn("selected", result)
        self.assertEqual(result["instances"][0], dict(index=2, state="stopped"))
        self.assertEqual(parse(*rows, index=2)["state"], "stopped")
        self.assertEqual(parse(*rows, index=10)["selected"]["serial"], "127.0.0.1:16010")
        self.assertEqual(parse(*rows, index=0)["state"], "index_not_found")
        self.assertEqual(parse()["state"], "no_instances")

    def test_booting_endpoint_and_error_states(self):
        self.assertEqual(parse(running(is_android_started=False))["state"], "starting")
        for fields in [dict(error_code=-1), dict(is_process_started="true"), dict(is_android_started=None)]:
            self.assertEqual(parse(running(**fields))["state"], "unknown")
        for fields in [dict(adb_host_ip="0.0.0.0"), dict(adb_host_ip="192.168.1.2"),
                       *(dict(adb_port=x) for x in (True, 0, -1, 65536, None, "16000"))]:
            result = parse(running(**fields))
            self.assertEqual(result["state"], "endpoint_unknown")
            self.assertNotIn("serial", result["instances"][0])

    def test_duplicate_ports_and_corrupt_output(self):
        result = parse(running(), running(1, adb_port=16000), index=1)
        self.assertEqual(result["state"], "endpoint_conflict")
        self.assertNotIn("selected", result)
        self.assertNotIn("serial", json.dumps(result))
        for raw in [b"[]", b'{"0":{"index":"1"}}', b'{"0":{"index":0},"0":{"index":0}}',
                    b'{"result":false}', b"truncated"]:
            with self.assertRaises(ValueError):
                m.parse_instances(raw)

    def test_selection_of_manager_and_read_only_command(self):
        with tempfile.TemporaryDirectory() as tmp:
            root = Path(tmp).resolve()
            one, two = root / "first" / "MuMuManager.exe", root / "second" / "MuMuManager.exe"
            for path in [one, two]:
                path.parent.mkdir()
                path.touch()
            paths = [str(p.with_name("MuMuNxMain.exe")) for p in [one, two]]
            with patch.object(m.sys, "platform", "win32"), patch.object(m, "inventory") as inventory, \
                    patch.object(m, "_signed_manager") as signed, patch.object(m.subprocess, "run") as run:
                inventory.return_value = {"mumu": {"paths": paths}}
                self.assertEqual(m.inspect_instances()["state"], "manager_selection_required")
                self.assertEqual(m.inspect_instances(root / "wrong.exe")["state"], "manager_not_found")
                signed.return_value = False
                self.assertEqual(m.inspect_instances(two)["state"], "manager_unverified")
                run.assert_not_called()
                signed.return_value = True
                run.return_value.stdout = b"{}"
                self.assertEqual(m.inspect_instances(two)["state"], "no_instances")
                self.assertEqual(run.call_args.args[0], [str(two), "info", "-v", "all"])
                self.assertTrue(run.call_args.kwargs["check"])
                inventory.assert_called_once()
                for error, state in [(PermissionError(), "permission_denied"),
                                     (subprocess.TimeoutExpired("info", 1), "timeout"),
                                     (subprocess.CalledProcessError(1, "info"), "query_failed")]:
                    run.side_effect = error
                    self.assertEqual(m.inspect_instances(two), {"ok": False, "state": state})
