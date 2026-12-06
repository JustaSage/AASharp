"""Protocol and policy tests. Never opens an actual GUI or emulator."""
import json
import os
from pathlib import Path
import subprocess
import sys
import tempfile
import unittest
from unittest.mock import patch

SCRIPTS=Path(__file__).resolve().parents[1]/"maa-arknights-assistant/scripts"
sys.path.insert(0,str(SCRIPTS))
import maa_agent as agent


class Tools(unittest.TestCase):
    def test_mcp_stdio(self):
        def packet(i,method,**params):
            return json.dumps(dict(id=i,jsonrpc="2.0",method=method,params=params))+"\n"
        msg=packet(1,"initialize",protocolVersion="2025-11-25")
        msg+=packet(2,"tools/list")
        msg+=packet(3,"tools/call",name="maa_docs",arguments={"query":"所有账号都清一下日常"})
        msg+=packet(4,"tools/call",name="maa_accounts",arguments={"sync":"no"})
        msg+=packet(5,"tools/call",name="maa_start",arguments={"run_command":"invalid"})
        with tempfile.TemporaryDirectory() as d:
            proc=subprocess.run([sys.executable,"-B",str(SCRIPTS/"mcp_server.py")],input=msg,
                 env=dict(os.environ,MAA_BRIDGE_DIR=d,MAA_GUI_EXE=""),text=True,capture_output=True,timeout=5,check=True)
            self.assertFalse(list(Path(d).iterdir()))
        init,tools,reply,err,extra=[json.loads(line)["result"] for line in proc.stdout.splitlines()]
        self.assertEqual(init["protocolVersion"],"2025-11-25")
        self.assertEqual({t["name"] for t in tools["tools"]},{"maa_"+a for a in agent.ACTIONS})
        self.assertIn("所有账号",reply["structuredContent"]["hits"][0]["section"])
        self.assertTrue(err["isError"] and extra["isError"])

    def test_guard_macos_paired_fields(self):
        s={"idle":True,"platform":"macos","client":"Official","tasks":[{"type":"Fight","enabled":True,
           "settings":{"UseStone":False,"StoneCount":0,"UseMedicine":False,"MedicineCount":0}}]}
        req={"overrides":{"Fight.StoneCount":1,"Fight.MedicineCount":1}}
        self.assertEqual(agent.plan(s,req)["missing_allow"],["medicine","stone"])
        with self.assertRaises(ValueError): agent.safe_plan(s,req)
        self.assertEqual(agent.safe_plan(s,dict(req,allow=["medicine","stone"]))["missing_allow"],[])
        self.assertFalse(s["tasks"][0]["settings"]["UseStone"])

    def test_detection_protects_target(self):
        s=dict(platform="windows",idle=True,pid=123,client="Official",address="127.0.0.1:8000",connection="adb",detect_once=True)
        with patch.object(agent,"rpc",side_effect=[{"ok":True},dict(s,address="127.0.0.1:9000")]):
            with self.assertRaisesRegex(ValueError,"另一设备"): agent.resolve_device(s)

    def test_stop_marks_workflow_and_stops_own_receipt(self):
        with tempfile.TemporaryDirectory() as d, patch.object(agent,"DIR",Path(d)),patch.object(agent,"JOB",Path(d)/"workflow.json"):
            j=dict(id="a"*32,state="switch",receipt="abc")
            agent.atomic(agent.JOB,j)
            with patch.object(agent,"connected",return_value=dict(idle=False,pid=1,run=dict(id="abc"))),patch.object(agent,"rpc") as rpc:
                self.assertEqual(agent.dispatch("stop",{})["state"],"stopping")
                self.assertTrue(agent.stop_path(j).exists())
                rpc.assert_called_once_with("stop",pid=1)
            with patch.object(agent,"connected",return_value=dict(idle=False,pid=2,run=dict(id="different"))),patch.object(agent,"rpc") as rpc:
                agent.dispatch("stop",{})
                rpc.assert_not_called()
