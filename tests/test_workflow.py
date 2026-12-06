"""Process-level GUI/ADB contract checks for the real CLI and its background worker.

Both the GUI mailbox and emulator are simulated in an isolated temporary folder.
There is no MAA installation, device access or connection to an ADB server.
"""
import json
import os
from pathlib import Path
import subprocess
import sys
import tempfile
import time
import unittest

CLI = Path(__file__).resolve().parents[1] / "maa-arknights-assistant/scripts/maa_agent.py"
ACCOUNTS = ["123****1001", "123****1002", "123****1003"]
GUI = r'''
import json, os, time
from pathlib import Path
root = Path(os.environ["MAA_BRIDGE_DIR"])
mode = os.environ["FIXTURE_MODE"]
address = "127.0.0.1:19999"
pid = os.getpid()
run = {}
seen = set()
switches = 0
detected = False
while not (root/"quit").exists():
    for path in root.glob("request-*.json"):
        if path.name in seen: continue
        try:
            request=json.loads(path.read_text(encoding="utf-8"))
        except FileNotFoundError:
            continue
        seen.add(path.name)
        key=request["id"]
        assert key in path.name and request["expires"]>time.time()
        action=request["action"]
        if action != "status":
            with (root/"gui.jsonl").open("a",encoding="utf-8") as f:
                print(json.dumps(request),file=f)
            assert request.get("pid",pid)==pid
        response={"ok":True,"id":key}
        if action=="status":
            response.update(platform="windows",pid=pid,client="Official",profile="test",connection="adb",
                address=address,adb="" if mode=="detect" and not detected else str(root/"adb"),auto_detect=False,
                detect_once=(mode=="detect"),maa_dir=str(root/"gui"),
                emulator="fake",logs=[],hazards=[],idle=True,run=run,tasks=[
                {"type":"StartUp","enabled":True,"settings":{"AccountSwitchEnabled":True,"AccountName":"old"}},
                {"type":"Award","enabled":True,"settings":{"Award":True,"Mail":False,"FreeGacha":False}},
                {"type":"Fight","enabled":False,"settings":{"UseStone":False,"UseMedicine":False}}])
        elif action=="emulator":
            (root/"booted").touch()
        elif action=="detect":
            assert (root/"booted").exists()
            detected=True
        elif action=="sync":
            assert (root/"launched").exists()
            response["count"]=len(request["accounts"]) - (1 if mode=="short_sync" else 0)
        elif action=="start":
            kind=request["mode"]
            assert kind in ["switch","remaining","daily"]
            run={"id":key,"state":"completed","evidence":["StartUp completed" if kind=="switch" else "Award completed"]}
            if kind=="switch":
                switches+=1
                if mode=="switch_failure" and switches==2:
                    run.update(state="failed",reason="AccountSwitch failed: saved login was not found")
                if mode=="unverified":
                    run.update(state="unverified",reason="AccountSwitch unverified")
                if mode=="stale_receipt":
                    run.update(id="different-run")
        else:
            raise AssertionError(request)
        dest=root/("response-"+key+".json")
        work=dest.with_suffix(".tmp")
        work.write_text(json.dumps(response),encoding="utf-8")
        work.replace(dest)
    time.sleep(.01)
'''
ADB = r'''
import os, sys, json
from pathlib import Path
root=Path(os.environ["MAA_BRIDGE_DIR"])
args=sys.argv[1:]
mode=os.environ["FIXTURE_MODE"]
address="127.0.0.1:19999"
package="com.hypergryph.arknights"
with (root/"adb.jsonl").open("a",encoding="utf-8") as f:
    print(json.dumps(args),file=f)
if args==["devices"]:
    print("List of devices attached")
    print("emulator-5554\tdevice")
    if (root/"booted").exists(): print(address+"\tdevice")
elif args==["connect",address]:
    print("connection refused")
else:
    assert args[:2]==["-s",address],args
    args=args[2:]
    if args==["shell","getprop","sys.boot_completed"]:
        print("1")
    elif args==["shell","dumpsys","window","windows"]:
        current=package if (root/"launched").exists() else "com.android.launcher"
        print("mCurrentFocus=Window{b003 u0 "+current+"/.MainActivity}")
    elif args==["shell","pm","path",package]:
        print("package:/data/app/fake.apk")
    elif args==["shell","am","start","-a","android.intent.action.MAIN","-c","android.intent.category.LAUNCHER","-p",package]:
        (root/"launched").touch()
    elif args in (["exec-out","uiautomator","dump","/dev/tty"],["shell","-tt","uiautomator","dump","/dev/tty"]):
        names=["123****1001","123****1002"]
        if mode=="switch_failure": names.append("123****1003")
        if mode=="duplicate": names[1]=names[0]
        if mode=="missing": names[1]="123****…"
        if mode=="absent": names=[]
        print('<hierarchy><node package="'+package+'" class="android.widget.ListView" resource-id="account_list" scrollable="false" bounds="[40,70][500,600]">')
        for i,name in enumerate(names):
            print(f'<node package="{package}" resource-id="account_name" text="{name}" bounds="[60,{100+70*i}][300,{140+70*i}]"/>')
        print('</node></hierarchy>')
    elif args==["exec-out","screencap","-p"]:
        sys.exit(1)
    else:
        raise AssertionError(args)
'''


