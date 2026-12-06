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
ONE_FIGHT = {"Fight.StagePlan":["1-7"], "Fight.EnableTimesLimit":True, "Fight.TimesLimit":1, "Fight.Series":1,
             "Fight.UseStone":False, "Fight.UseMedicine":False, "Fight.UseExpiringMedicine":False,
             "Fight.UseExpireMedicineForActivity":False, "Fight.UseCustomAnnihilation":False,
             "Fight.EnableTargetDrop":False, "Fight.UseWeeklySchedule":False, "Fight.UseOptionalStage":False}
GUI = r'''
import base64, json, os, struct, time, zlib
from pathlib import Path
root = Path(os.environ["MAA_BRIDGE_DIR"])
mode = os.environ["FIXTURE_MODE"]
address = "127.0.0.1:19999"
adb = root / ("adb.exe" if os.name == "nt" else "adb")
pid = os.getpid()
run = {}
seen = set()
switches = 0
detected = False
connected = False
def chunk(kind, data):
    return struct.pack(">I",len(data))+kind+data+struct.pack(">I",zlib.crc32(kind+data))
png = (b"\x89PNG\r\n\x1a\n" + chunk(b"IHDR",struct.pack(">IIBBBBB",1280,720,8,2,0,0,0))
       + chunk(b"IDAT",zlib.compress(bytes(720*(1+1280*3)))) + chunk(b"IEND",b""))
while not (root/"quit").exists():
    for path in root.glob("request-*.json"):
        if path.name in seen: continue
        try:
            request=json.loads(path.read_text(encoding="utf-8"))
        except (FileNotFoundError, PermissionError):
            # Another client may already be deleting an answered status request on Windows.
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
            detect_once = mode in ("detect", "detect_address")
            pending = detect_once and not detected
            response.update(platform="windows",pid=pid,client="Official",profile="test",connection="adb",
                mumu_capture={"connected": connected if mode=="virtual" else True},
                address="" if pending and mode=="detect_address" else address,
                adb="" if pending and mode=="detect" else str(adb),auto_detect=False,
                detect_once=detect_once,maa_dir=str(root/"gui"),
                emulator="fake",logs=[],hazards=[],idle=True,run=run,tasks=[
                {"type":"StartUp","enabled":True,"settings":{"AccountSwitchEnabled":True,"AccountName":"old"}},
                {"type":"Award","enabled":True,"settings":{"Award":True,"Mail":False,"FreeGacha":False}},
                {"type":"Fight","enabled":False,"settings":{"UseStone":True,"UseMedicine":True,
                    "UseExpiringMedicine":True,"UseExpireMedicineForActivity":True,"UseCustomAnnihilation":True,
                    "StagePlan":["CE-6"],"Series":6,"EnableTimesLimit":False,
                    "TimesLimit":9,"EnableTargetDrop":True,"UseWeeklySchedule":True,"UseOptionalStage":True}}])
        elif action=="emulator":
            (root/"booted").touch()
        elif action=="detect":
            assert (root/"booted").exists()
            detected=True
        elif action=="capture_connect":
            assert mode=="virtual" and not connected and request["address"]==address and request["client"]=="Official"
            assert (root/"launched").exists()
            connected=True
            response.update(pid=pid,address=address,client="Official")
        elif action=="capture_frame":
            assert request["address"]==address and request["client"]=="Official"
            if mode=="virtual":
                assert connected
                response.update(pid=pid,address=address,client="Official",width=1280,height=720,
                                png=base64.b64encode(png).decode("ascii"))
            else:
                response.update(ok=False,error="mock missing game frame")
        elif action=="sync":
            assert (root/"launched").exists()
            response["count"]=len(request["accounts"]) - (1 if mode=="short_sync" else 0)
        elif action=="start":
            kind=request["mode"]
            assert kind in ["switch","remaining","daily","task"]
            run={"id":key,"state":"completed","evidence":["StartUp completed" if kind=="switch" else "Award completed"]}
            if kind=="task":
                assert request["task"]=="Fight"
                run["evidence"]=["Fight:Completed"]
            if kind=="switch":
                switches+=1
                path=root/"gui"/"debug"/"asst.log"
                path.parent.mkdir(exist_ok=True)
                prefix=f"[2026-01-02 12:00:00.123][INF][Px{pid}][Tx1] "
                with path.open("a", encoding="utf-8") as log:
                    print(prefix+"asst::Assistant::append_task StartUp",json.dumps(dict(account_name=request["account"],client_type="Official")),file=log)
                    def emit(event, **fields):
                        print(prefix+"Assistant::append_callback |",event,json.dumps(dict(taskchain="StartUp",**fields)),file=log)
                    emit("TaskChainStart",taskid=switches)
                    emit("SubTaskStart",taskid=0,subtask="AccountSwitchTask")
                    observed="123****9999" if mode=="wrong_login" else request["account"]
                    emit("SubTaskExtraInfo",taskid=0,subtask="AccountSwitchTask",what="AccountSwitch",details=dict(account_name=observed))
                    emit("SubTaskCompleted",taskid=0,subtask="AccountSwitchTask")
                    emit("SubTaskCompleted",taskid=0,subtask="ProcessTask",details=dict(task="Home"))
                    emit("TaskChainCompleted",taskid=switches)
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
    elif args==["shell","dumpsys","window","displays"]:
        current=package if (root/"launched").exists() else "com.android.launcher"
        if mode=="virtual":
            print("  Display: mDisplayId=0\n    cur=1920x1080\n  mCurrentFocus=Window{a u0 launcher/.Home}")
            print("  Display: mDisplayId=3 (organized)\n    cur=1920x1080")
        else:
            print("  Display: mDisplayId=0\n    cur=1280x720")
        print("  mCurrentFocus=Window{b003 u0 "+current+"/.MainActivity}")
    elif args==["shell","dumpsys","window","windows"]:
        current=package if (root/"launched").exists() else "com.android.launcher"
        print("mCurrentFocus=Window{b003 u0 "+current+"/.MainActivity}")
    elif args==["shell","pm","path",package]:
        print("package:/data/app/fake.apk")
    elif args==["shell","am","start","-a","android.intent.action.MAIN","-c","android.intent.category.LAUNCHER","-p",package]:
        (root/"launched").touch()
    elif args==["shell","input","-d","3","tap","1200","1020"] and mode=="virtual":
        (root/"expanded").touch()
    elif args[:5]==["shell","input","-d","3","swipe"] and mode=="virtual":
        assert (root/"expanded").exists()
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


# Both the CLI and its detached worker load this test-only shim via PYTHONPATH.
SHARED_PATH_SHIM = r'''
import os, sys, types
from pathlib import Path
import maa_app_path

