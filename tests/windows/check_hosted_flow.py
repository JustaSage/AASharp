# SPDX-License-Identifier: CC0-1.0 OR AGPL-3.0-only
"""Test handoffs with real process identities and a private file mailbox.

py -3 -B tests/windows/check_hosted_flow.py dotnet.exe
No registered MAA installation, WPF application or Android device is used.
"""
from check_cli_flow import Mailbox, PROFILES, ROTATE
import json
import os
from pathlib import Path
import shutil
import subprocess
import sys
import tempfile
import threading


class HostBox(Mailbox):
    def reply(self, request):
        if self.mode == "offline" and request["action"] == "status":
            return dict(ok=False, error="MAA 尚未就绪")
        if self.mode == "starting" and request["action"] == "status":
            self.mode = ""
            return dict(ok=False, error="MAA 尚未就绪")
        if request["action"] == "switch_profile":
            assert "handoff_token" not in request and len(request["handoff_id"]) == 32
            self.proc.stdin.write(json.dumps(request) + "\n")
            self.proc.stdin.flush()
            self.token = self.proc.stdout.readline().strip()
            assert len(bytes.fromhex(self.token)) == 32
        return super().reply(request)

    @property
    def job(self):
        return json.loads((self.root / "workflow.json").read_bytes())

    def host(self, token=None, request=ROTATE):
        self.token = None
        env = dict(os.environ, AASHARP_PROFILE_HANDOFF=token or "")
        with subprocess.Popen([str(self.exe), "--test-host"], cwd=self.root, env=env, encoding="utf-8",
                              stdin=subprocess.PIPE, stdout=subprocess.PIPE) as self.proc:
            self.pid = self.proc.pid
            try:
                self.proc.stdin.write(json.dumps({"request": request} if token is None else {}) + "\n")
                self.proc.stdin.flush()
                assert self.proc.wait(timeout=25) == 0
            finally:
                if self.proc.poll() is None:
                    self.proc.kill()
                    self.proc.wait()
        if self.error:
            raise self.error
        if self.token:
            assert self.token not in json.dumps(self.job)
        return self.job

    def exercise_host(self):
        initial = self.host()
        first = self.token
        assert first and initial["next_profile"] == PROFILES[0] and initial["completed"] == [], initial
        # A normal status observer must leave the signed checkpoint alone.
        public = self.call("status")["workflow"]
        assert public["state"] == "preparing" and first not in json.dumps(public), public
        assert public["progress"]["state"] == "running" and not public["progress"]["can_preview_remaining"]
        wait=public["progress"]["handoff"]
        assert wait["source"]=="saved_checkpoint" and wait["phase"]=="switch_profile" and wait["index"]==1
        assert wait["state"]=="waiting" and wait["next_action"]=="check_status" and "expires_at" in wait
        assert not any(k in public for k in ("hosted_origin","hosted_handoff","next_profile"))
        self.mode="offline"
        offline=self.call("status",{"view":"brief"},False)
        assert not offline["live"] and offline["code"]=="LIVE_STATUS_UNVERIFIED"
        assert offline["workflow"]["progress"]["handoff"]==wait
        assert offline["next_action"]==offline["activity"]["next_action"]=="check_status"
        assert not any(k in json.dumps(offline) for k in ("worker_pid","hosted_origin","hosted_handoff","next_profile",first))
        for args in (["status"],["status","--brief"]):
            result=subprocess.run([self.exe,"--text",*args],cwd=self.root,capture_output=True,encoding="utf-8",timeout=15)
            assert result.returncode==1 and "Waiting for MAA to switch to profile 1" in result.stdout, result
            assert "Open AA#" not in result.stdout and "Live status unavailable" in result.stdout
        assert self.job==initial and self.token==first
        self.mode=""
        assert self.host("a" * 64) == initial
        self.mode = "starting"
        mid = self.host(first)
        second = self.token
        assert second and mid["completed"] == [1] and mid["next_profile"] == PROFILES[1], mid
        switching=self.call("status",{"view":"brief"})["workflow"]["progress"]
        assert switching["confirmed"]==1 and switching["handoff"]["index"]==2
        assert switching["handoff"]["state"]=="waiting" and not switching["can_preview_remaining"]
        assert self.host(first) == mid  # consumed ticket cannot take over the next profile
        restore = self.host(second)
        assert self.token and restore["completed"] == [1, 2] and restore["next_profile"] == "默认", restore
        returning=self.call("status",{"view":"brief"})["workflow"]["progress"]
        assert returning["confirmed"]==returning["total"]==2 and returning["state"]=="running"
        assert returning["handoff"]["phase"]=="restore_profile" and returning["handoff"]["state"]=="waiting"
        assert "index" not in returning["handoff"] and "默认" not in json.dumps(returning,ensure_ascii=False)
        done = self.host(self.token)
        assert done["state"] == "completed" and done["target"][2] == "默认", done
        finished=self.call("status",{"view":"brief"})["workflow"]["progress"]
        assert "handoff" not in finished and finished["profile_return"]==dict(state="confirmed",source="aa_workflow")
        assert len({j["worker_pid"] for j in (initial, mid, restore, done)}) == 4
        assert [r.get("mode", r["action"]) for r in self.requests] == [
            "switch_profile", "switch", "remaining", "switch_profile", "switch", "remaining", "switch_profile"]
        assert len(done["receipts"]) == 4 and not done.get("hosted_handoff")

        # A completed queue is still completed if the last restart lands on
        # another profile. The alert must not blame the last successful receipt.
        self.requests.clear()
        self.host(request=dict(scope="profiles",profiles=PROFILES[:1]))
        pending=self.host(self.token)
        assert pending["next_profile"]=="默认" and pending["completed"]==[1]
        self.profile=PROFILES[0]
        interrupted=self.host(self.token)
        assert interrupted["state"]=="needs_attention" and interrupted["completed"]==[1]
        for view in (None, {"view":"brief"}):
            saved=self.call("status",view)["workflow"]["progress"]
            assert saved["profile_return"]["state"]=="unconfirmed" and saved["state"]=="queues_completed"
            assert saved["confirmed"]==saved["total"]==1 and not saved["can_preview_remaining"]
            assert saved["next_action"]=="check_run" and "handoff" not in saved
        for args in (["status"],["status","--brief"]):
            text=subprocess.check_output([self.exe,"--text",*args],cwd=self.root,encoding="utf-8",timeout=15)
            assert "Do not rerun the queues" in text and "Last run failed" not in text
        alert,=self.call("wait_event",dict(workflow_id=interrupted["id"],after=0,timeout=1))["events"]
        assert alert["kind"]=="needs_attention" and alert["code"]=="profile_return_unconfirmed" and "receipt_id" not in alert
        assert self.call("plan",dict(remaining_from=interrupted["id"]),False)["code"]=="REMAINING_UNAVAILABLE"
        assert [r["mode"] for r in self.requests if r["action"]=="start"]==["switch","remaining"]
        print("One completed queue, mismatched final profile, precise alert and no replay passed.")

        # Interrupt a real handoff after A. A separate observer can preview
        # the exact tail, but cannot auto-submit it nor reuse the old job ID.
        self.profile="默认"
        self.requests.clear()
        self.host()
        checkpoint = self.host(self.token)
        assert checkpoint["completed"] == [1] and checkpoint["next_profile"] == PROFILES[1]
        assert self.call("stop",{"workflow_id":checkpoint["id"]})["state"] == "stopping"
        cancelling=self.call("status",{"view":"brief"})
        assert cancelling["workflow"]["progress"]["handoff"]["state"]=="stopping"
        assert "stop_request" not in cancelling["activity"]
        stopped = self.host(self.token)
        assert stopped["state"] == "stopped" and stopped["completed"] == [1]
        stopped_id = stopped["id"]
        assert self.call("status")["workflow"]["progress"]["can_preview_remaining"]
        request = self.call("plan", {"remaining_from": stopped_id})["remaining_request"]
        assert request == {"profiles":PROFILES[1:], "scope":"profiles", "remaining_from":stopped_id}
        assert self.job == stopped
        complete = self.host(request=request)
        assert complete["state"] == "completed" and complete["continued_from"] == stopped_id
        resumed=self.call("status")["workflow"]
        assert "rotation_trace" not in resumed and resumed["progress"]["total"]==1
        assert resumed["progress"]["rotation"]["confirmed"]==resumed["progress"]["rotation"]["total"]==2
        assert resumed["progress"]["items"][0]["rotation_index"]==2
        assert self.call("stop",{"workflow_id":stopped_id},success=False)["code"] == "WORKFLOW_CHANGED"
        assert self.call("start", request, success=False)["code"] == "REMAINING_STALE"
        assert [r["expected_profile"] for r in self.requests if r["action"]=="start"] == [
            PROFILES[0], PROFILES[0], PROFILES[1], PROFILES[1]]
        print("Interrupted between hosts, then completed only the remaining profile")

        self.requests.clear()
        self.profile = "默认"
        self.host()
        assert self.call("stop")["state"] == "stopping"
        assert self.host(self.token)["state"] == "stopped"
        assert [r["action"] for r in self.requests] == ["switch_profile"]

        self.requests.clear()
        self.profile = "默认"
        self.host()
        self.mode = "changed"
        assert self.host(self.token)["state"] == "needs_attention"
        assert [r["action"] for r in self.requests] == ["switch_profile"]

        self.requests.clear()
        self.profile, self.mode = "默认", ""
        checkpoint = self.host()
        # A valid secret cannot authorize a different saved plan or a pending
        # submission. Even on expiry observers must not replay that work.
        path = self.root / "workflow.json"
        checkpoint["submission_pending"] = True
        path.write_text(json.dumps(checkpoint), encoding="utf-8")
        invalid=self.call("status",{"view":"brief"})["workflow"]["progress"]
        assert invalid["handoff"]["state"]=="unverified" and invalid["next_action"]=="check_run"
        assert self.host(self.token) == checkpoint
        checkpoint["hosted_handoff"]["expires"] = 1
        path.write_text(json.dumps(checkpoint), encoding="utf-8")
        lost=self.call("status")["workflow"]
        assert lost["state"] == "needs_attention"
        assert lost["progress"]["items"][0]["review_step"]==dict(
            operation="switch",state="submission_unknown",switch_confirmed=False,next_action="check_account")
        assert not lost["progress"]["can_preview_remaining"]
        assert [r["action"] for r in self.requests] == ["switch_profile"]


def check(dotnet):
    project = Path(__file__).resolve().parent / "cli-flow" / "AAFlowFixture.csproj"
    with tempfile.TemporaryDirectory(prefix="AA# hosted workflow ") as tmp:
        root = Path(tmp)
        os.environ.update(DOTNET_ROOT=str(dotnet.parent), MAA_BRIDGE_DIR=str(root), MAA_GUI_EXE="")
        subprocess.run([str(dotnet), "build", str(project), "--artifacts-path", str(root / "out"),
                        "--nologo", "-c", "Release", "-v:q"], check=True, timeout=180)
        exe, = (root / "out/bin").rglob("AAFlowFixture.exe")
        shutil.copy2(exe, exe.with_name("adb.exe"))
        box = HostBox(root, exe)
        thread = threading.Thread(target=box.serve, daemon=True)
        thread.start()
        try:
            box.exercise_host()
        finally:
            box.quit.set()
            thread.join(3)
    print("MAA host signed handoffs, replay rejection, restoration, cancellation and config drift passed")


if __name__ == "__main__":
    check(Path(shutil.which(sys.argv[1]) or sys.argv[1]).resolve())