@unittest.skipIf(os.name == "nt", "The fake adb uses a POSIX executable shebang")
class WorkflowTest(unittest.TestCase):
    def setUp(self):
        temp = tempfile.TemporaryDirectory(prefix="maa gui workflow ")
        self.addCleanup(temp.cleanup)
        self.folder = Path(temp.name)
        self.env = {**os.environ, "MAA_BRIDGE_DIR": str(self.folder), "MAA_GUI_EXE": "",
                    "PYTHONDONTWRITEBYTECODE": "1", "PYTHONUTF8": "1"}
        self.env["PATH"] = str(self.folder) + os.pathsep + self.env.get("PATH", "")
        (self.folder / "adb").write_text("#!/usr/bin/env python3\n" + ADB, encoding="utf-8")
        (self.folder / "adb").chmod(0o700)
        (self.folder / "gui.py").write_text(GUI, encoding="utf-8")

    def open_gui(self, mode):
        self.env["FIXTURE_MODE"] = mode
        self.gui = subprocess.Popen([sys.executable, "-B", str(self.folder / "gui.py")], env=self.env,
                                    cwd=self.folder, stdin=subprocess.DEVNULL, stdout=subprocess.DEVNULL,
                                    stderr=subprocess.PIPE, encoding="utf-8")
        self.addCleanup(self.close_gui)

    def close_gui(self):
        (self.folder / "quit").touch()
        try:
            _, err = self.gui.communicate(timeout=4)
        except subprocess.TimeoutExpired:
            self.gui.kill()
            self.gui.wait()
            raise
        self.assertEqual(self.gui.returncode, 0, err)

    def call(self, action, payload=None):
        proc = subprocess.run([sys.executable, "-B", str(CLI), action, json.dumps(payload or {})],
                              env=self.env, cwd=self.folder, capture_output=True, timeout=12, encoding="utf-8")
        self.assertEqual(proc.returncode, 0, (proc.stdout, proc.stderr))
        return json.loads(proc.stdout)

    def log(self, name):
        path = self.folder / (name + ".jsonl")
        return [json.loads(line) for line in path.read_text(encoding="utf-8").splitlines()] if path.exists() else []

    def execute(self, mode="success", scope="all"):
        self.open_gui(mode)
        result = self.call("start", {"scope": scope})
        self.assertEqual(result["state"], "queued")
        deadline = time.monotonic() + 20
        while time.monotonic() < deadline:
            self.assertIsNone(self.gui.poll(), "GUI stub terminated")
            current = self.call("status")
            job = current["workflow"]
            self.assertEqual(job["id"], result["id"])
            if job["state"] in ("completed", "failed", "needs_attention", "stopped"):
                return job, self.log("gui")
            time.sleep(.1)
        self.fail("workflow did not finish: " + repr(job))

    def test_all_accounts_boot_discover_sync_switch_and_run(self):
        job, events = self.execute()
        self.assertEqual(job["state"], "completed", job)
        self.assertEqual(job["completed"], [1, 2])
        self.assertEqual([e["action"] for e in events], ["emulator", "sync"] + ["start"] * 4)
        self.assertEqual(events[1]["accounts"], ACCOUNTS[:2])
        self.assertEqual([(e["mode"], e.get("account")) for e in events[2:]],
                         [("switch", ACCOUNTS[0]), ("remaining", None),
                          ("switch", ACCOUNTS[1]), ("remaining", None)])
        self.assertEqual([r["id"] for r in job["receipts"]], [e["id"] for e in events[2:]])
        calls = self.log("adb")
        self.assertTrue(any("uiautomator" in a for a in calls))
        self.assertEqual(sum("am" in a for a in calls), 1)
        self.assertTrue(all("emulator-5554" not in a for a in calls))

    def test_discover_and_sync_without_execution(self):
        self.open_gui("detect")
        found=self.call("accounts",{"sync":True})
        self.assertEqual(found["synced"],2)
        self.assertEqual([e["action"] for e in self.log("gui")], ["emulator","detect","sync"])

    def test_second_switch_failure_stops_before_tasks_and_third_login(self):
        job, events = self.execute("switch_failure")
        self.assertEqual(job["state"], "failed", job)
        self.assertEqual(job["completed"], [1])
        self.assertEqual(events[1]["accounts"], ACCOUNTS)
        self.assertEqual([e["mode"] for e in events if e["action"] == "start"], ["switch", "remaining", "switch"])
        self.assertIn("AccountSwitch", job["error"])

    def test_duplicate_never_syncs_or_starts(self):
        self.assert_refused("duplicate")

    def test_missing_account_never_syncs_or_starts(self):
        self.assert_refused("missing")

    def test_absent_list_never_syncs_or_starts(self):
        self.assert_refused("absent")

    def assert_refused(self, mode):
        job, events = self.execute(mode)
        self.assertEqual(job["state"], "needs_attention", job)
        self.assertEqual(job["completed"], [])
        self.assertEqual([e["action"] for e in events], ["emulator"])

    def test_partial_sync_does_not_start(self):
        job, events = self.execute("short_sync")
        self.assertEqual(job["state"], "failed", job)
        self.assertEqual([e["action"] for e in events], ["emulator", "sync"])

    def test_unverified_switch_does_not_run_daily(self):
        job, events = self.execute("unverified")
        self.assertEqual(job["state"], "failed", job)
        self.assertEqual([e["mode"] for e in events if e["action"] == "start"], ["switch"])

    def test_stale_receipt_does_not_run_daily(self):
        job, events = self.execute("stale_receipt")
        self.assertEqual(job["state"], "failed", job)
        self.assertEqual([e["mode"] for e in events if e["action"] == "start"], ["switch"])

    def test_current_does_not_query_or_switch_accounts(self):
        job, events = self.execute(scope="current")
        self.assertEqual(job["state"], "completed", job)
        self.assertEqual([e["action"] for e in events], ["emulator", "start"])
        self.assertEqual(events[-1]["mode"], "daily")
        self.assertFalse(any("uiautomator" in a for a in self.log("adb")))


if __name__ == "__main__":
    unittest.main()
