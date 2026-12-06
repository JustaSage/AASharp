"""Exercise official WPF profile rotation without a GUI, ADB, OCR or player data."""
from contextlib import ExitStack, nullcontext
from copy import deepcopy
import json
from pathlib import Path
import sys
import tempfile
import time
import unittest
from unittest.mock import patch

sys.path.insert(0, str(Path(__file__).resolve().parents[1] / "maa-arknights-assistant/scripts"))
import maa_agent as agent


class ProfileWorkflowTest(unittest.TestCase):
    accounts = {"早班": "123****1001", "晚班": "123****1002"}
    request = {"scope": "profiles", "profiles": ["早班", "晚班"]}

    def setUp(self):
        ctx = ExitStack()
        self.addCleanup(ctx.close)
        self.root = Path(ctx.enter_context(tempfile.TemporaryDirectory()))
        self.current = "默认"
        self.pid = 3400
        self.run = {}
        self.history = []
        self.restarting = []
        self.after_switch = None
        self.on_start = None
        self.save_synced = True
        self.seq = 0
        def row(kind, **fields):
            return {"type":kind, "enabled":True, "settings":dict(IsEnable=True,**fields), "status":"Idle"}
        self.queues = {
            "默认": [row("Award")],
            "早班": [row("StartUp", AccountName=self.accounts["早班"], AccountSwitchEnabled=True), row("Award", Award=True)],
            "晚班": [row("StartUp", AccountName=self.accounts["晚班"], AccountSwitchEnabled=True),
                   row("Fight", StagePlan=["1-7"], UseStone=False, UseMedicine=False, UseExpireMedicineForActivity=False)],
        }
        self.executable=self.root/"gui"/"MAA.exe"
        self.executable.parent.mkdir()
        self.executable.touch()
        self.drift = {}
        ctx.enter_context(patch.object(agent,"DIR",self.root))
        ctx.enter_context(patch.object(agent,"JOB",self.root/"workflow.json"))
        ctx.enter_context(patch.object(agent,"get_app_path",return_value=self.executable))
        ctx.enter_context(patch.object(agent,"connected",side_effect=lambda *a,**kw:self.snapshot(self.current)))
        ctx.enter_context(patch.object(agent,"rpc",side_effect=self.rpc))
        ctx.enter_context(patch.object(agent,"watch_windows_process",return_value=nullcontext(lambda ms: True)))
        # Run the submitted worker synchronously in this temp directory.
        self.launch = ctx.enter_context(patch.object(agent.sp,"Popen"))
        self.ocr = ctx.enter_context(patch.object(agent,"scan",side_effect=AssertionError("profile rotation requested OCR")))
        self.emulator = ctx.enter_context(patch.object(agent,"emulator",return_value=("adb","127.0.0.1:16384")))
        self.clock = time.monotonic()
        ctx.enter_context(patch.object(agent.time,"sleep",side_effect=self.advance))
        ctx.enter_context(patch.object(agent.time,"monotonic",side_effect=lambda:self.clock))
        ctx.enter_context(patch.object(agent,"check_updates",return_value={"program":"unknown","resources":"unknown"}))

    def advance(self, seconds):
        self.clock += max(.1,seconds)

    def snapshot(self, name):
        value = {"platform":"windows","pid":self.pid,"idle":True,"profile":name, "maa_dir":str(self.executable.parent),
                 "client":"Official","address":"127.0.0.1:16384","connection":"adb","adb":"adb.exe",
                 "auto_detect":False,"detect_once":False,"emulator":"","logs":[],"hazards":[],
                 "tasks":deepcopy(self.queues[name]),"run":dict(self.run) if name==self.current else {}}
        value.update(self.drift.get(name,{}))
        return value

    def rpc(self, action, **kw):
        if action=="status":
            if self.restarting:
                observation=self.restarting.pop(0)
                if isinstance(observation,Exception):
                    raise observation
                return observation
            return self.snapshot(self.current)
        self.assertEqual(kw.get("pid"),self.pid, f"{action} used a PID from another GUI process")
        if action=="profiles":
            return {"ok":True,"pid":self.pid,"current":self.current,"profiles":[
                {"name":n,"snapshot":self.snapshot(n)} for n in self.queues]}
        self.seq += 1
        receipt = f"{self.seq:032x}"
        if action=="sync":
            self.assertEqual((kw["expected_profile"],kw["client"],kw["address"]),
                             (self.current,"Official","127.0.0.1:16384"))
            self.history.append(("sync",kw["accounts"]))
            if self.save_synced:
                for i,name in enumerate(kw["accounts"]):
                    tasks=deepcopy(self.queues[self.current])
                    wake=next(row for row in tasks if row["type"]=="StartUp")
                    wake["enabled"]=True
                    wake["settings"].update(IsEnable=True,AccountName=name,AccountSwitchEnabled=True)
                    self.queues[f"新建{i+1}"]=tasks
            return {"ok":True,"count":len(kw["accounts"])}
        if action=="switch_profile":
            self.assertEqual(kw["expected_profile"],self.current)
            destination=kw["profile"]
            self.history.append(("profile",destination))
            before=self.pid
            if destination==self.current:
                return {"ok":True,"id":receipt,"pid":before,"profile":destination,"state":"unchanged"}
            self.current=destination
            self.pid+=1
            self.run={}
            if self.after_switch:
                self.after_switch(destination)
            return {"ok":True,"id":receipt,"pid":before,"profile":destination,"state":"restart_requested"}
        if action=="start":
            mode=kw["mode"]
            self.assertIn(mode, ("switch","remaining"))
            if mode=="switch":
                self.assertEqual(kw["account"],self.queues[self.current][0]["settings"]["AccountName"])
                target=kw["account"]
                path=self.executable.parent/"debug"/"asst.log"
                path.parent.mkdir(exist_ok=True)
                prefix=f"[2026-01-02 12:00:00.123][INF][Px{self.pid}][Tx1] "
                with path.open("a",encoding="utf-8") as log:
                    print(prefix+"asst::Assistant::append_task StartUp",json.dumps(dict(account_name=target,client_type="Official")),file=log)
                    def emit(event, **fields):
                        print(prefix+"Assistant::append_callback |",event,json.dumps(dict(taskchain="StartUp",**fields)),file=log)
                    emit("TaskChainStart",taskid=1)
                    emit("SubTaskStart",taskid=0,subtask="AccountSwitchTask")
                    emit("SubTaskCompleted",taskid=0,subtask="ProcessTask",details=dict(task="AccountManagerLoginButton"))
                    emit("SubTaskCompleted",taskid=0,subtask="AccountSwitchTask")
                    emit("SubTaskCompleted",taskid=0,subtask="ProcessTask",details=dict(task="StartUp"))
                    emit("TaskChainCompleted",taskid=1)
            else:
                self.assertNotIn("account",kw)
                target=[r["type"] for r in self.queues[self.current] if r["enabled"] and r["type"]!="StartUp"]
            self.history.append((mode,self.current,target))
            self.run={"state":"completed","id":receipt,"evidence":[mode+":Completed"]}
            if self.on_start:
                self.on_start(mode)
            return {"ok":True,"id":receipt}
        self.fail(f"Unexpected GUI action {action!r}")

    def execute(self, request=None):
        submission=agent.dispatch("start",deepcopy(self.request if request is None else request))
        self.assertEqual(submission["state"],"queued",submission)
        self.launch.assert_called_once()
        agent.workflow(submission["id"])
        self.ocr.assert_not_called()
        return agent.current()

    def test_lists_and_plans_without_actions(self):
        listing=agent.dispatch("profiles",{})
        for name in self.queues:
            self.assertIn(name, json.dumps(listing,ensure_ascii=False))
        plan=agent.dispatch("plan",deepcopy(self.request))
        self.assertEqual([r["profile"] for r in plan["runs"]],["早班","晚班"])
        self.assertEqual(plan["missing_allow"],[])
        for account in self.accounts.values():
            self.assertNotIn(account,json.dumps([plan,listing]))
        self.assertEqual(self.history,[])
        self.ocr.assert_not_called()

    def test_rotates_native_profiles_runs_verified_wake_then_own_queue_and_restores(self):
        job=self.execute()
        self.assertEqual(job["state"],"completed",job)
        self.assertEqual(self.history,[
            ("profile","早班"),("switch","早班",self.accounts["早班"]),("remaining","早班",["Award"]),
            ("profile","晚班"),("switch","晚班",self.accounts["晚班"]),("remaining","晚班",["Fight"]),("profile","默认")])
        self.assertEqual(self.current,"默认")
        self.assertEqual(self.pid,3403)

    def test_only_wake_is_a_valid_profile(self):
        self.queues["早班"].pop()
        job=self.execute()
        self.assertEqual(job["state"],"completed",job)
        self.assertNotIn(("remaining","早班",[]),self.history)
        self.assertIn(("switch","早班",self.accounts["早班"]),self.history)

    def test_restarting_gui_can_go_offline_and_report_old_pid_before_new_one(self):
        old=self.snapshot("默认")
        def delayed(name):
            if name=="早班":
                self.restarting += [old, TimeoutError("fixture restart")]
        self.after_switch=delayed
        job=self.execute()
        self.assertEqual(job["state"],"completed",job)
        self.assertFalse(self.restarting)

    def test_another_install_answering_after_a_restart_cannot_start_tasks(self):
        def wrong_install(name):
            if name=="早班":
                self.restarting.append(dict(self.snapshot(name),maa_dir=str(self.root/"other")))
        self.after_switch=wrong_install
        job=self.execute()
        self.assertEqual(job["state"],"failed",job)
        self.assertEqual(self.history,[("profile","早班")])

    def test_unverified_switch_keeps_scene_and_does_not_consume_or_continue(self):
        self.on_start=lambda mode:self.run.update(state="unverified",reason="fixture identity not verified")
        job=self.execute()
        self.assertEqual(job["state"],"failed",job)
        self.assertEqual(self.history,[("profile","早班"),("switch","早班",self.accounts["早班"])])
        self.assertEqual(self.current,"早班")

    def test_stop_after_switch_keeps_current_gui(self):
        def stop_at_handoff(_):
            self.assertEqual(agent.current()["next_profile"],"早班")
            with patch.object(agent,"connected",side_effect=AssertionError("stop must not target the restarting GUI")):
                self.assertEqual(agent.dispatch("stop",{})["state"],"stopping")
        self.after_switch=stop_at_handoff
        job=self.execute()
        self.assertEqual(job["state"],"stopped",job)
        self.assertEqual(self.history,[("profile","早班")])

    def test_changed_login_in_new_gui_never_uses_old_account_or_queue(self):
        def drift(name):
            if name=="早班":
                self.queues[name][0]["settings"]["AccountName"]="123****1099"
        self.after_switch=drift
        job=self.execute()
        self.assertIn(job["state"],("needs_attention","failed"),job)
        self.assertEqual(self.history,[("profile","早班")])

    def test_wrong_receipt_stops_before_remaining_or_next_profile(self):
        self.on_start=lambda mode:self.run.update(id="a"*32)
        job=self.execute()
        self.assertEqual(job["state"],"failed",job)
        self.assertEqual(self.history,[("profile","早班"),("switch","早班",self.accounts["早班"])])

    def test_checks_spending_for_every_profile_before_the_first_switch(self):
        self.queues["晚班"][1]["settings"]["UseStone"]=True
        plan=agent.dispatch("plan",deepcopy(self.request))
        self.assertIn("stone",plan["missing_allow"])
        with self.assertRaises(ValueError):
            agent.dispatch("start",deepcopy(self.request))
        self.launch.assert_not_called()
        self.assertEqual(self.history,[])
        job=self.execute(dict(self.request,allow=["stone"]))
        self.assertEqual(job["state"],"completed",job)

    def test_profile_names_are_exact_and_unique(self):
        for names in (["早班","另一配置"],["早班","早班"],[],["早"],["早班"," 晚班"]):
            with self.subTest(names=names),self.assertRaises(ValueError):
                agent.dispatch("start",dict(self.request,profiles=names))
        self.launch.assert_not_called()
        self.assertEqual(self.history,[])

    def test_later_profile_shutdown_hazard_blocks_submission(self):
        self.drift["晚班"]={"hazards":["ExitEmulator"]}
        self.assertIn("ExitEmulator",agent.dispatch("plan",deepcopy(self.request))["hazards"])
        with self.assertRaises(ValueError):
            agent.dispatch("start",deepcopy(self.request))
        self.launch.assert_not_called()
        self.assertEqual(self.history,[])

    def test_ambiguous_or_disabled_wake_is_never_dispatched(self):
        wake=self.queues["晚班"][0]
        for bad in ([],[wake,wake],[dict(wake,enabled=False,settings=dict(wake["settings"],IsEnable=False))],
                    [dict(wake,settings=dict(wake["settings"],AccountSwitchEnabled=False))],
                    [dict(wake,settings=dict(wake["settings"],AccountName=""))]):
            self.queues["晚班"]=bad+[self.queues["晚班"][-1]]
            with self.subTest(bad=bad),self.assertRaises(ValueError):
                agent.dispatch("start",deepcopy(self.request))
        self.launch.assert_not_called()
        self.assertEqual(self.history,[])

    def test_known_logins_need_explicit_sync_and_fixed_target(self):
        for req in ({"names":[self.accounts["早班"]]}, {"sync":False,"names":[self.accounts["早班"]]},
                    {"sync":True,"names":["123"]}, {"sync":True,"names":[self.accounts["早班"]]*2}):
            with self.subTest(req=req),self.assertRaises(ValueError):
                agent.dispatch("accounts",req)
        for bad in ({"platform":"macos"}, {"auto_detect":True}, {"idle":False}, {"address":""}):
            self.drift[self.current]=bad
            with self.subTest(bad=bad),self.assertRaises(ValueError):
                agent.dispatch("accounts",{"sync":True,"names":list(self.accounts.values())})
        self.assertEqual(self.history,[])
        self.ocr.assert_not_called()
        self.emulator.assert_not_called()

    def test_known_logins_reuse_existing_profiles_and_round_trip_new_one(self):
        self.current="早班"  # template with an enabled StartUp plus Award
        req={"sync":True,"names":list(self.accounts.values())}
        result=agent.dispatch("accounts",req)
        self.assertEqual((result["source"],result["profiles"],result["synced"]),("provided",[["早班"],["晚班"]],2))
        self.assertFalse(self.history)
        # A same-login profile on a different device must not be selected.
        self.drift["晚班"]={"address":"127.0.0.1:20000"}
        untouched=deepcopy(self.queues["早班"])
        result=agent.dispatch("accounts",req)
        self.assertEqual(result["profiles"],[["早班"],["新建1"]])
        self.assertEqual(self.history,[("sync",[self.accounts["晚班"]])])
        self.assertEqual(self.queues["早班"],untouched)
        self.assertEqual(self.queues["新建1"][-1],untouched[-1])
        self.assertNotIn("complete",result)
        self.launch.assert_not_called()
        self.ocr.assert_not_called()
        self.emulator.assert_not_called()

    def test_known_logins_check_readback_even_if_sync_reports_full_count(self):
        self.current="早班"
        self.save_synced=False
        del self.queues["晚班"]
        with self.assertRaisesRegex(ValueError,"回读"):
            agent.dispatch("accounts",{"sync":True,"names":list(self.accounts.values())})
        self.assertEqual(self.history,[("sync",[self.accounts["晚班"]])])
        self.launch.assert_not_called()
        self.ocr.assert_not_called()


if __name__=="__main__":
    unittest.main()
