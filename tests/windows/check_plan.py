# SPDX-License-Identifier: CC0-1.0
"""Run the real Windows planner against synthetic profile snapshots only."""
import hashlib
import json
from datetime import datetime, timedelta
import os
from pathlib import Path
import shutil
import subprocess
import sys
import tempfile
import threading
import time

from check_cli_flow import Mailbox, PROFILES, NAMES, ROTATE


class PlanBox(Mailbox):
    def __init__(self, root, exe):
        super().__init__(root, exe)
        self.reads = []
        self.interrupt = ""
        self.native_profile = None
        self.program = None

    def snapshot(self, name):
        gui = super().snapshot(name)
        if self.program:
            gui["program_update"] = dict(self.program, package="private", known_version=True)
        wake, award, fight = (r["settings"] for r in gui["tasks"][:3])
        fight.update(Series=2, StoneCount=3, MedicineCount=1)
        if self.mode in ("review-one", "review-thirty"):
            gui["tasks"][2]["enabled"] = True
            fight.update(IsEnable=True, UseStone=False, UseMedicine=False, UseExpireMedicineForActivity=False,
                         Series=1, TimesLimit=1 if self.mode=="review-one" else 30)
        if self.mode == "alt-login" and name == PROFILES[1]:
            wake["AccountName"] = "123****9997"
        if self.mode == "different-address":
            gui["address"] = "127.0.0.1:10000"
        if self.mode in ("invalid", "collision", "other-device"):
            wake["AccountName"] = "ＡＢ３" if name == PROFILES[0] else "ab3-test"
            if self.mode == "other-device" and name == PROFILES[1]:
                gui.update(address="127.0.0.1:1111")
        if self.mode == "invalid":
            if name == PROFILES[0]:
                gui.update(auto_detect=True, hazards=["Shutdown", "PreRunScript"])
                wake["AccountSwitchEnabled"] = False
            else:
                gui["tasks"][1]["settings"]["IsEnable"] = None
                award["FreeGacha"] = True
        if self.mode == "busy":
            gui["idle"] = False
        if self.mode in ("depot", "depot-off", "old", "protect", "protected", "only-depot", "expiring"):
            settings = dict(IsEnable=True, UseStone=True, UseMedicine=True, UseExpiringMedicine=False,
                            PlanList=[dict(UseStone=True, StoneCount=3, UseMedicine=True, MedicineCount=2)])
            if self.mode == "old":
                settings = dict(IsEnable=True)
            if self.mode in ("depot-off", "expiring"):
                settings.update(UseStone=False, UseExpiringMedicine=self.mode == "expiring")
                settings["PlanList"][0].update(UseMedicine=False)
            if self.mode == "only-depot":
                gui["tasks"] = gui["tasks"][:1]
            gui["tasks"].append(dict(type="DepotMaintain", enabled=True, settings=settings))
        if self.mode == "protected":
            award["FreeGacha"] = True
            fight.update(UseStone=True, UseMedicine=True, UseExpiringMedicine=True, UseExpireMedicineForActivity=True)
            gui["tasks"].append(dict(type="Infrast", enabled=True, settings=dict(IsEnable=True)))
            if name == PROFILES[1]:
                gui["tasks"] = [t for t in gui["tasks"] if t["type"] != "Fight"]
                gui["tasks"].append(dict(type="Mall", enabled=True,
                                         settings=dict(IsEnable=True, VisitFriends=False, CreditFight=True, Shopping=True)))
        return gui

    def reply(self, request):
        if request["action"] in ("status", "profiles"):
            self.reads.append(request["action"])
        if request["action"]=="status" and request.get("profile_names_only"):
            assert not request.get("activity_only") and not request.get("with_timers")
            snap=super().reply(request)
            return dict(ok=True, id=request["id"], pid=self.pid+int(self.mode=="other-name-host"), platform="windows",
                        names=[*PROFILES,"unselected-private-name"],
                        maa_dir=str(self.root/"private unrelated host") if self.mode=="wrong-host" else snap["maa_dir"])
        if request["action"]=="status" and request.get("activity_only"):
            assert "with_timers" not in request
            result=super().reply(request)
            if self.mode=="wrong-host":
                result["maa_dir"]=str(self.root/"private unrelated host")
            return {k:result[k] for k in ("ok","id","platform","pid","profile","client","connection","address","maa_dir","idle","run")}
        if self.native_profile is not None and request["action"] == "status" and request.get("with_timers"):
            reply = super().reply(request)
            due = datetime.now() + timedelta(minutes=10)
            slot = dict(slot=4, hour=due.hour, minute=due.minute, profile=self.native_profile,
                        profile_exists=True, different_config=self.profile != self.native_profile)
            reply["plan_timers"] = dict(ok=True, pid=self.pid, profile=self.profile, slots=[slot],
                                        custom_profile=True, forced=True, task_name="private task")
            return reply
        if (self.interrupt == "boundary" and request["action"] == "switch_profile"
                and request["profile"] == PROFILES[1]):
            job = json.loads((self.root / "workflow.json").read_text(encoding="utf-8"))
            assert job["completed"] == [1]
            (self.root / ("cancel-" + job["id"])).touch()
        if (self.interrupt == "partial" and self.profile == PROFILES[1]
                and request.get("mode") == "remaining"):
            reply = super().reply(request)
            self.run["state"] = "unverified"
            return reply
        if request["action"] == "start" and request["mode"] == "daily":
            self.requests.append(request)
            self.run = dict(id=request["id"], state="completed",
                            evidence=[row["type"]+":Completed" for row in request["queue"]])
            return dict(ok=True, id=request["id"])
        return super().reply(request)

    def command(self, *args, ok=True):
        p = subprocess.run([str(self.exe), *args], cwd=self.root, encoding="utf-8",
                           capture_output=True, timeout=15)
        assert p.returncode == (0 if ok else 1) and not p.stderr, (args, p.stdout[:300], p.stderr[:120])
        return p.stdout

    def preview(self, payload, ok=True):
        before = len(self.requests)
        plan = self.call("plan", payload, success=ok)
        raw = json.dumps(plan, ensure_ascii=False)
        assert all(n not in raw for n in NAMES + ["ＡＢ３", "ab3-test", "private", "profile_pins", "AccountName\": \"123"])
        assert before == len(self.requests)
        return plan

    def await_terminal_record(self, run_id, seconds):
        # Windows can briefly deny a read while the worker replaces this
        # fixture's file. Poll the same receipt, never submit the job again.
        path = self.root / "workflow.json"
        deadline = time.monotonic() + seconds
        blocked = 0
        while time.monotonic() < deadline:
            if self.error:
                raise self.error
            try:
                record = path.read_bytes()
            except (FileNotFoundError, PermissionError):
                blocked += 1
                if blocked >= 5:
                    raise
            else:
                blocked = 0
                job = json.loads(record)
                assert job["id"] == run_id, "The fixture switched workflows"
                if job["state"] in ("failed", "stopped", "completed", "needs_attention"):
                    return job, record
            time.sleep(.1)
        raise AssertionError("The accepted workflow did not finish in time")

    def review_cases(self):
        review = self.preview(ROTATE)["review"]
        assert review["state"] == "ready" and review["restore_profile"] == "默认"
        self.program = dict(running_version="v6.23.3", state="restart_pending", target_version="v6.23.4")
        updated = self.preview(ROTATE)["review"]
        assert updated["state"] == review["state"] and len(updated["items"]) == len(review["items"])
        for old_item, new_item in zip(review["items"], updated["items"]):
            for key in ("profile", "tasks", "combat", "uses", "missing_allow", "state"):
                assert old_item[key] == new_item[key]
        assert updated["program_update"] == dict(self.program, known_version=True)
        warning = self.command("plan", "--profiles", *PROFILES)
        assert "Switching profiles can restart MAA" in warning and "v6.23.4" in warning
        assert "program_update" not in self.preview({"scope":"current"})["review"]
        assert "program_update" not in self.preview(dict(ROTATE,profiles=[self.profile]))["review"]
        self.program = None
        assert review["today"]["matching_profiles"]==0 and not any("today" in i for i in review["items"])
        assert review["game_day"]["matching_profiles"]==0 and not review["game_day"]["unavailable_profiles"]
        assert all(item["game_day"]["reference_client"]=="Official" and not item["game_day"]["sources"]
                   for item in review["items"])
        assert review["game_day"]["next_reset_at"]==review["items"][0]["game_day"]["next_reset_at"]
        assert review["game_day"]["latest_reset_at"]==review["items"][0]["game_day"]["since"]
        stamp,reset=(datetime.fromisoformat(review["game_day"][key]) for key in ("as_of","next_reset_at"))
        assert review["game_day"]["reset_during_review"]==(reset-stamp<=timedelta(minutes=15))
        self.reads.clear()
        for bad in ("Officia1","unknown","--today"):
            error=self.command("status","--game-day",bad,ok=False)
            assert "aa# status --game-day Official" in error and "YoStarEN" in error and "connection" not in error
            assert bad not in error
        assert self.call("status",{"view":"game_day","client":"no","extra":"ignored"},success=False)["code"]=="STATUS_USAGE"
        assert self.call("status",{"view":"today","client":"Official"},success=False)["code"]=="STATUS_USAGE"
        assert not self.reads
        for typed,canonical in (("official","Official"),("BILIBILI","Bilibili"),("Txwy","txwy"),
                                ("yostaren","YoStarEN"),("YoStarJp","YoStarJP"),("yostarKR","YoStarKR")):
            clock=json.loads(self.command("--json","status","--game-day",typed))
            assert clock["client_source"]=="explicit" and clock["reference_client"]==canonical
        assert not self.reads
        assert [item["profile"] for item in review["items"]] == PROFILES
        assert review["items"][0]["combat"][0]["uneven_series"]
        assert review["items"][0]["tasks"] == ["StartUp", "Award", "Fight"]
        output = self.command("plan", "--profiles", *reversed(PROFILES))
        assert output.index(PROFILES[1]) < output.index(PROFILES[0])
        assert all(label in output for label in ("CE-6", "up to 3", "weekly plan", "repeat", "Rewards"))
        assert output.count("Game day ")==1 and output.count("Next reset at ")==1
        assert all(n not in output for n in NAMES)
        listed = json.loads(self.command("--json", "plan", "--profiles"))
        assert listed["review"]["all_saved_profiles"] and len(listed["runs"]) == 3
        assert all(n in self.command("profiles") for n in PROFILES)
        self.command("plan", "--all", "--profiles", ok=False)
        self.command("start", "--profiles", ok=False)
        for payload in [dict(scope="profiles"), dict(scope="profiles", profiles=[]),
                        dict(scope="profiles", profiles=["默认", "默认"])]:
            self.call("start", payload, success=False)
        all_accounts = self.preview(dict(scope="all", expected_accounts=NAMES))
        assert "today" not in all_accounts["review"] and "today" not in self.preview({})["review"]
        assert "game_day" not in all_accounts["review"] and "game_day" not in self.preview({})["review"]
        assert all_accounts["review"]["state"] == "scan_pending"
        assert all_accounts["review"]["expected_count"] == 2 and not all_accounts["review"]["accounts_scanned"]
        assert all_accounts["review"]["items"][0]["tasks"] == ["StartUp", "Award"]
        self.mode = "busy"
        assert self.preview({})["review"]["state"] == "blocked"
        assert self.call("status")["activity"] == dict(state="maa_busy",workflow_active=False,next_action="check_maa")
        self.mode = "invalid"
        broken = self.preview(dict(scope="profiles", profiles=[*PROFILES, "absent"]), False)
        assert broken["code"] == "PROFILE_CONFLICT" and "runs" not in broken
        first, second, third = broken["review"]["items"]
        assert set(first["issues"]) == {"FIX_DEVICE", "ENABLE_SWITCH", "LOGIN_OVERLAP"}
        assert set(first["hazards"]) == {"Shutdown", "PreRunScript"}
        assert first["conflicts_with"] == [PROFILES[1]] and second["conflicts_with"] == [PROFILES[0]]
        assert "TEMPORARY_TASK" in second["issues"] and second["missing_allow"] == ["free_gacha"]
        assert third["issues"] == ["PROFILE_MISSING"] and broken["review"]["blocked_count"] == 3
        output = self.command("plan", "--profiles", *PROFILES, ok=False)
        assert "shut down" in output and "free pulls" in output and "ab3-test" not in output
        self.mode = "collision"
        assert self.preview(ROTATE, False)["review"]["blocked_count"] == 2
        self.call("start", ROTATE, success=False)
        self.mode = "other-device"
        assert self.preview(ROTATE)["review"]["blocked_count"] == 0
        self.mode = "depot"
        assert self.preview({})["missing_allow"] == ["medicine", "stone"]
        assert self.preview(ROTATE)["review"]["approval_count"] == 2
        assert self.preview(dict(ROTATE, allow=["stone"]))["missing_allow"] == ["medicine"]
        assert self.preview(dict(ROTATE, allow=["medicine", "stone"]))["review"]["items"][0]["uses"] == ["medicine", "stone"]
        assert self.call("start", ROTATE, success=False)["code"] == "RESOURCE_APPROVAL"
        assert self.call("start", {}, success=False)["code"] == "RESOURCE_APPROVAL"
        self.mode = "depot-off"
        assert self.preview({})["missing_allow"] == []
        self.mode = "expiring"
        assert self.preview({})["missing_allow"] == ["medicine"]
        self.mode = "old"
        assert self.preview({}, False)["code"] == "DEPOT_UNVERIFIED"
        assert self.preview(ROTATE, False)["review"]["items"][0]["issues"] == ["DEPOT_UNVERIFIED"]
        self.call("start", {}, success=False)
        assert self.preview(dict(overrides={"DepotMaintain.IsEnable":False}))["missing_allow"] == []
        self.mode = "only-depot"
        assert self.preview(dict(preserve_inventory=True), False)["code"] == "NO_PROTECTED_TASKS"
        assert self.preview(dict(ROTATE, preserve_inventory=True), False)["review"]["items"][0]["issues"] == ["NO_PROTECTED_TASKS"]
        self.call("start", dict(ROTATE, preserve_inventory=True), success=False)
        assert not self.requests and not (self.root / "workflow.json").exists(), self.requests

    def timeline_cases(self,job):
        clock=job["progress"]["timeline"]
        assert clock["source"]=="aa_workflow" and clock["state"]=="recorded"
        dates=[datetime.fromisoformat(i["confirmed_at"]) for i in job["progress"]["items"]]
        assert datetime.fromisoformat(clock["submitted_at"])<=dates[0]<=dates[1]<=datetime.fromisoformat(clock["updated_at"])
        assert dates[0].tzinfo and all("confirmed_time" not in r for r in job["receipts"])
        checkpoint=self.root/"workflow.json"
        saved=checkpoint.read_bytes()
        count=len(self.requests)
        try:
            # Deliberately choose a past calendar boundary, even in tests run at midnight.
            midnight=datetime.now().replace(hour=0,minute=0,second=0,microsecond=0)-timedelta(days=1)
            t=midnight.timestamp()
            changed=json.loads(saved)
            changed.update(created=t-180,updated=t+90)
            for receipt,sec in zip(changed["receipts"],(-100,-60,30,70)):
                receipt["confirmed_time"]=t+sec
            def report():
                checkpoint.write_text(json.dumps(changed),encoding="utf-8")
                return self.call("status")["workflow"]["progress"]
            p=report()
            times=p["timeline"]
            assert times["spans_dates"] and times["submitted_day_offset"]==-2 and times["updated_day_offset"]==-1
            assert [i["confirmed_day_offset"] for i in p["items"]]==[-2,-1]
            assert [datetime.fromisoformat(i["confirmed_at"]).timestamp() for i in p["items"]]==[t-60,t+70]
            text=self.command("--text","status")
            assert "AA#" in text and "23:59" in text and "00:01" in text and "Yesterday" in text
            for missing in (t+91,t-150,"bad",None):
                changed["receipts"][1]["confirmed_time"]=missing
                p=report()
                assert p["confirmed"]==2 and p["timeline"]["state"]=="inconsistent"
                assert not any("confirmed_at" in i for i in p["items"])
            for receipt in changed["receipts"]:
                del receipt["confirmed_time"]
            p=report()
            assert p["timeline"]["state"]=="recorded" and not any("confirmed_at" in i for i in p["items"])
            changed["updated"]=t-181
            assert report()["timeline"]["state"]=="inconsistent"
            changed.pop("created")
            assert report()["timeline"]["state"]=="missing"
            assert len(self.requests)==count
        finally:
            checkpoint.write_bytes(saved)

    def protected_cases(self):
        self.mode = "protected"
        request = dict(ROTATE, preserve_inventory=True)
        p = self.preview(request)
        assert p["missing_allow"] == [] and p["review"]["preserve_inventory"]
        first, second = p["review"]["items"]
        assert first["tasks"] == ["StartUp","Award","Fight"] and second["tasks"] == ["StartUp","Award","Mall"]
        assert all(i["skipped"] == ["DepotMaintain","Infrast"] and not i["uses"] for i in (first,second))
        assert "Inventory protection" in self.command("plan","--profiles",*PROFILES,"--protect")
        assert "Depot maintenance" in self.command("plan","--protect")
        for invalid in (dict(request,allow=["medicine"]),dict(request,overrides={"Award.FreeGacha":True}),
                        dict(request,preserve_inventory="yes")):
            self.preview(invalid, False)
            self.call("start", invalid, success=False)
        assert not self.requests
        job = self.run_job(request)
        assert job["completed"] == [1,2] and self.profile == "默认"
        actual = [["StartUp","Award","Fight"],["StartUp","Award","Mall"]]
        assert [i["completed_tasks"] for i in job["progress"]["items"]] == actual
        self.timeline_cases(job)
        text = self.command("--text","status")
        assert "Wake up, Rewards, Combat" in text and "Wake up, Rewards, Credit store" in text
        assert "Depot maintenance" not in text and "Base" not in text and "drops" in text
        # A changed GUI cannot rewrite history. Missing, contradictory or unknown
        # task evidence may never produce a partial or invented list.
        self.mode = ""
        assert [i["completed_tasks"] for i in self.call("status")["workflow"]["progress"]["items"]] == actual
        self.mode = "protected"
        checkpoint = self.root/"workflow.json"
        saved = checkpoint.read_bytes()
        for evidence in ([], ["Award:Completed"], ["Fight:Completed","Award:Completed"],
                         ["Award:Completed","Fight:Error"], ["Award:Completed","SECRET:Completed"],
                         ["Award:Completed",{}], None):
            changed = json.loads(saved)
            changed["receipts"][1]["evidence"] = evidence
            checkpoint.write_text(json.dumps(changed),encoding="utf-8")
            entries = self.call("status")["workflow"]["progress"]["items"]
            assert "completed_tasks" not in entries[0] and entries[1]["completed_tasks"] == actual[1]
            assert "SECRET" not in json.dumps(entries)
        unknown = json.loads(saved)
        unknown["receipts"][1].update(submitted_tasks=["SECRET"],evidence=["SECRET:Completed"])
        checkpoint.write_text(json.dumps(unknown),encoding="utf-8")
        assert "SECRET" not in self.command("--text","status")
        assert "completed_tasks" not in self.call("status")["workflow"]["progress"]["items"][0]
        broken = json.loads(saved)
        del broken["receipts"][0]["account_verification"]
        checkpoint.write_text(json.dumps(broken),encoding="utf-8")
        assert self.call("status")["workflow"]["progress"]["state"] == "unverified"
        summary = self.command("--text","status")
        assert "needs review" in summary and "completed" not in summary and "Combat" not in summary
        old = json.loads(saved)
        del old["receipts"][1]["submitted_tasks"]
        checkpoint.write_text(json.dumps(old),encoding="utf-8")
        assert "completed_tasks" not in self.call("status")["workflow"]["progress"]["items"][0]
        checkpoint.write_bytes(saved)
        first_run, second_run = [x for x in self.requests if x.get("mode") == "remaining"]
        for run in (first_run, second_run):
            assert not any(r["type"] in ("Infrast","DepotMaintain","StartUp") for r in run["queue"])
            assert run["overrides"]["Award.FreeGacha"] is False
            assert not any(k.endswith(".IsEnable") for k in run["overrides"])
        assert first_run["overrides"]["Fight.UseStone"] is False
        assert not any(k.startswith("Mall.") for k in first_run["overrides"])
        assert second_run["overrides"]["Mall.Shopping"] is False
        assert not any(k.startswith("Fight.") for k in second_run["overrides"])
        current = self.run_job({"preserve_inventory":True})
        assert current["progress"]["items"][0]["completed_tasks"] == ["StartUp","Award"]
        assert "Wake up, Rewards" in self.command("--text","status")
        assert len(self.requests) == 1 and self.requests[0]["mode"] == "daily"
        assert [x["type"] for x in self.requests[0]["queue"]] == ["StartUp","Award"]
        assert self.preview({})["missing_allow"] == ["free_gacha","medicine","stone"]

    def remaining_cases(self):
        self.profile, self.mode, self.interrupt = "默认", "cost", "boundary"
        stopped = self.run_job(dict(ROTATE, allow=["stone"]), "stopped")
        self.interrupt = ""
        self.requests.clear()
        assert "profile_pins" not in stopped and "request" not in stopped
        report = stopped["progress"]
        assert report["confirmed"] == 1 and report["not_started"] == 1 and report["can_preview_remaining"]
        assert [item["state"] for item in report["items"]] == ["completed", "not_started"]
        assert report["items"][0]["completed_tasks"] == ["StartUp","Award","Fight"]
        assert "completed_tasks" not in report["items"][1]
        self.reads.clear()
        full=self.call("status")
        brief=json.loads(self.command("--json","status","--brief"))
        assert self.reads==["status","status"] and not self.requests
        assert brief["live"] and brief["view"]=="brief" and brief["activity"]==full["activity"]
        assert brief["workflow"]["progress"]==full["workflow"]["progress"]==report
        assert set(brief["workflow"])=={"id","scope","state","progress"} and brief["workflow"]["id"]==stopped["id"]
        assert "gui" not in brief and "setup" not in brief and not any(n in json.dumps(brief) for n in NAMES)
        assert len(json.dumps(brief))<len(json.dumps(full))//2
        short_text=self.command("status","--brief")
        assert "1 of 2 profiles confirmed" in short_text and "aa# plan --remaining" in short_text
        assert not self.call("status",{"view":"future"},success=False)["ok"]
        assert not self.call("status",{"view":"recent","allow":["stone"]},success=False)["ok"]
        self.mode="wrong-host"
        offline=self.call("status",{"view":"brief"},success=False)
        assert not offline["live"] and offline["code"]=="LIVE_STATUS_UNVERIFIED"
        previous=offline["workflow"]["progress"]
        assert previous["items"]==report["items"] and not previous["can_preview_remaining"]
        assert "private unrelated host" not in json.dumps(offline) and not self.requests
        saved_text=self.command("status","--brief",ok=False)
        assert "saved AA# records" in saved_text and "plan --remaining" not in saved_text
        self.mode="cost"
        assert "aa# plan --remaining" in self.command("status")
        prior = {"remaining_from":stopped["id"]}
        result = self.preview(prior)
        assert self.clickable(result, stopped["id"]) is None  # Requires a fresh resource approval.
        context=result["review"]["rotation"]
        assert context["state"]=="tracked" and context["runs"]==context["confirmed"]==context["remaining"]==1
        assert context["total"]==2 and result["review"]["items"][0]["rotation_index"]==2
        first,=context["completed_items"]
        assert first["profile"]==PROFILES[0] and first["confirmed_at"]==report["items"][0]["confirmed_at"]
        assert first["completed_tasks"]==report["items"][0]["completed_tasks"]
        assert not any(key in json.dumps(context) for key in ("allow","target","ProfileKey",stopped["id"]))
        notice=self.command("plan","--remaining")
        assert "Already completed · 1 of 2" in notice and notice.index("1. 早班")<notice.index("Only unstarted profiles")<notice.index("2. 晚班")
        assert self.preview({"remaining_from":"latest"})["remaining_request"] == result["remaining_request"]
        assert result["missing_allow"] == ["stone"] and len(result["runs"]) == 1
        request = result["remaining_request"]
        assert request == dict(prior, scope="profiles", profiles=PROFILES[1:])
        self.mode="busy"
        status=self.call("status")
        assert status["activity"]["state"]=="maa_busy" and "stop_request" not in status["activity"]
        assert not status["workflow"]["progress"]["can_preview_remaining"]
        assert "no active run" in self.command("status")
        before=len(self.requests)
        stale=json.loads(self.command("--json","stop","--run",stopped["id"],ok=False))
        assert stale["code"]=="WORKFLOW_CHANGED" and before==len(self.requests)
        self.call("stop",{"workflow_id":None},False)
        self.mode="cost"
        assert self.call("status")["workflow"]["progress"]["can_preview_remaining"]
        assert self.call("start", request, False)["code"] == "RESOURCE_APPROVAL"
        for bad in (dict(ROTATE, **prior),dict(request,overrides={}),dict(request,remaining_from="latest"),
                    dict(request,remaining_from="0"*32),dict(request,preserve_inventory=True),prior):
            self.call("start",bad,False)
        assert self.preview(dict(prior,allow=["stone"]),False)["code"] == "REMAINING_ARGUMENTS"
        assert self.preview({"remaining_from":"f"*32},False)["code"] == "REMAINING_STALE"
        self.mode = ""
        assert self.preview(prior,False)["code"] == "REMAINING_CHANGED"
        assert self.call("start",dict(request,allow=["stone"]),False)["code"] == "REMAINING_CHANGED"
        self.mode = "cost"
        checkpoint = self.root / "workflow.json"
        clean = checkpoint.read_bytes()
        for change in ("pending", "missing_pending", "receipt", "proof", "duplicate", "phases", "host", "completed"):
            saved = json.loads(clean)
            if change == "pending": saved["submission_pending"] = True
            if change == "missing_pending": saved.pop("submission_pending")
            if change == "receipt": saved["receipt"] = "9"*32
            if change == "proof": saved["receipts"][0].pop("account_verification")
            if change == "duplicate": saved["receipts"][1]["id"] = saved["receipts"][0]["id"]
            if change == "phases": saved["profile_phases"][0] = False
            if change == "host": saved["profile_host"] = "wrong"
            if change == "completed": saved["completed"] = [2]
            checkpoint.write_text(json.dumps(saved), encoding="utf-8")
            self.preview(prior,False)
            self.call("start",dict(request,allow=["stone"]),False)
        checkpoint.write_bytes(clean)
        assert not self.requests
        resumed = self.run_job(dict(request,allow=["stone"]))
        assert resumed["continued_from"] == stopped["id"] and resumed["progress"]["confirmed"] == 1
        rotation=resumed["progress"]["rotation"]
        assert rotation["state"]=="tracked" and rotation["runs"]==rotation["total"]==rotation["confirmed"]==2
        assert rotation["earlier_confirmed"]==1 and resumed["progress"]["total"]==1
        assert resumed["progress"]["items"][0]["rotation_index"]==2
        old,=rotation["earlier"]
        assert old["profile"]==PROFILES[0] and old["run"]==old["rotation_index"]==old["index"]==1
        assert old["completed_tasks"]==["StartUp","Award","Fight"] and old["state"]=="completed"
        assert old["confirmed_at"]==stopped["progress"]["items"][0]["confirmed_at"]
        assert "unselected-private-name" not in json.dumps(resumed)
        assert "rotation_trace" not in resumed and "prior_receipts" not in resumed
        self.reads.clear()
        short=self.command("status","--brief")
        assert "2 of 2 profiles confirmed" in short and "1 of 1 profile confirmed" in short
        assert self.reads==["status"] and "earlier" not in self.call("status",{"view":"brief"})["workflow"]["progress"]["rotation"]
        text=self.command("status")
        assert "Rotation" in text and "1. 早班 · completed earlier" in text and "2. 晚班 · completed" in text
        self.mode="other-name-host"
        anonymous=self.call("status")["workflow"]["progress"]["rotation"]["earlier"][0]
        assert "profile" not in anonymous and anonymous["completed_tasks"]==old["completed_tasks"]
        self.mode="cost"
        assert not any(n in json.dumps(json.loads(checkpoint.read_bytes())["rotation_trace"],ensure_ascii=False)
                       for n in (*NAMES,*PROFILES,"allow","request","submitted_tasks","address"))
        assert [r.get("mode") for r in self.requests if r["action"]=="start"] == ["switch","remaining"]
        assert all(r["expected_profile"] == PROFILES[1] for r in self.requests if r["action"]=="start")
        self.today_cases(stopped,resumed)
        assert self.call("start",dict(request,allow=["stone"]),False)["code"] == "REMAINING_STALE"
        self.profile, self.mode, self.interrupt = "默认", "", "partial"
        uncertain = self.run_job(ROTATE, "failed")
        self.interrupt = ""
        self.requests.clear()
        progress = uncertain["progress"]
        assert "rotation" not in progress
        assert not progress["can_preview_remaining"] and progress["confirmed"] == 1
        assert [r["state"] for r in progress["items"]] == ["completed","check"]
        assert progress["items"][1]["review_step"]==dict(operation="remaining",state="result_unknown",
            switch_confirmed=True,next_action="check_queue")
        assert "review_step" not in progress["items"][0]
        assert "Account switch confirmed" in self.command("status","--brief")
        self.mode="wrong-host"
        saved_step=self.call("status",{"view":"brief"},success=False)
        assert not saved_step["live"] and "stop_request" not in saved_step["activity"]
        assert saved_step["workflow"]["progress"]["items"][1]["review_step"]==progress["items"][1]["review_step"]
        assert "private unrelated host" not in json.dumps(saved_step)
        self.mode=""
        assert "completed_tasks" not in progress["items"][1]
        assert "confirmed_at" in progress["items"][0] and "confirmed_at" not in progress["items"][1]
        assert self.preview({"remaining_from":uncertain["id"]},False)["code"] == "REMAINING_UNAVAILABLE"
        assert "check result before retrying" in self.command("status")
        assert not self.requests
        self.profile, self.mode, self.interrupt = "默认", "protected", "boundary"
        clean = self.run_job(dict(ROTATE,preserve_inventory=True), "stopped")
        self.interrupt = ""
        self.native_profile = PROFILES[1]
        self.reads.clear()
        plan = self.preview({"remaining_from":clean["id"]})
        assert self.reads == ["status", "profiles"], self.reads
        upcoming = plan["review"]["native_timers"]
        first = upcoming["first"]
        assert upcoming["forced"] and upcoming["state"] == "upcoming" and first["slot"] == 4
        # The handoff already selected the unstarted profile before cancellation.
        assert self.profile == PROFILES[1]
        assert first["action"] == "start" and first["profile_relation"] == "in_review"
        assert first["profile"] == PROFILES[1]
        assert first["at"] == first["start_at"]
        text = self.command("plan", "--remaining")
        assert "Forced start can interrupt" in text and "does not apply to MAA timers" in text
        self.native_profile = "private unselected profile"
        redacted = self.preview({"remaining_from":clean["id"]})
        other = redacted["review"]["native_timers"]["first"]
        assert other["profile_relation"] == "other_profile" and "profile" not in other
        assert other["action"] == "switch_profile"
        assert datetime.fromisoformat(other["start_at"]) - datetime.fromisoformat(other["at"]) == timedelta(minutes=2)
        assert redacted["remaining_request"] == plan["remaining_request"]
        assert "native_timers" not in plan["remaining_request"]
        self.native_profile = None
        assert self.preview({"remaining_from":clean["id"]})["review"]["native_timers"]["state"] == "unavailable"
        assert plan["remaining_request"]["preserve_inventory"] and not plan["missing_allow"]
        assert plan["review"]["items"][0]["tasks"] == ["StartUp","Award","Mall"]
        assert self.clickable(plan,clean["id"]) == plan["remaining_request"]
        assert self.clickable(plan,stopped["id"]) is None
        self.timer_history_cases(clean["id"],plan["remaining_request"])
        print("Confirmed profile prefix, fresh approval, stale/partial rejection and protected tail passed.")
        return clean["id"]

    def today_cases(self, stopped, resumed):
        # Two actual worker runs. The second request only knows the second name.
        path=self.root/"workflow.json"
        saved=path.read_bytes()
        sent=len(self.requests)
        self.reads.clear()
        today=json.loads(self.command("--json","status","--today"))
        assert today["view"]=="today" and today["source"]=="aa_workflow" and today["ok"]
        assert self.reads in ([],["status"]) and len(self.requests)==sent and path.read_bytes()==saved
        if stopped["progress"]["items"][0]["confirmed_at"].startswith(today["date"]):
            assert self.reads==["status"]
        assert "prior_receipts" not in resumed and "prior_receipts" not in self.call("status")["workflow"]
        rows=today["items"]
        assert today["confirmed"]==len(rows)
        date=datetime.fromisoformat(today["as_of"]).date()
        assert str(date)==today["date"]
        for job,profile in ((resumed,PROFILES[1]), (stopped,PROFILES[0])):
            item=job["progress"]["items"][0]
            if datetime.fromisoformat(item["confirmed_at"]).date()!=date:
                continue  # Can cross local midnight between the two real runs.
            row=rows.pop(0)
            assert row["scope"]=="profiles" and row["profile"]==profile
            assert row["confirmed_at"]==item["confirmed_at"] and row["completed_tasks"]==item["completed_tasks"]
        private=json.dumps(json.loads(saved)["prior_receipts"],ensure_ascii=False)
        assert not any(n in private for n in (*NAMES,*PROFILES,"request","allow","address","overrides","submitted_tasks"))
        assert all(n not in json.dumps(today) for n in (*NAMES,"profile_pins","allow","request","workflow_id",stopped["id"]))
        assert "AA#" in self.command("status","--today")
        self.repeat_preview(stopped,resumed)
        self.mode="wrong-host"
        try:
            detached=self.call("status",{"view":"today"})
            assert detached["ok"] and not any(i.get("profile")==PROFILES[0] for i in detached["items"])
            assert self.call("status",{"view":"game_day"},success=False)["code"]=="GAME_CLOCK_REQUIRED"
            offline=self.call("status",{"view":"game_day","client":"Official"})
            assert offline["ok"] and offline["client_source"]=="explicit" and "private unrelated host" not in json.dumps(offline)
            assert "private unrelated host" not in json.dumps(detached)
            bad=json.loads(saved)
            bad["prior_receipts"]={"entries":[{"name":"PRIVATE"}]}
            path.write_text(json.dumps(bad),encoding="utf-8")
            damaged=self.call("status",{"view":"today"})
            assert damaged["limited"] and "PRIVATE" not in json.dumps(damaged)
            tail=self.call("status",{"view":"brief"},success=False)["workflow"]["progress"]
            assert tail["confirmed"]==1 and tail["rotation"]=={"state":"unavailable"}
            assert "rotation_index" not in tail["items"][0]
            self.mode="cost"
            missing=json.loads(saved)
            missing["receipts"][-1]["evidence"]=["private:Completed"]
            path.write_text(json.dumps(missing),encoding="utf-8")
            warning=self.preview(ROTATE)["review"]
            if resumed["progress"]["items"][0]["confirmed_at"].startswith(warning["today"]["date"]):
                prior=warning["items"][1]["today"][0]
                assert prior["unknown"]>=1 and warning["today"]["unknown_profiles"]>=1
                assert warning["items"][1]["missing_allow"]==["stone"]
        finally:
            self.mode="cost"
            path.write_bytes(saved)
        assert len(self.requests)==sent

    def repeat_preview(self, stopped, resumed):
        timer=self.root/"timer-history-v1.json"
        assert not timer.exists()
        self.reads.clear()
        base=self.preview(ROTATE)
        assert self.reads==["status","profiles"]
        review=base["review"]
        by_profile=dict(zip(PROFILES,review["items"]))
        for profile,job in zip(PROFILES,(stopped,resumed)):
            confirmed=job["progress"]["items"][0]
            if not confirmed["confirmed_at"].startswith(review["today"]["date"]):
                continue
            item=by_profile[profile]
            evidence=item["today"][0]
            assert evidence["source"]=="aa_workflow" and evidence["matching_tasks"]==["Award","Fight"]
            assert evidence["last_match_at"]==confirmed["confirmed_at"]
            assert item["tasks"]==["StartUp","Award","Fight"]
            assert item["state"]==("needs_approval" if profile==PROFILES[1] else "ready")
            assert item["missing_allow"]==(["stone"] if profile==PROFILES[1] else [])
            game=item["game_day"]
            assert game["reference_client"]=="Official"
            if datetime.fromisoformat(confirmed["confirmed_at"])>=datetime.fromisoformat(game["since"]):
                prior=game["sources"][0]
                assert prior["source"]=="aa_workflow" and prior["matching_tasks"]==["Award","Fight"]
                assert prior["last_match_at"]==confirmed["confirmed_at"]
        assert "today" not in self.preview({})["review"]
        assert "today" not in self.preview(dict(scope="all"))["review"]

        edge=round(time.time()*1000)-20
        def record(serial,profile,offset,tasks,state="completed"):
            return dict(Id=f"{serial:032x}",ProfileKey=hashlib.sha256(profile.encode()).hexdigest(),
                        Start=edge+offset-1,End=edge+offset,Result=state,Tasks=tasks)
        older=record(1,PROFILES[0],-6,["Fight","Award","Award"])
        newer=record(2,PROFILES[0],-3,["StartUp"])
        other=record(3,"private-name",0,["Fight"])
        skipped=record(4,PROFILES[1],0,[],"failed")
        tomorrow=record(5,PROFILES[1],86400000,["Award"])
        try:
            data=dict(schema=1,runs=[newer,older,other,older,skipped,tomorrow])
            timer.write_text(json.dumps(data),encoding="utf-8")
            before=timer.read_bytes()
            self.reads.clear()
            recent=json.loads(self.command("--json","status","--recent"))
            assert recent["confirmed"]==len(recent["items"]) and recent["view"]=="recent"
            assert recent["timer_confirmed"]==3 and recent["other_timer_runs"]==1
            assert recent["aa_confirmed"]>=2 and recent["limited"]  # Future record discarded.
            assert self.reads==["status"] and timer.read_bytes()==before
            instants=[datetime.fromisoformat(r["confirmed_at"]) for r in recent["items"]]
            assert instants==sorted(instants,reverse=True)
            scheduled=[r for r in recent["items"] if r["source"]=="maa_native_timer"]
            assert [r.get("profile") for r in scheduled]==[None,PROFILES[0],PROFILES[0]]
            assert scheduled[-1]["completed_tasks"]==["Fight","Award"]
            assert not any(n in json.dumps(recent) for n in (*NAMES,"private-name","ProfileKey",older["ProfileKey"],
                "allow","request","workflow_id",stopped["id"]))
            text=self.command("status","--recent")
            assert "Past 24 hours" in text and "MAA timer · " in text and "AA# · " in text
            self.reads.clear()
            game=json.loads(self.command("--json","status","--game-day"))
            assert game["reference_client"]=="Official" and game["client_source"]=="active_profile"
            assert game["server_offset"]=="+08:00" and game["view"]=="game_day"
            since,as_of,reset=(datetime.fromisoformat(game[k]) for k in ("since","as_of","next_reset_at"))
            assert since<=as_of<reset and reset-since==timedelta(days=1)
            def comparable(r):
                return {k:v for k,v in r.items() if k not in ("crossed_reset","started_at","started_day_offset","confirmed_day_offset")}
            assert [comparable(r) for r in game["items"]]==[comparable(r) for r in recent["items"]
                if datetime.fromisoformat(r["confirmed_at"])>=since]
            assert game["timer_reset_crossings"]==sum(bool(r.get("crossed_reset")) for r in game["items"])
            assert game["limited"] and timer.read_bytes()==before
            text=self.command("status","--game-day","YoStarKR")
            assert "Game day" in text and "YoStarKR" in text and "UTC+09:00" in text
            assert "other servers" in text
            result=self.preview(ROTATE)
            first,second=result["review"]["items"]
            assert result["runs"]==base["runs"] and result["missing_allow"]==base["missing_allow"]==["stone"]
            assert "maa_native_timer" not in json.dumps(second)
            stamp=datetime.fromtimestamp(older["End"]/1000).astimezone().isoformat(timespec="milliseconds")
            game=first["game_day"]
            if datetime.fromisoformat(stamp)>=datetime.fromisoformat(game["since"]):
                native=next(r for r in game["sources"] if r["source"]=="maa_native_timer")
                assert native["count"]==1 and native["matching_tasks"]==["Award","Fight"]
                assert native["last_match_at"]==stamp
            if stamp.startswith(result["review"]["today"]["date"]):
                native=next(r for r in first["today"] if r["source"]=="maa_native_timer")
                assert native["count"]==1 and native["matching_tasks"]==["Award","Fight"]
                assert native["last_match_at"]==stamp
                human=self.command("plan","--profiles",*PROFILES)
                if stamp.startswith(datetime.now().date().isoformat()):
                    assert "Native MAA timers" in human and "Rewards, Combat" in human
            partial=self.preview(dict(scope="profiles",profiles=[PROFILES[1]]))
            assert partial["review"]["today"]["matching_profiles"]<=1
            assert "maa_native_timer" not in json.dumps(partial["review"]["items"])
            timer.write_text("{}",encoding="utf-8")
            damaged=self.preview(ROTATE)
            assert damaged["review"]["today"]["limited"] and damaged["runs"]==base["runs"]
            assert damaged["review"]["game_day"]["limited"]
        finally:
            timer.unlink(missing_ok=True)
        print("Compared AA# and timer receipts by profile, without changing the selected queues or their grants.")

    def timer_history_cases(self, source, selection):
        # Only the observed native queue file is evidence. A nearby log entry,
        # a prior timer or a different profile cannot complete this AA# batch.
        path = self.root / "timer-history-v1.json"
        checkpoint = self.root / "workflow.json"
        saved = checkpoint.read_bytes()
        original = json.loads(saved)
        edge = round(original["updated"] * 1000)
        assert not path.exists()
        def record(serial, name, start, end, result="completed", tasks=("Award",)):
            return dict(Id=f"{serial:032x}", ProfileKey=hashlib.sha256(name.encode()).hexdigest(),
                        Start=edge+start, End=edge+end if end is not None else None, Result=result, Tasks=tasks)
        def check(data, expected):
            path.write_text(json.dumps(data),encoding="utf-8")
            self.reads.clear()
            plan = self.preview({"remaining_from":source})
            assert self.reads == ["status","profiles"] and plan["remaining_request"] == selection
            assert plan["review"]["timer_history"]["state"] == expected, plan["review"]["timer_history"]
            assert not plan["missing_allow"] and self.clickable(plan,source) == selection
            assert all(key not in json.dumps(plan) for key in ("ProfileKey","secret-task","private path"))
            return plan["review"]["items"][0].get("timer_activity")
        try:
            # The new observations follow the terminal workflow receipt.
            assert time.time()*1000 >= edge+6
            ignored = [record(1, PROFILES[0],1,2), record(2,PROFILES[1],-9,-1),
                       record(3,PROFILES[1],5,1), record(4,PROFILES[1],1,2,tasks=["secret-task"]),
                       record(5,PROFILES[1],86400000,86400001)]
            assert check(dict(schema=1,runs=ignored),"no_match") is None
            overlap = record(6,PROFILES[1],-1,1)
            matched = record(7,PROFILES[1],2,4,tasks=["Award","Fight"])
            activity = check(dict(schema=1,runs=ignored+[overlap]),"review")
            assert activity["timing"]=="overlap" and activity["count"]==1
            activity = check(dict(schema=1,runs=ignored+[overlap,matched,matched]),"review")
            assert activity["timing"]=="after" and activity["state"]=="completed" and activity["count"]==2
            assert activity["matching_tasks"]==["Award"] and "ended_at" in activity
            assert "Task types also completed by timers" in self.command("plan","--remaining")
            unclosed = record(8,PROFILES[1],6,None,"running",())
            activity = check(dict(schema=1,runs=[unclosed]),"review")
            assert activity["state"]=="unverified" and not activity["matching_tasks"] and "ended_at" not in activity
            assert check(dict(schema=99,runs=[]),"unavailable") is None
            assert saved==checkpoint.read_bytes()
            changed = dict(original,updated=original["created"]-10)
            checkpoint.write_text(json.dumps(changed),encoding="utf-8")
            assert check(dict(schema=1,runs=[matched]),"unknown_time") is None
        finally:
            checkpoint.write_bytes(saved)
            path.unlink(missing_ok=True)
        print("Native timers since interruption annotated only the selected profile without changing the request.")

    def clickable(self, plan, source):
        proc = subprocess.run([str(self.exe), "--test-review", source], input=json.dumps(plan),
                              capture_output=True, cwd=self.root, encoding="utf-8", timeout=15, check=True)
        return json.loads(proc.stdout)

    def mcp_cases(self):
        self.mode = "depot"
        with subprocess.Popen([self.exe, "--test-desktop"], cwd=self.root, text=True, encoding="utf-8",
                              stdout=subprocess.PIPE, stdin=subprocess.PIPE) as host:
            try:
                assert host.stdout.readline().strip() == "ready"
                request = json.dumps(ROTATE)
                denied = self.command("call", "maa_plan", request, ok=False)
                assert json.loads(denied)["code"] == "MCP_DISABLED"
                host.stdin.write("allow\n")
                host.stdin.flush()
                assert host.stdout.readline().strip() == "enabled"
                plan = json.loads(self.command("call", "maa_plan", request))
                assert plan["review"]["approval_count"] == 2
                assert not any(n in json.dumps(plan) for n in NAMES)
                stored=plan["start_request"]
                assert stored == dict(ROTATE,plan_id=stored["plan_id"])
                assert "start_request" not in json.loads(self.command("call","maa_plan",'{"scope":"profiles"}'))
                no_grant=json.loads(self.command("call","maa_plan",json.dumps(dict(ROTATE,allow=["medicine","stone"]))))
                assert not no_grant["missing_allow"] and "allow" not in no_grant["start_request"]
                def rejected(payload, code):
                    answer=json.loads(self.command("call","maa_start",json.dumps(payload),ok=False))
                    assert answer["code"]==code and "123****9997" not in json.dumps(answer),answer
                    assert not self.requests and not (self.root / "workflow.json").exists()
                rejected(ROTATE,"PLAN_REQUIRED")
                rejected(dict(stored,plan_id="0"*32),"PLAN_EXPIRED")
                rejected(dict(stored,profiles=PROFILES[::-1]),"PLAN_ARGUMENTS")
                rejected(dict(stored,preserve_inventory=True),"PLAN_ARGUMENTS")
                rejected(no_grant["start_request"],"RESOURCE_APPROVAL")
                rejected(dict(stored,allow=["medicine"]),"RESOURCE_APPROVAL")
                self.mode="review-one"
                current=json.loads(self.command("call","maa_plan"))
                assert current["tasks"][2]["settings"]["TimesLimit"]==1
                self.mode="review-thirty"
                rejected(current["start_request"],"PLAN_CHANGED")
                self.mode="review-one"
                rejected(current["start_request"],"PLAN_EXPIRED")
                one=json.loads(self.command("call","maa_plan"))["start_request"]
                self.mode="different-address"
                rejected(one,"PLAN_CHANGED")
                self.mode=""
                old=json.loads(self.command("call","maa_plan",request))["start_request"]
                self.program=dict(running_version="v6.23.3",state="restart_pending",target_version="v6.23.4")
                pending=json.loads(self.command("call","maa_plan",request))
                assert pending["review"]["program_update"]["target_version"]=="v6.23.4"
                assert "program_update" not in pending["start_request"] and "private" not in str(pending)
                refused=json.loads(self.command("call","maa_start",json.dumps(old),ok=False))
                assert refused["code"]=="PLAN_CHANGED" and refused["reason"]=="pending_update_changed"
                rejected(old,"PLAN_EXPIRED")
                self.program["target_version"]="v6.23.5"
                rejected(pending["start_request"],"PLAN_CHANGED")
                future=json.loads(self.command("call","maa_plan",request))
                assert not future["review"]["program_update"]["known_version"]
                self.program=None
                rejected(future["start_request"],"PLAN_CHANGED")
                print("Pending update appeared, changed target or disappeared. Old reviews did not submit tasks.")
                pair=json.loads(self.command("call","maa_plan",request))["start_request"]
                self.mode="alt-login"
                rejected(pair,"PLAN_CHANGED")
                self.mode="busy"
                assert "start_request" not in json.loads(self.command("call","maa_plan"))
                self.mode = "collision"
                conflict = json.loads(self.command("call", "maa_plan", request, ok=False))
                assert conflict["code"] == "PROFILE_CONFLICT"
                assert "start_request" not in conflict
                assert conflict["review"]["items"][0]["conflicts_with"] == [PROFILES[1]]
            finally:
                host.stdin.write("exit\n")
                host.stdin.flush()
                host.wait(timeout=8)
        assert not self.requests
        self.mode=""
        assert json.loads(self.command("call","maa_start",json.dumps(stored),ok=False))["code"]=="DESKTOP_REQUIRED"

    def reviewed_runs(self):
        self.mode,self.profile="cost","默认"
        self.requests.clear()
        with subprocess.Popen([self.exe,"--test-desktop"],cwd=self.root,text=True,encoding="utf-8",
                              stdin=subprocess.PIPE,stdout=subprocess.PIPE) as host:
            try:
                assert host.stdout.readline().strip()=="ready"
                host.stdin.write("allow\n")
                host.stdin.flush()
                assert host.stdout.readline().strip()=="enabled"

                def call(action,request,ok=True):
                    return json.loads(self.command("call","maa_"+action,json.dumps(request),ok=ok))

                def finish(request,state):
                    accepted=call("start",request)
                    assert accepted["state"]=="queued",accepted
                    job,record=self.await_terminal_record(accepted["id"],30)
                    assert job["state"]==state and job["id"]==accepted["id"],job
                    assert request["plan_id"].encode() not in record
                    assert not any(n.encode() in record for n in NAMES)
                    duplicate=call("start",request,False)
                    assert duplicate["code"]=="PLAN_SUBMITTED" and duplicate["workflow"]==dict(state=state,id=job["id"])
                    public=call("status",{})["workflow"]
                    assert not any(k in public for k in ("profile_pins","plan_submission","request","roster_pin"))
                    return job

                preview=call("plan",ROTATE)
                assert preview["missing_allow"]==["stone"]
                ready=preview["start_request"]
                assert call("start",ready,False)["code"]=="RESOURCE_APPROVAL"
                job=finish(dict(ready,allow=["stone"]),"completed")
                assert job["completed"]==[1,2] and self.profile=="默认"
                assert [r.get("mode") for r in self.requests if r["action"]=="start"]==["switch","remaining"]*2
                self.requests.clear()
                self.mode=""
                known=call("plan",dict(scope="all",task="Award",expected_accounts=NAMES[:1]))
                assert not any(n in json.dumps(known) for n in NAMES)
                chosen=known["start_request"]
                assert set(chosen)=={"scope","task","plan_id"} and known["review"]["expected_count"]==1
                assert not self.requests
                job=finish(chosen,"needs_attention")
                assert "roster_pin" in job and "预期" in job["error"] and not self.requests
                matched=call("plan",dict(scope="all",task="Award",expected_accounts=NAMES[::-1]))
                job=finish(matched["start_request"],"completed")
                assert job["completed"]==[1,2] and len(self.requests)==4
                print("Reviewed previews kept fresh approvals and private rosters across one-shot MCP clients.")
            finally:
                host.stdin.write("exit\n")
                host.stdin.flush()
                host.wait(timeout=8)

    def protected_page(self,tail=None):
        self.requests.clear()
        self.mode,self.profile="review-one","默认"
        old=(self.root/"workflow.json").read_bytes()
        with subprocess.Popen([self.exe,"--test-protected-page"],cwd=self.root,encoding="utf-8",
                              stdin=subprocess.PIPE,stdout=subprocess.PIPE) as host:
            try:
                def page(op,args):
                    host.stdin.write(json.dumps(dict(op=op,input=args))+"\n")
                    host.stdin.flush()
                    line=host.stdout.readline()
                    if self.error: raise self.error
                    assert line,("No fixture response",op,host.poll())
                    return json.loads(line)

                def complete(selected):
                    queued=page("submit",selected)
                    assert queued["state"]=="queued",queued
                    job,_=self.await_terminal_record(queued["id"],35)
                    assert job["state"]=="completed" and queued["id"]==job["id"],job
                    assert page("submit",selected)["code"]=="PLAN_SUBMITTED"
                    return [r for r in self.requests if r["action"]=="start"]

                if tail is not None:
                    self.mode="protected"
                    expected=dict(remaining_from=tail)
                    stale=page("preview",expected)["selection"]
                    assert stale["profiles"]==PROFILES[1:] and stale["preserve_inventory"]
                    assert page("intervene",{})["ok"]
                    assert page("submit",stale)["code"]=="PLAN_CHANGED" and not self.requests
                    assert old==(self.root/"workflow.json").read_bytes()
                    tail_runs=complete(page("preview",expected)["selection"])
                    assert [r["mode"] for r in tail_runs]==["switch","remaining"]
                    assert all(r["expected_profile"]==PROFILES[1] for r in tail_runs)
                    old=(self.root/"workflow.json").read_bytes()
                    self.requests.clear()
                    self.mode="review-one"
                for request in (dict(scope="current"),dict(scope="profiles",preserve_inventory=True),ROTATE):
                    assert page("preview",request)["selection"] is None
                # The read-only inventory never selects anyone. A local protected
                # selection is bound to the exact order and a single review.
                picked=dict(scope="profiles",profiles=PROFILES[::-1],preserve_inventory=True)
                self.mode="collision"
                assert page("preview",picked)["selection"] is None
                self.mode="protected"
                choice=page("preview",picked)["selection"]
                assert choice and choice==dict(picked,plan_id=choice["plan_id"])
                assert page("wrong_channel",choice)["code"]=="PLAN_EXPIRED"
                assert page("submit",dict(choice,profiles=PROFILES))["code"]=="PLAN_ARGUMENTS"
                assert page("submit",choice)["code"]=="PLAN_EXPIRED"
                for extra in (dict(allow=["stone"]),dict(overrides={}),dict(preserve_inventory=False),
                              dict(profiles=[]),dict(profiles=[PROFILES[0]]*2)):
                    ticket=page("preview",picked)["selection"]
                    assert not page("submit",dict(ticket,**extra))["ok"]
                    assert page("submit",ticket)["code"]=="PLAN_EXPIRED"
                stale=page("preview",picked)["selection"]
                self.mode="alt-login"
                assert page("submit",stale)["code"]=="PLAN_CHANGED"
                assert not self.requests and old==(self.root/"workflow.json").read_bytes()
                self.mode="protected"
                # This mock rotates the core log midway through the B callback.
                # With no initial file, its new backup has no verifiable identity.
                # It must never supply proof for a daily queue or cause a replay.
                self.log.unlink(missing_ok=True)
                first=page("preview",picked)["selection"]
                accepted=page("submit",first)
                incomplete,_=self.await_terminal_record(accepted["id"],35)
                assert incomplete["state"]=="failed" and not incomplete["completed"]
                assert "切号证据" in incomplete["error"]
                check=self.call("status",{"view":"brief"})["workflow"]["progress"]
                assert check["confirmed"]==0 and check["not_started"]==1 and not check["can_preview_remaining"]
                assert check["items"][0]["review_step"]==dict(operation="switch",state="result_unknown",
                    switch_confirmed=False,next_action="check_account")
                assert "Check the account" in self.command("status","--brief")
                assert not any(k in json.dumps(check) for k in (*NAMES,"AccountName","taskid","receipt","asst.log"))
                assert page("submit",first)["code"]=="PLAN_SUBMITTED"
                assert [r["mode"] for r in self.requests if r["action"]=="start"]==["switch"]
                # Restart the synthetic host with an existing log. A fresh review
                # can now verify that very file across the same rotation.
                self.requests.clear()
                self.profile,self.run,self.pid="默认",{},self.pid+1
                assert self.log.exists()
                local_runs=complete(page("preview",picked)["selection"])
                assert [r["expected_profile"] for r in local_runs]==[PROFILES[1]]*2+[PROFILES[0]]*2
                assert [r["mode"] for r in local_runs]==["switch","remaining"]*2
                assert all(r["action"] not in ("sync","accounts") for r in self.requests)
                assert [[t["type"] for t in r["queue"]] for r in local_runs[1::2]]==[["Award","Mall"],["Award","Fight"]]
                assert local_runs[1]["overrides"]["Mall.Shopping"] is False
                assert local_runs[3]["overrides"]["Fight.UseStone"] is False
                assert self.profile=="默认"
                self.requests.clear()
                one=dict(picked,profiles=PROFILES[:1])
                subset=complete(page("preview",one)["selection"])
                assert [r["expected_profile"] for r in subset]==[PROFILES[0]]*2
                assert self.profile=="默认"
                self.requests.clear()
                old=(self.root/"workflow.json").read_bytes()
                print("Explicit protected profile picks preserved order and rejected replay, edits and stale identities.")
                current=dict(scope="current",preserve_inventory=True)
                self.mode="busy"
                assert page("preview",current)["selection"] is None
                self.mode="review-one"
                selected=page("preview",current)["selection"]
                assert selected==dict(current,plan_id=selected["plan_id"])
                assert page("wrong_channel",selected)["code"]=="PLAN_EXPIRED"
                self.mode="review-thirty"
                assert page("submit",selected)["code"]=="PLAN_CHANGED"
                assert not self.requests and old==(self.root/"workflow.json").read_bytes()
                self.mode="review-one"
                selected=page("preview",current)["selection"]
                assert page("intervene",{})["ok"]
                assert page("submit",selected)["code"]=="PLAN_CHANGED"
                selected=page("preview",current)["selection"]
                assert not page("submit",dict(selected,allow=["stone"]))["ok"]
                assert not page("submit",selected)["ok"]
                assert not self.requests
                daily,=complete(page("preview",current)["selection"])
                assert daily["mode"]=="daily" and daily["queue"][-1]["settings"]["TimesLimit"]==1
                assert daily["overrides"]["Fight.UseStone"] is False
                self.requests.clear()
                self.mode="protect"
                both=dict(scope="all",preserve_inventory=True)
                selected=page("preview",both)["selection"]
                assert selected==dict(both,plan_id=selected["plan_id"]) and not self.requests
                actions=complete(selected)
                assert [r["mode"] for r in actions]==["switch","remaining"]*2
                assert [r["action"] for r in self.requests].count("sync")==1
                for run in actions[1::2]:
                    assert {t["type"] for t in run["queue"]}=={"Fight","Recruit","Mall","Award"}
                    assert all(run["overrides"][k] is False for k in (
                        "Fight.UseMedicine","Fight.UseExpiringMedicine","Fight.UseStone","Award.FreeGacha",
                        "Mall.Shopping","Recruit.UseExpedited","Recruit.Level3Choose"))
                print("Local protected confirmation rejected stale and cross-client requests and ran each mock queue once.")
            finally:
                host.stdin.close()
                host.wait(timeout=10)


def check(dotnet):
    project = Path(__file__).resolve().parent / "cli-flow" / "AAFlowFixture.csproj"
    with tempfile.TemporaryDirectory(prefix="AA# review ") as folder:
        root = Path(folder)
        os.environ.update(DOTNET_ROOT=str(dotnet.parent), MAA_BRIDGE_DIR=str(root), MAA_GUI_EXE="")
        subprocess.run([dotnet, "build", project, "-c", "Release", "--artifacts-path", root / "out",
                        "--nologo", "-v:q"], check=True, timeout=180)
        exe, = (root / "out/bin").rglob("AAFlowFixture.exe")
        shutil.copy2(exe, exe.with_name("adb.exe"))
        box = PlanBox(root, exe)
        thread = threading.Thread(target=box.serve, daemon=True)
        thread.start()
        try:
            box.review_cases()
            box.mcp_cases()
            box.protected_cases()
            tail=box.remaining_cases()
            box.protected_page(tail)
            box.reviewed_runs()
            assert not box.error
        finally:
            box.quit.set()
            thread.join(3)
    print("Read-only plan, overlap, approvals, CLI, MCP and protected profile rotation passed.")


if __name__ == "__main__":
    check(Path(sys.argv[1]).resolve())