# Process-local injection only. Never read or change the player's persisted
# MAA location while exercising the CLI or its detached child.
fixture = Path(os.environ["MAA_BRIDGE_DIR"])
maa_app_path.get_app_path = lambda: fixture / "gui" / "MAA.exe"
# Do not inspect or update the installation under test. The managed
# installation lifecycle has its own coverage outside this GUI fixture.
runtime_entry=types.ModuleType("maa_runtime_entry")
runtime_entry.prepare_cli=lambda: None
sys.modules["maa_runtime_entry"]=runtime_entry
if os.getenv("FIXTURE_MODE")=="virtual":
    import accounts
    # Stub only the host OCR/template detector. The CLI reads real PNG bytes
    # across the mailbox and uses the usual account/navigation decision logic.
    def fixture_vision(frame, maa_dir, client):
        assert frame[:8]==b"\x89PNG\r\n\x1a\n"
        data={"hits":{"AccountManager":[800,680]}}
        if (fixture/"expanded").exists():
            data={"hits":{"AccountManagerTrashButton":[811,401,811,460]},
                  "lines":[{"words":[{"x":600,"y":y,"text":name}]} for y,name in
                           [(401,"123****1001"),(460,"123****1002")]]}
        return accounts._visual_page(data,client,1280,720)
    accounts._vision=fixture_vision
if os.getenv("COUNT_FIXTURE_UPDATE_CHECKS"):
    import maa_updates
    real_check = maa_updates.check_updates
    def count_check(*args, **kwargs):
        with (fixture/"update-checks").open("a",encoding="utf-8") as f:
            print("checked", file=f)
        return real_check(*args, **kwargs)
    maa_updates.check_updates = count_check
