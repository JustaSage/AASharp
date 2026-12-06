"""Read-only multi-install inventory and the single-target native preview surface."""
from contextlib import nullcontext
import base64
import json
from pathlib import Path
import struct
import sys
import tempfile
import unittest
from unittest.mock import Mock, patch
import zlib

sys.path.insert(0,str(Path(__file__).resolve().parents[1]/"maa-arknights-assistant/scripts"))
import maa_agent as agent
import maa_capture as capture
import maa_capture_targets as targets
import mcp_server as server


def frame(rgb=b"\x7a\x8b\x9c"):
    def chunk(kind, data):
        return struct.pack(">I",len(data))+kind+data+struct.pack(">I",zlib.crc32(kind+data))
    return (b"\x89PNG\r\n\x1a\n"+chunk(b"IHDR",struct.pack(">IIBBBBB",2,1,8,2,0,0,0))+
            chunk(b"IDAT",zlib.compress(b"\0"+rgb*2))+chunk(b"IEND",b""))


class EngineFrames(unittest.TestCase):
    def setUp(self):
        self.s=dict(platform="windows",idle=True,connection="adb",pid=456,address="127.0.0.1:16384",client="Official")
        self.target={k:self.s[k] for k in ("pid","address","client")}
        self.reply=dict(self.target,ok=True,png=base64.b64encode(frame()).decode(),width=2,height=1)

    def test_each_observation_requests_its_own_engine_frame(self):
        next_png=frame(b"\0\0\0")
        rpc=Mock(side_effect=[self.reply,dict(self.reply,png=base64.b64encode(next_png).decode())])
        self.assertEqual(capture.capture_frame(rpc,self.s),frame())
        self.assertEqual(capture.capture_frame(rpc,self.s),next_png)
        self.assertEqual(rpc.call_count,2)
        rpc.assert_called_with("capture_frame",timeout=20,**self.target)

    def test_refuses_bad_or_cross_target_frames(self):
        bad=[dict(ok=False),dict(pid=True),dict(pid=789),dict(client="Bilibili"),dict(address="other"),
             dict(width=1),dict(height=-1),dict(width=8192,height=8192),
             dict(png="bad!"),dict(png=base64.b64encode(frame()[:-12]).decode()),
             dict(png=base64.b64encode(frame()[:40]+b"X"+frame()[41:]).decode())]
        for change in bad:
            with self.subTest(change=change),self.assertRaises(ValueError):
                capture.capture_frame(Mock(return_value=dict(self.reply,**change)),self.s)
        with patch.object(capture,"_MAX_BASE64",16),self.assertRaises(ValueError):
            capture.capture_frame(Mock(return_value=self.reply),self.s)
        rpc=Mock(side_effect=TimeoutError("未返回新截图"))
        with self.assertRaises(TimeoutError):
            capture.capture_frame(rpc,self.s)
        rpc.assert_called_once()
        for change in (dict(platform="macos"),dict(idle=False),dict(connection="PC"),dict(pid=True)):
            rpc=Mock()
            with self.subTest(change=change),self.assertRaises(ValueError):
                capture.capture_frame(rpc,dict(self.s,**change))
            rpc.assert_not_called()

    def test_mailbox_rejects_mismatched_expired_and_oversized_frames_and_cleans_up(self):
        with tempfile.TemporaryDirectory() as tmp,patch.object(agent,"DIR",Path(tmp)),patch.object(capture,"_MAX_BASE64",1024):
            def exchange(req, request):
                content=dict(self.reply,id="different" if case=="mismatch" else request["id"])
                path=req.with_name("response-"+request["id"]+".json")
                path.write_text("z"*10000 if case=="oversized" else json.dumps(content))
            for case,why in (("mismatch","ID"),("expired","过期"),("oversized","过大")):
                with self.subTest(case=case),patch.object(agent,"atomic",side_effect=exchange), \
                     patch.object(agent.time,"time",side_effect=[0,0,21 if case=="expired" else 0]), \
                     self.assertRaisesRegex((ValueError,TimeoutError),why):
                    agent.rpc("capture_frame",timeout=20,**self.target)
                self.assertEqual(list(Path(tmp).iterdir()),[])

    def test_export_is_an_image_for_mcp_and_a_private_file_for_cli(self):
        with tempfile.TemporaryDirectory() as tmp,patch.object(agent,"DIR",Path(tmp)), \
             patch.object(agent,"lock",return_value=nullcontext()),patch.object(agent,"active",return_value=False), \
             patch.object(agent,"connected",return_value=self.s) as connected,patch.object(agent,"rpc",return_value=self.reply), \
             patch.object(server,"is_managed",return_value=False):
            result=agent.dispatch("screenshot",{})
            dest=Path(result["screenshot"])
            self.assertEqual(dest.parent,Path(tmp).resolve())
            self.assertEqual(dest.read_bytes(),frame())
            reply=server.Server().invoke("maa_screenshot",{},"2025-11-25")
            self.assertFalse(reply["isError"])
            self.assertEqual(reply["structuredContent"],dict(ok=True,source="MaaCore",width=2,height=1))
            self.assertEqual(reply["content"][1],{"type":"image","mimeType":"image/png","data":self.reply["png"]})
            self.assertNotIn(self.reply["png"],reply["content"][0]["text"])
            self.assertEqual(list(Path(tmp).iterdir()),[dest])
            self.assertTrue(all(not call.args and not call.kwargs for call in connected.call_args_list))
            with patch.object(agent,"active",return_value=True), self.assertRaisesRegex(ValueError,"多步任务"):
                agent.dispatch("screenshot",{})
            with self.assertRaises(ValueError):
                agent.dispatch("screenshot",{"path":"somewhere"})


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
