"""Read-only multi-install inventory and the single-target native preview surface."""
from contextlib import nullcontext
from pathlib import Path
import sys
import tempfile
import unittest
from unittest.mock import patch

sys.path.insert(0,str(Path(__file__).resolve().parents[1]/"maa-arknights-assistant/scripts"))
import maa_agent as agent
import maa_capture_targets as targets
import mcp_server as server


class CaptureTools(unittest.TestCase):
    def test_min_touch_on_keepalive_matters_even_when_native_capture_wins(self):
        cap={"app_keep_alive":True,"state":"enhanced_selected","settings":{
             "connection_preset":"MuMuEmulator12","touch_mode":"MiniTouch"}}
        self.assertTrue(any("停止" in item for item in targets.findings(cap)))
        self.assertFalse(targets.findings(dict(cap,app_keep_alive=None)))
        cap["settings"]["touch_mode"]="MumuExtras"
        self.assertFalse(targets.findings(cap))
        self.assertIn("等待",targets.findings(dict(cap,input_status="deferred"))[0])
        self.assertIn("桌面",targets.findings(dict(cap,display_target="fallback"))[0])

    def test_separate_and_shared_installs_never_mix_evidence(self):
        with tempfile.TemporaryDirectory() as tmp:
            apps=[]
            for name in ("registered","regular"):
                folder=Path(tmp).resolve()/name
                folder.mkdir()
                (folder/"MAA.dll").touch()
                exe=folder/"MAA.exe"
                exe.touch()
                apps.append(exe)
            for live in apps:
                with self.subTest(live=live),patch.object(targets.sys,"platform","win32"), \
                     patch.object(targets,"get_app_path",return_value=apps[0]), \
                     patch.object(targets,"running_windows",return_value=[(42,live),(43,Path("relative/MAA.exe"))]), \
                     patch.object(targets,"capture_diagnostic",side_effect=lambda s:s) as observe:
                    rows=agent.dispatch("capture",{})["installations"]
                    self.assertEqual(len(rows),1 if live==apps[0] else 2)
                    self.assertTrue(rows[0]["registered"])
                    for row in rows:
                        self.assertEqual(row["running"],Path(row["app"])==live)
                        self.assertEqual(row["capture"]["maa_dir"],str(Path(row["app"]).parent))
                        self.assertEqual(row["capture"]["pid"],42 if row["running"] else None)
                    self.assertEqual(observe.call_count,len(rows))

    def test_unavailable_scan_does_not_claim_app_was_closed(self):
        with patch.object(targets.sys,"platform","win32"),patch.object(targets,"get_app_path",return_value=Path.cwd()/"MAA.exe"), \
             patch.object(targets,"running_windows",side_effect=OSError),patch.object(targets,"capture_diagnostic",return_value={}):
            result=targets.capture_report()
            self.assertEqual(result["running_scan"],"unavailable")
            self.assertIsNone(result["installations"][0]["running"])

    def test_stale_registration_does_not_suppress_working_copy(self):
        with tempfile.TemporaryDirectory() as tmp:
            root=Path(tmp).resolve()
            exe=root/"MAA.exe"
            exe.touch()
            (root/"MAA.dll").touch()
            with patch.object(targets.sys,"platform","win32"),patch.object(targets,"get_app_path",side_effect=ValueError), \
                 patch.object(targets,"running_windows",return_value=[(32,None),(42,exe)]):
                result=targets.capture_report()
                self.assertEqual(result["registration"],"unavailable")
                self.assertEqual(result["running_scan"],"unavailable")
                self.assertIsNone(result["installations"][0]["registered"])
                self.assertTrue(result["installations"][0]["running"])

    def test_preview_has_no_launch_and_is_bound_to_observed_pid_address(self):
        s=dict(platform="windows",pid=22,address="127.0.0.1:16384",idle=True)
        with patch.object(agent,"lock",return_value=nullcontext()),patch.object(agent,"active",return_value=False), \
             patch.object(agent,"connected",return_value=s) as connected,patch.object(agent,"rpc",return_value={"ok":True}) as rpc:
            self.assertTrue(agent.dispatch("capture_test",{})["ok"])
            connected.assert_called_once_with()
            rpc.assert_called_once_with("capture_test",pid=22,address=s["address"],timeout=90)
            for change in (dict(idle=False),dict(platform="macos")):
                connected.return_value=dict(s,**change)
                with self.assertRaises(ValueError):
                    agent.dispatch("capture_test",{})
            self.assertEqual(rpc.call_count,1)
        with self.assertRaises(ValueError):
            agent.dispatch("capture",{"maa_dir":"/arbitrary"})
        self.assertTrue(server.TOOLS["maa_capture"]["annotations"]["readOnlyHint"])
        self.assertFalse(server.TOOLS["maa_capture_test"]["annotations"]["readOnlyHint"])

    def test_diagnose_directs_failed_startup_to_local_capture_evidence(self):
        with tempfile.TemporaryDirectory() as tmp:
            r=agent.diagnosis(dict(maa_dir=tmp,platform="windows",logs=["StartUp:error"]))
            self.assertEqual(r["capture"]["state"],"unknown")
            self.assertIn("触控",r["capture_help"]["advice"])
            self.assertIn("v6.23.3",r["capture_help"]["sources"][1])
