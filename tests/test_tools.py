"""Protocol and policy tests. Never opens an actual GUI or emulator."""
import json
from concurrent.futures import ThreadPoolExecutor
from contextlib import nullcontext
import errno
import os
from pathlib import Path
import subprocess
import sys
import tempfile
from threading import Barrier, Event
import unittest
from unittest.mock import Mock, patch

SCRIPTS=Path(__file__).resolve().parents[1]/"maa-arknights-assistant/scripts"
sys.path.insert(0,str(SCRIPTS))
import maa_agent as agent


class Tools(unittest.TestCase):
    def test_doctor_denied_before_request_does_not_probe_or_repair(self):
        with patch.object(agent,"get_app_path",return_value=None), \
             patch.object(agent,"atomic",side_effect=PermissionError("private mailbox")) as write, \
             patch.object(agent,"current",side_effect=AssertionError("read after denial")), \
             patch.object(agent,"launch_app") as launch:
            result=agent.dispatch("doctor",{})
        self.assertEqual(result,agent.doctor_denied())
        self.assertFalse(result["ok"])
        self.assertIsNone(result["connected"])
        self.assertEqual((result["reason"],result["live_bridge"]),("permission_denied","unverified"))
        self.assertNotIn("private mailbox",json.dumps(result))
        self.assertNotIn("help",result)
        write.assert_called_once()
        launch.assert_not_called()

    def test_cleanup_denied_does_not_change_the_receipt_or_timeout(self):
        with patch.object(agent, "atomic"), patch.object(Path, "unlink", side_effect=PermissionError("cleanup")) as cleanup:
            with self.assertRaises(TimeoutError):
                agent.rpc("status", timeout=0)
            with patch.object(agent, "read", return_value={"ok": True}):
                self.assertTrue(agent.rpc("status")["ok"])
            self.assertEqual(cleanup.call_count, 4)

    def test_windows_receipt_distinguishes_denial_from_timeout_and_temporary_lock(self):
        denied=PermissionError("receipt")
        denied.winerror=5
        for replies, error in (([denied,denied],PermissionError),([None,None],TimeoutError),
                               ([denied,None],TimeoutError),([denied,{"ok":True}],None)):
            with self.subTest(replies=replies), tempfile.TemporaryDirectory() as d, \
                 patch.object(agent,"DIR",Path(d)), patch.object(sys,"platform","win32"), \
                 patch.object(agent,"atomic") as write, patch.object(agent,"read",side_effect=replies) as read, \
                 patch.object(agent.time,"time",side_effect=[0,0,.05,.2]), patch.object(agent.time,"sleep"):
                if error:
                    with self.assertRaises(error):
                        agent.rpc("status",timeout=.2)
                else:
                    self.assertTrue(agent.rpc("status",timeout=.2)["ok"])
                write.assert_called_once()
                self.assertEqual(read.call_count,2)
                self.assertEqual(read.call_args_list[0],read.call_args_list[1])

    def test_managed_doctor_denied_execution_lock_is_json_and_exits(self):
        program = """import runpy,sys
from unittest.mock import patch
sys.path.insert(0,sys.argv[1])
sys.argv=[sys.argv[1]+'/maa_agent.py','doctor']
with patch('maa_runtime_entry.prepare_cli',side_effect=PermissionError('private lock')):
    runpy.run_path(sys.argv[0],run_name='__main__')
"""
        proc=subprocess.run([sys.executable,"-B","-c",program,str(SCRIPTS)],capture_output=True,timeout=8)
        self.assertEqual(proc.returncode,1)
        self.assertEqual(json.loads(proc.stdout),agent.doctor_denied())
        self.assertEqual(proc.stderr,b"")

    def test_all_fight_plan_checks_only_selected_task_and_preserves_targets(self):
        s={"platform":"windows","client":"Official","idle":True,"address":"127.0.0.1:16384","connection":"adb",
           "tasks":[{"type":"StartUp","enabled":False,"settings":{}},
                    {"type":"Award","enabled":True,"settings":{"FreeGacha":True}},
                    {"type":"Fight","enabled":False,"settings":{"UseMedicine":True,"UseStone":True,
                       "UseExpiringMedicine":True,"UseExpireMedicineForActivity":True,
                       "EnableTimesLimit":False,"TimesLimit":20,"Series":6}}]}
        p={"scope":"all","task":"Fight","expected_accounts":["123****1001","123****1002"]}
        self.assertEqual(agent.plan(s,p)["missing_allow"],["medicine","stone"])
        with self.assertRaises(ValueError):
            agent.safe_plan(s,p)
        overrides={"Fight."+k:v for k,v in dict(UseMedicine=False,UseStone=False,UseExpiringMedicine=False,
                                                EnableTimesLimit=True,TimesLimit=1,Series=1).items()}
        self.assertEqual(agent.plan(s,dict(p,overrides=overrides))["missing_allow"],["medicine"])
        overrides["Fight.UseExpireMedicineForActivity"]=False
        plan=agent.safe_plan(s,dict(p,overrides=overrides))
        self.assertEqual(plan["expected_count"],2)
        self.assertFalse(plan["sync"])
        with self.assertRaisesRegex(ValueError,"固定设备"):
            agent.plan(dict(s,detect_once=True),dict(p,overrides=overrides))
        self.assertEqual([r["type"] for r in plan["tasks"]],["Fight"])
        self.assertEqual(plan["tasks"][0]["settings"]["TimesLimit"],1)
        self.assertEqual(s["tasks"][2]["settings"]["TimesLimit"],20)
        self.assertNotIn("123****1001",json.dumps(plan))
        with self.assertRaisesRegex(ValueError,"仅支持 Windows"):
            agent.plan(dict(s,platform="macos"),p)
        old=dict(s,tasks=[*s["tasks"][:2],dict(s["tasks"][2],settings=dict(UseMedicine=False,UseStone=False))])
        with self.assertRaisesRegex(ValueError,"活动临期药"):
            agent.plan(old,p)
        many=agent.safe_plan(s,dict(p,overrides={**overrides,"Fight.TimesLimit":3}))
        self.assertEqual(many["tasks"][0]["settings"]["TimesLimit"],3)
        for bad in (dict(scope="current"),dict(task="Award"),dict(task="StartUp"),
                    dict(expected_accounts=[]),dict(expected_accounts=["123****1001"]*2)):
            with self.subTest(bad=bad),self.assertRaises(ValueError):
                agent.plan(s,dict(p,**bad))

    def test_shared_app_must_match_bridge_on_windows(self):
        with tempfile.TemporaryDirectory() as d:
            folder=Path(d).resolve()
            for platform,app,actual in [("windows",folder/"MAA.exe",folder)]:
                s={"platform":platform,"maa_dir":str(actual)}
                self.assertIs(agent.verified_app(s,app),s)
                for wrong in (dict(s,maa_dir=str(folder/"other")),dict(s,maa_dir=""),dict(s,maa_dir="relative")):
                    with self.subTest(platform=platform), patch.object(agent,"get_app_path",return_value=app), \
                         patch.object(agent,"rpc",return_value=wrong) as rpc, patch.object(agent,"launch_app") as launch:
                        with self.assertRaisesRegex(ValueError,"MAA_SKILL_APP_PATH"):
                            agent.connected(True)
                        launch.assert_not_called()
                        rpc.assert_called_once_with("status",timeout=2)

    def test_offline_launch_prefers_registration_and_checks_for_running_gui(self):
        with tempfile.TemporaryDirectory() as d:
            app=Path(d)/"registered"/"MAA.exe"
            with patch.dict(os.environ,{"MAA_GUI_EXE":str(Path(d)/"old"/"MAA.exe")}), \
                 patch.object(agent,"get_app_path",return_value=app), patch.object(agent,"HOME",Path(d)), \
                 patch.object(agent,"rpc",side_effect=TimeoutError), patch.object(agent,"gui_running") as running, \
                 patch.object(agent,"launch_app",return_value="launched") as launch:
                running.return_value=True
                with self.assertRaisesRegex(ValueError,"第二个实例"):
                    agent.connected(True)
                launch.assert_not_called()
                running.return_value=False
                self.assertEqual(agent.connected(True),"launched")
                launch.assert_called_once_with(app.resolve(),app)

    def test_updates_offline_uses_registration_without_launching(self):
        with tempfile.TemporaryDirectory() as d:
            app=Path(d)/"MAA.exe"
            states={"program":"unknown","resources":"latest"}
            with patch.object(agent,"get_app_path",return_value=app), patch.object(agent,"DIR",Path(d)), \
                 patch.object(agent,"rpc",side_effect=TimeoutError), patch.object(agent,"launch_app") as launch, \
                 patch.object(agent,"check_updates",return_value=states) as check:
                self.assertEqual(agent.dispatch("updates",{}),{"ok":True,"updates":states})
                check.assert_called_once_with({"platform":"windows","maa_dir":str(app.parent)},cache_dir=Path(d))
                launch.assert_not_called()

    def test_lock_preserves_empty_and_legacy_files(self):
        with tempfile.TemporaryDirectory() as d:
            path=Path(d)/"workflow.lock"
            with agent.file_lock(path):
                self.assertEqual(path.stat().st_size,0)
            self.assertEqual(path.read_bytes(),b"")
            path.write_bytes(b"0")
            with agent.file_lock(path):
                self.assertEqual(path.stat().st_size,1)
            self.assertEqual(path.read_bytes(),b"0")
            with patch.object(Path,"open",side_effect=PermissionError("denied")), self.assertRaises(PermissionError):
                with agent.file_lock(path):
                    self.fail("access denied must not enter the critical section")

    @unittest.skipUnless(os.name=="nt","Windows byte-range lock")
    def test_windows_empty_launch_lock_waits_without_writing(self):
        import msvcrt
        locking=msvcrt.locking
        waiting=Event()
        entered=Event()
        def observe(fd,mode,size):
            self.assertEqual((mode,size),(msvcrt.LK_LOCK,1))
            self.assertEqual(os.lseek(fd,0,os.SEEK_CUR),0)
            waiting.set()
            locking(fd,mode,size)
        def acquire():
            with agent.file_lock(path):
                entered.set()
        with tempfile.TemporaryDirectory() as d, ThreadPoolExecutor(max_workers=1) as pool:
            path=Path(d)/"launch.lock"
            with patch.object(msvcrt,"locking",side_effect=observe):
                with path.open("w+b") as owner:
                    locking(owner.fileno(),msvcrt.LK_NBLCK,1)
                    pending=pool.submit(acquire)
                    if not waiting.wait(3):
                        pending.result(timeout=1)  # Surface a premature write failure.
                        self.fail("the contender never waited for the lock")
                    self.assertFalse(entered.is_set())
                pending.result(timeout=5)
            self.assertTrue(entered.is_set())
            self.assertEqual(path.stat().st_size,0)

    def test_concurrent_agent_launches_reuse_one_gui(self):
        with tempfile.TemporaryDirectory() as d:
            app=Path(d)/"MAA.exe"
            gui={"platform":"windows","maa_dir":d,"pid":456}
            initial_requests=Barrier(2)
            running=Event()
            def status(action,timeout):
                self.assertEqual(action,"status")
                if timeout==2:
                    initial_requests.wait(timeout=3)
                    raise TimeoutError
                if not running.is_set():
                    raise TimeoutError
                return gui
            def start(path,shared):
                self.assertEqual(path,shared)
                running.set()
                return gui
            with patch.object(agent,"HOME",Path(d)), patch.object(agent,"get_app_path",return_value=app), \
                 patch.object(agent,"rpc",side_effect=status), patch.object(agent,"gui_running",side_effect=running.is_set), \
                 patch.object(agent,"launch_app",side_effect=start) as launch, ThreadPoolExecutor(max_workers=2) as pool:
                futures=[pool.submit(agent.connected,True) for _ in range(2)]
                self.assertEqual([f.result(timeout=8) for f in futures],[gui,gui])
                launch.assert_called_once_with(app.resolve(),app)

    def test_update_gate_only_blocks_recent_in_progress(self):
        s={"idle":True,"platform":"windows","maa_dir":"unused","client":"Official","pid":1,"tasks":[
            {"type":"Award","enabled":True,"settings":{}}]}
        for program,resource,blocked in [("in_progress","latest",True),("latest","in_progress",True),
                                         ("available","failed",False),("unknown","unknown",False)]:
            states={"program":program,"resources":resource}
            with self.subTest(states=states),tempfile.TemporaryDirectory() as d, \
                 patch.object(agent,"DIR",Path(d)), patch.object(agent,"JOB",Path(d)/"workflow.json"), \
                 patch.object(agent,"connected",return_value=s), patch.object(agent,"check_updates",return_value=states) as check, \
                 patch.object(agent.sp,"Popen") as worker:
                result=agent.submit({"task":"Award"})
                self.assertEqual(result["updates"],states)
                self.assertEqual(result["ok"],not blocked)
                check.assert_called_once_with(s,cache_dir=Path(d))
                if blocked:
                    self.assertEqual(result["state"],"update_in_progress")
                    self.assertFalse(agent.JOB.exists())
                    worker.assert_not_called()
                else:
                    self.assertEqual(agent.current()["updates"],states)
                    worker.assert_called_once()

    def test_stop_rejects_another_app_without_cancelling_local_job(self):
        with tempfile.TemporaryDirectory() as d, patch.object(agent,"DIR",Path(d)),patch.object(agent,"JOB",Path(d)/"workflow.json"):
            job={"id":"a"*32,"state":"task"}
            agent.atomic(agent.JOB,job)
            with patch.object(agent,"connected",side_effect=ValueError("MAA 不一致")), patch.object(agent,"rpc") as rpc:
                with self.assertRaises(ValueError):
                    agent.dispatch("stop",{})
                self.assertFalse(agent.stop_path(job).exists())
                rpc.assert_not_called()
            with patch.object(agent,"connected",side_effect=TimeoutError):
                with self.assertRaises(TimeoutError):
                    agent.dispatch("stop",{})
                self.assertTrue(agent.stop_path(job).exists())

    def test_windows_workflow_read_does_not_repeat_gui_request(self):
        for code in (None,32,33):
            busy=PermissionError(errno.EACCES,"in use")
            if code is not None:
                busy.winerror=code
            with self.subTest(code=code), patch.object(sys,"platform","win32"), \
                 patch.object(agent,"connected",return_value={"idle":False}) as gui, \
                 patch.object(agent,"rpc") as send, patch.object(agent.time,"sleep") as wait, \
                 patch.object(Path,"read_text",autospec=True,side_effect=[busy,'{"state":"task"}']) as read:
                self.assertEqual(agent.dispatch("status",{})["workflow"],{"state":"task"})
                gui.assert_called_once()
                send.assert_not_called()
                self.assertEqual([c.args[0] for c in read.call_args_list],[agent.JOB,agent.JOB])
                wait.assert_called_once()

    def test_windows_workflow_busy_or_removed_cannot_mean_idle(self):
        busy=PermissionError(errno.EACCES,"in use")
        for faults,attempts in (([busy]*5,5),([busy,FileNotFoundError()],2)):
            with self.subTest(attempts=attempts), patch.object(sys,"platform","win32"), \
                 patch.object(Path,"read_text",side_effect=faults) as read, patch.object(agent.time,"sleep") as wait:
                with self.assertRaises(PermissionError) as caught:
                    agent.active()
                self.assertIs(caught.exception,busy)
                self.assertEqual(read.call_count,attempts)
                self.assertEqual([c.args[0] for c in wait.call_args_list],[.01,.02,.04,.08][:attempts-1])

    def test_windows_workflow_other_errors_do_not_retry(self):
        denied=PermissionError(errno.EACCES,"denied")
        denied.winerror=5
        cases=[("win32",denied,PermissionError),("win32",PermissionError("policy"),PermissionError),
               ("other",PermissionError(errno.EACCES,"denied"),PermissionError),
               ("win32","{",json.JSONDecodeError),("win32","null",ValueError),
               ("win32","{}",ValueError),("win32",'{"state":"future"}',ValueError)]
        for platform,fault,expected in cases:
            with self.subTest(fault=fault), patch.object(sys,"platform",platform), \
                 patch.object(Path,"read_text",side_effect=[fault]) as read, patch.object(agent.time,"sleep") as wait:
                with self.assertRaises(expected):
                    agent.current()
                read.assert_called_once()
                wait.assert_not_called()
        with patch.object(Path,"read_text",side_effect=FileNotFoundError):
            self.assertEqual(agent.current(),{"state":"idle"})

    @unittest.skipUnless(sys.platform=="win32","requires Windows byte-range locking")
    def test_windows_workflow_recovers_after_real_lock_released(self):
        import msvcrt
        with tempfile.TemporaryDirectory() as folder:
            path=Path(folder)/"workflow.json"
            agent.atomic(path,{"state":"switch"})
            with path.open("r+b") as held, patch.object(agent.time,"sleep",side_effect=lambda _:held.close()) as wait:
                msvcrt.locking(held.fileno(),msvcrt.LK_NBLCK,1)
                self.assertEqual(agent.read_workflow(path),{"state":"switch"})
                wait.assert_called_once_with(.01)

    def test_atomic_replace_retries_only_windows_contention(self):
        with tempfile.TemporaryDirectory() as d:
            path=Path(d)/"workflow.json"
            real_replace=os.replace
            for code in (5,32,33):
                blocked=PermissionError("destination is in use")
                blocked.winerror=code
                calls=[]
                def replace(src,dest):
                    calls.append(src)
                    if len(calls)==1:
                        raise blocked
                    real_replace(src,dest)
                with self.subTest(code=code), patch.object(sys,"platform","win32"), \
                     patch.object(os,"replace",side_effect=replace), patch.object(agent.time,"sleep") as sleep:
                    agent.atomic(path,{"value":code})
                    self.assertEqual(agent.read(path),{"value":code})
                    self.assertEqual(len(calls),2)
                    self.assertEqual(calls[0],calls[1])
                    sleep.assert_called_once()

    def test_atomic_failure_preserves_old_value_and_removes_temp(self):
        with tempfile.TemporaryDirectory() as d:
            path=Path(d)/"workflow.json"
            agent.atomic(path,"previous")
            for code,attempts in [(32,8),(112,1)]:
                fault=OSError("replace failed")
                fault.winerror=code
                with self.subTest(code=code), patch.object(sys,"platform","win32"), \
                     patch.object(os,"replace",side_effect=fault) as replace, patch.object(agent.time,"sleep") as sleep:
                    with self.assertRaises(OSError):
                        agent.atomic(path,"new")
                    self.assertEqual(replace.call_count,attempts)
                    self.assertEqual(sleep.call_count,attempts-1)
                self.assertEqual(agent.read(path),"previous")
                self.assertEqual(list(Path(d).iterdir()),[path])

    @unittest.skipUnless(sys.platform=="win32","requires Windows file sharing semantics")
    def test_atomic_replaces_after_windows_reader_closes(self):
        with tempfile.TemporaryDirectory() as d:
            path=Path(d)/"workflow.json"
            agent.atomic(path,"previous")
            with path.open("rb") as reader, patch.object(agent.time,"sleep",side_effect=lambda _:reader.close()) as wait:
                agent.atomic(path,"new")
                wait.assert_called_once()
            self.assertEqual(agent.read(path),"new")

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
        self.assertEqual(init["serverInfo"]["title"],"AA#")
        self.assertEqual({t["name"] for t in tools["tools"]},{"maa_"+a for a in agent.ACTIONS})
        shutdown=next(t for t in tools["tools"] if t["name"]=="maa_shutdown")
        self.assertFalse(shutdown["annotations"]["readOnlyHint"])
        self.assertEqual(shutdown["inputSchema"]["required"],["pid"])
        self.assertIn("所有账号",reply["structuredContent"]["hits"][0]["section"])
        self.assertTrue(err["isError"] and extra["isError"])

    def test_detection_protects_target(self):
        s=dict(platform="windows",idle=True,pid=123,client="Official",address="127.0.0.1:8000",connection="adb",detect_once=True)
        with patch.object(agent,"rpc",side_effect=[{"ok":True},dict(s,address="127.0.0.1:9000")]):
            with self.assertRaisesRegex(ValueError,"另一设备"): agent.resolve_device(s)

    def test_shutdown_waits_for_the_original_process(self):
        s=dict(platform="windows",idle=True,pid=123)
        for finished in (True,False):
            with self.subTest(finished=finished), patch.object(sys,"platform","win32"), \
                 patch.object(agent,"lock",return_value=nullcontext()), patch.object(agent,"active",return_value=False), \
                 patch.object(agent,"connected",return_value=s) as connect, patch.object(agent,"rpc") as rpc:
                wait=Mock(return_value=finished)
                with patch.object(agent,"watch_windows_process",return_value=nullcontext(wait)) as watch:
                    result=agent.dispatch("shutdown",{"pid":123})
                connect.assert_called_once_with()
                watch.assert_called_once_with(123)
                rpc.assert_called_once_with("shutdown",pid=123)
                wait.assert_called_once_with(5000)
                self.assertEqual(result["ok"],finished)
                self.assertEqual(result["pid"],123)
                self.assertEqual(result["state"],"exited" if finished else "still_running")

    def test_shutdown_rejects_unsafe_targets_without_sending_close(self):
        s=dict(platform="windows",idle=True,pid=123)
        cases=[({},False,s,"win32"), ({"pid":True},False,s,"win32"),
               ({"pid":0},False,s,"win32"), ({"pid":123,"force":True},False,s,"win32"),
               ({"pid":123},True,s,"win32"), ({"pid":123},False,s,"darwin"),
               ({"pid":123},False,dict(s,platform="macos"),"win32"),
               ({"pid":124},False,s,"win32"), ({"pid":123},False,dict(s,idle=False),"win32")]
        for args,active,snapshot,platform in cases:
            with self.subTest(args=args,active=active,snapshot=snapshot,platform=platform), \
                 patch.object(sys,"platform",platform), patch.object(agent,"lock",return_value=nullcontext()), \
                 patch.object(agent,"active",return_value=active), patch.object(agent,"connected",return_value=snapshot), \
                 patch.object(agent,"watch_windows_process") as watch, patch.object(agent,"rpc") as rpc:
                with self.assertRaises(ValueError):
                    agent.dispatch("shutdown",args)
                watch.assert_not_called()
                rpc.assert_not_called()

    @unittest.skipUnless(sys.platform=="win32","requires Windows process handles")
    def test_wait_handle_observes_process_exit(self):
        with subprocess.Popen([sys.executable,"-c","input()"],stdin=subprocess.PIPE) as proc:
            try:
                with agent.watch_windows_process(proc.pid) as exited:
                    self.assertFalse(exited(0))
                    proc.communicate(b"\n",timeout=5)
                    self.assertTrue(exited(0))
            finally:
                if proc.poll() is None:
                    proc.terminate()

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