'''

# Windows cannot execute a shebang. Redirect only our temporary adb.exe.
WINDOWS_SHIM = r'''
import os, subprocess, sys
from pathlib import Path

root = Path(os.environ["MAA_BRIDGE_DIR"])
real_run = subprocess.run

def run(args, **kwargs):
    if isinstance(args, (list, tuple)) and args and Path(args[0]) == root / "adb.exe":
        command = list(args[1:])
        # Each invocation is still a process. A detached worker has no console
        # for these short-lived helpers to inherit; none of them need one.
        kwargs["creationflags"] = kwargs.get("creationflags", 0) | subprocess.CREATE_NO_WINDOW
        result = real_run([sys.executable, "-I", "-S", "-B", "-X", "utf8", str(root / "fake_adb.py"), *command], **kwargs)
        expected = command == ["-s", "127.0.0.1:19999", "exec-out", "screencap", "-p"] and result.returncode == 1
        if result.returncode and not expected and not result.stderr:
            raise RuntimeError(f"fake adb {command!r} exited with {result.returncode:#x}; empty stderr")
        return result
    return real_run(args, **kwargs)

subprocess.run = run
'''


class WorkflowTest(unittest.TestCase):
    def setUp(self):
        temp = tempfile.TemporaryDirectory(prefix="maa gui workflow ")
        self.addCleanup(temp.cleanup)
        self.folder = Path(temp.name)
        self.env = {**os.environ, "MAA_BRIDGE_DIR": str(self.folder), "MAA_GUI_EXE": "",
                    "PYTHONDONTWRITEBYTECODE": "1", "PYTHONUTF8": "1", "PYTHONIOENCODING": "utf-8"}
        self.env["PATH"] = str(self.folder) + os.pathsep + self.env.get("PATH", "")
        self.env["PYTHONPATH"] = os.pathsep.join((str(self.folder),str(CLI.parent)))
        (self.folder/"sitecustomize.py").write_text(
            SHARED_PATH_SHIM + (WINDOWS_SHIM if os.name=="nt" else ""), encoding="utf-8")
        (self.folder/"gui").mkdir()
        for name in ("MAA.exe","MAA.dll"):
            (self.folder/"gui"/name).touch()
        if os.name == "nt":
            (self.folder / "adb.exe").touch()  # Resolved by shutil.which in the CLI.
            (self.folder / "fake_adb.py").write_text(ADB, encoding="utf-8")
        else:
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
                              env=self.env, cwd=CLI.parent, capture_output=True, timeout=30, encoding="utf-8")
        self.assertEqual(proc.returncode, 0, (proc.stdout, proc.stderr))
        return json.loads(proc.stdout)

    def log(self, name):
        path = self.folder / (name + ".jsonl")
        return [json.loads(line) for line in path.read_text(encoding="utf-8").splitlines()] if path.exists() else []

    def execute(self, mode="success", scope="all", **options):
        self.open_gui(mode)
        result = self.call("start", {"scope": scope, **options})
        self.assertEqual(result["state"], "queued")
        self.assertEqual(result["updates"], {"program": "unknown", "resources": "unknown"})
        deadline = time.monotonic() + 45
        while time.monotonic() < deadline:
            self.assertIsNone(self.gui.poll(), "GUI stub terminated")
            current = self.call("status")
            job = current["workflow"]
            self.assertEqual(job["id"], result["id"])
            self.assertEqual(job["updates"],result["updates"])
            if job["state"] in ("completed", "failed", "needs_attention", "stopped"):
                return job, self.log("gui")
            time.sleep(.1)
        self.fail("workflow did not finish: " + repr(job))

    def test_all_accounts_boot_discover_sync_switch_and_run(self):
        self.env["COUNT_FIXTURE_UPDATE_CHECKS"]="1"
        job, events = self.execute()
        self.assertEqual((self.folder/"update-checks").read_text().splitlines(),["checked"])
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

    def test_two_accounts_one_fight_each_without_sync_or_daily(self):
        job,events=self.execute(task="Fight",expected_accounts=ACCOUNTS[:2][::-1],overrides=ONE_FIGHT)
        self.assertEqual(job["state"],"completed",job)
        self.assertEqual(job["completed"],[1,2])
        self.assertEqual([e["action"] for e in events],["emulator"]+["start"]*4)
        self.assertEqual([(e["mode"],e.get("account"),e.get("task"),e.get("overrides")) for e in events[1:]],
                         [(mode,name,task,overrides) for n in ACCOUNTS[:2] for mode,name,task,overrides in
                          [("switch",n,None,None),("task",None,"Fight",ONE_FIGHT)]])
        self.assertEqual([(r["index"],r.get("task")) for r in job["receipts"]],
                         [(1,None),(1,"Fight"),(2,None),(2,"Fight")])
        self.assertNotIn(ACCOUNTS[0],json.dumps(job))

    def test_changed_roster_never_switches_or_starts(self):
        job,events=self.execute(task="Fight",expected_accounts=[ACCOUNTS[0],ACCOUNTS[2]],overrides=ONE_FIGHT)
        self.assertEqual(job["state"],"needs_attention")
        self.assertEqual(job["completed"],[])
        self.assertEqual([e["action"] for e in events],["emulator"])

    def test_completed_startup_with_wrong_account_never_starts_fight(self):
        job,events=self.execute("wrong_login",task="Fight",expected_accounts=ACCOUNTS[:2],overrides=ONE_FIGHT)
        self.assertEqual(job["state"],"failed",job)
        self.assertEqual(job["completed"],[])
        self.assertEqual([e["mode"] for e in events if e["action"]=="start"],["switch"])
        self.assertNotIn("123****9999",json.dumps(job))

    def test_virtual_display_core_frames_drive_all_accounts(self):
        job, events = self.execute("virtual")
        self.assertEqual(job["state"], "completed", job)
        self.assertEqual(job["completed"], [1, 2])
        actions=[e["action"] for e in events]
        self.assertEqual(actions.count("capture_connect"), 1)
        self.assertGreaterEqual(actions.count("capture_frame"), 3)
        self.assertEqual([e["accounts"] for e in events if e["action"]=="sync"], [ACCOUNTS[:2]])
        self.assertEqual([(e["mode"],e.get("account")) for e in events if e["action"]=="start"],
                         [("switch",ACCOUNTS[0]),("remaining",None),("switch",ACCOUNTS[1]),("remaining",None)])
        adb=self.log("adb")
        self.assertFalse(any("screencap" in a or "uiautomator" in a for a in adb))
        self.assertEqual([a[4:7] for a in adb if "input" in a], [["-d","3","tap"]]+[["-d","3","swipe"]]*4)

    def test_first_detection_updates_target_and_runs_daily_once(self):
        job, events = self.execute("detect_address", scope="current")
        self.assertEqual(job["state"], "completed", job)
        self.assertEqual(job["target"][-1], "127.0.0.1:19999")
        self.assertEqual(job["completed"], [1])
        self.assertEqual([e["action"] for e in events], ["emulator", "detect", "start"])
        self.assertEqual(events[-1]["mode"], "daily")

    def test_second_switch_failure_stops_before_tasks_and_third_login(self):
        job, events = self.execute("switch_failure")
        self.assertEqual(job["state"], "failed", job)
        self.assertEqual(job["completed"], [1])
        self.assertEqual(events[1]["accounts"], ACCOUNTS)
        self.assertEqual([e["mode"] for e in events if e["action"] == "start"], ["switch", "remaining", "switch"])
        self.assertIn("AccountSwitch", job["error"])
        # A separate CLI process can collect the detached worker's failure
        # even though no MCP session was connected while it ran.
        alerts = self.call("wait_event", {"workflow_id": job["id"], "after": 0, "timeout": 3})
        self.assertEqual([event["kind"] for event in alerts["events"]], ["task_failed"], alerts)
        failure = alerts["events"][0]
        self.assertEqual(failure["receipt_id"], job["failed_receipt"])
        self.assertEqual(failure["workflow_id"], job["id"])
        self.assertIn("maa_diagnose", failure["actions"])
        self.assertFalse(any(name in json.dumps(failure) for name in ACCOUNTS))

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
        self.assertEqual([e["action"] for e in events if e["action"]!="capture_frame"], ["emulator"])
        self.assertFalse(any("screencap" in a for a in self.log("adb")))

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
