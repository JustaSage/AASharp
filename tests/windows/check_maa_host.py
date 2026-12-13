# SPDX-License-Identifier: CC0-1.0 OR AGPL-3.0-only
"""Exercise the published MCP client and the real startup hook in a mock MAA.

py -3 -B tests/windows/check_maa_host.py dotnet.exe mock/MAA.dll MaaGuiBridge.dll aa#.exe
No registration, installed MAA, Android device, or emulator is needed.
"""
import hashlib
import json
from datetime import datetime
import os
from pathlib import Path
import queue
import shutil
import subprocess
import sys
import tempfile
import threading
import time


def wait_for(read, accept, timeout=20):
    end = time.monotonic() + timeout
    last = None
    while time.monotonic() < end:
        try:
            last = read()
        except (FileNotFoundError, PermissionError, json.JSONDecodeError):
            pass
        else:
            if accept(last):
                return last
            if isinstance(last, dict) and last.get("state") in {"failed", "needs_attention", "stopped"}:
                raise AssertionError(last)
        time.sleep(.1)
    raise AssertionError(("timeout", last))


class MCP:
    def __init__(self, exe, folder, env):
        self.proc = subprocess.Popen([str(exe), "mcp"], env=env, cwd=folder, stdin=subprocess.PIPE,
                                     stdout=subprocess.PIPE, stderr=subprocess.PIPE)
        self.messages = queue.Queue()
        self.seq = 0

        def read():
            for line in self.proc.stdout:
                self.messages.put(json.loads(line))
            self.messages.put(None)

        self.reader = threading.Thread(target=read, daemon=True)
        self.reader.start()

    def __enter__(self):
        try:
            self.request("initialize", protocolVersion="2025-11-25", capabilities={},
                         clientInfo={"name": "host-fixture", "version": "1"})
            self.request("notifications/initialized", notify=True)
            return self
        except BaseException:
            self.__exit__(*sys.exc_info())
            raise

    def request(self, method, notify=False, **params):
        self.seq += 1
        req = dict(jsonrpc="2.0", method=method, params=params)
        if not notify:
            req["id"] = self.seq
        self.proc.stdin.write(json.dumps(req).encode() + b"\n")
        self.proc.stdin.flush()
        if notify:
            return
        while True:
            msg = self.messages.get(timeout=20)
            assert msg and "error" not in msg, msg
            if "id" in msg:
                assert msg["id"] == self.seq
                return msg["result"]

    def call(self, name, **args):
        result = self.request("tools/call", name="maa_" + name, arguments=args)
        return result["structuredContent"]

    def __exit__(self, *_):
        try:
            self.proc.stdin.close()
            assert self.proc.wait(timeout=10) == 0, self.proc.stderr.read()[:300]
        finally:
            if self.proc.poll() is None:
                self.proc.kill()
                self.proc.wait()
            self.reader.join(2)
            self.proc.stdout.close()
            self.proc.stderr.close()


def check(dotnet, mock, hook, exe, root):
    if mock.name != "MAA.dll" or "mock-hold-queue".encode("utf-16le") not in mock.read_bytes():
        raise ValueError("Build tests/windows/gui/MAA.csproj and pass that fixture's MAA.dll")
    gui, ipc = root / "mock GUI", root / "mailbox"
    gui.mkdir()
    ipc.mkdir()
    for path in mock.parent.iterdir():
        if path.is_file() and path.suffix in {".exe", ".dll", ".json"}:
            shutil.copy2(path, gui / path.name)
    app = gui / "MAA.exe"
    for flag in ("mock-profiles", "mock-host", "mock-fixed-adb", "mock-hold-queue", "mock-depot"):
        (ipc / flag).touch()
    env = {k: v for k, v in os.environ.items()
           if not k.upper().startswith(("MAA_", "AASHARP_", "DOTNET_", "PYTHON"))}
    env.update(MAA_BRIDGE_DIR=str(ipc), MAA_GUI_EXE=str(app), DOTNET_ROOT=str(dotnet.parent),
               DOTNET_BUNDLE_EXTRACT_BASE_DIR=str(root / "runtime"),
               PATH=str(Path(os.environ["SystemRoot"]) / "System32"))
    # Check the DLL loaded by this fixture is the exact payload shipped by the client.
    bundle = json.loads(subprocess.check_output([str(exe), "--bundle-info"], env=env, cwd=ipc, timeout=30))
    assert bundle.get("fixture"), "Publish with -p:AASharpFixture=true for mock mailboxes"
    assert bundle["bridge_sha256"] == hashlib.sha256(hook.read_bytes()).hexdigest(), bundle
    # PowerShell and subprocess callers wait for EOF after the CLI exits.
    # A long-lived WPF process must not retain either captured pipe.
    launch = subprocess.Popen([str(exe), "open", "--json"], env=env, cwd=ipc,
                              stdin=subprocess.DEVNULL, stdout=subprocess.PIPE, stderr=subprocess.PIPE)
    try:
        launch.wait(timeout=50)
        output, errors = launch.communicate(timeout=5)
        assert launch.returncode == 0 and not errors, (output, errors)
        active = json.loads(output)
        assert active["ok"] and active["connected"] and active["pid"] > 0, active
        with MCP(exe, ipc, env) as client:
            assert client.call("desktop_status")["pid"] == active["pid"]
        print("Captured CLI streams closed while the WPF host stayed running")
    finally:
        # The profile fixture waits on this sentinel instead of WPF shutdown.
        end = ipc / "mock-profiles-end"
        end.touch()
        def closed():
            with app.open("r+b"):
                return True
        wait_for(closed, bool, timeout=12)
        end.unlink()
    # Reading the history of a closed host must never reopen it. A saved
    # open interval from a terminated process is not a running queue.
    journal = ipc / "timer-history-v1.json"
    now_ms=int(time.time()*1000)
    def history_row(code,seconds):
        return dict(Id=code*32, Start=now_ms-1000*seconds, End=None, Result="running",
                    ProfileKey="a"*64,Tasks=[])
    journal.write_text(json.dumps(dict(schema=1,runs=[
        history_row("a",61),history_row("b",90000),history_row("c",-200),
        dict(history_row("d",50),Result="completed",End=now_ms,Tasks=["PRIVATE"]),
        dict(history_row("e",80),Result="completed",End=now_ms-90000,Tasks=["Award"])])),encoding="utf-8")
    before=journal.read_bytes()
    history=subprocess.run([str(exe),"--json","schedule","--recent"],env=env,cwd=ipc,
                           capture_output=True,check=True,timeout=30)
    offline=json.loads(history.stdout)
    assert not offline["online"] and len(offline["recent"]["runs"])==1,offline
    assert offline["recent"]["runs"][0]["state"]=="unverified" and b"PRIVATE" not in history.stdout
    snapshot=subprocess.run([str(exe),"--json","status","--recent"],env=env,cwd=ipc,
                            capture_output=True,check=True,timeout=30)
    past=json.loads(snapshot.stdout)
    assert past["confirmed"]==0 and past["other_timer_runs"]==1 and past["limited"]
    assert not past["items"] and b"PRIVATE" not in snapshot.stdout
    assert journal.read_bytes()==before and not (ipc/"workflow.json").exists()
    # A stale windows.lock is normal on exit. Check for attempted mailbox
    # requests rather than imposing a machine-dependent cold-start limit.
    assert (ipc/"windows.lock").exists()
    journal.write_text(json.dumps(dict(schema=1,runs=[
        dict(history_row("f",30),Result="completed",End=now_ms,Tasks=["Award"])])),encoding="utf-8")
    before=journal.read_bytes()
    def read_offline(*args,expected=0):
        started=time.monotonic()
        posted=False
        with subprocess.Popen([str(exe),"--json",*args],env=env,cwd=ipc,
                              stdout=subprocess.PIPE,stderr=subprocess.PIPE) as proc:
            while proc.poll() is None and time.monotonic()-started<20:
                if any(ipc.glob("request-*.json")):
                    posted=True
                time.sleep(.01)
            out,err=proc.communicate(timeout=10)
            assert not posted and proc.returncode==expected and not err, (args,posted,proc.returncode)
            return json.loads(out)
    assert not read_offline("schedule","--recent")["online"]
    old=read_offline("status","--recent")
    assert old["timer_confirmed"]==1 and "profile" not in old["items"][0]
    assert read_offline("status","--game-day","official")["reference_client"]=="Official"
    assert read_offline("status","--game-day",expected=1)["code"]=="GAME_CLOCK_REQUIRED"
    assert journal.read_bytes()==before and not (ipc/"workflow.json").exists()
    print("Closed host: stale lock, four offline history queries, no bridge request or workflow.",flush=True)
    journal.unlink()
    host_env = dict(env, MAA_GUI_BRIDGE="1", MAA_OLD_HOOKS="", DOTNET_STARTUP_HOOKS=str(hook),
                    AASHARP_HOST_EXE=str(exe), AASHARP_HOST_SHA256=hashlib.sha256(exe.read_bytes()).hexdigest())
    proc = subprocess.Popen([str(app), "--skip-startup-auto-run"], env=host_env, cwd=gui)

    def current():
        return json.loads((ipc / "workflow.json").read_bytes())

    def runs():
        return [json.loads(row) for row in (ipc / "mock-runs.jsonl").read_bytes().splitlines()]

    def host(mcp, pid):
        status = wait_for(lambda: mcp.call("desktop_status"), lambda row: row.get("ok"))
        assert status["private_maa"] and status["authorized"] and status["host"] == "MAA" and status["pid"] == pid, status

    def submit(mcp, **args):
        if "plan_id" not in args:
            args = mcp.call("plan", **args)["start_request"]
        result = mcp.call("start", **args)
        assert result.get("ok") and result["state"] == "queued", result
        assert result["stop_request"] == {"workflow_id":result["id"]}
        return result["id"]

    def finished(key):
        return wait_for(current, lambda j: j.get("id") == key and j.get("state") == "completed", timeout=55)

    try:
        with MCP(exe, ipc, env) as mcp:
            host(mcp, proc.pid)
            timers = mcp.call("schedule")
            assert timers["enabled_count"] == 2 and timers["next"]["slot"] == 1, timers
            assert timers["slots"][1]["temporary"] and timers["slots"][1]["shadowed_by"] == 1
            assert timers["wake_registration"] == "off" and "task_name" not in timers
            assert timers["native_schedule"] and timers["order"] == [1, 2]
            assert timers["last_timer_minute"].endswith("T00:00") and not timers.get("clock_behind")
            assert timers["recent"]["tracking"]=="available" and not timers["recent"]["runs"]
            assert "timer_observations" not in timers and "timer_tracking" not in timers
            assert timers["next"]["queue"]["account_mode"] == "configured"
            assert timers["next"]["queue"]["uses"] == ["medicine", "stone"]
            assert timers["next"]["game_day"]["reference_client"]=="Official"
            assert timers["next"]["game_day"]["server_offset"]=="+08:00"
            assert "timer_clients" not in timers and "game_day" not in timers["slots"][1]
            assert timers["slots"][1]["projection"] == "preempted"
            assert not any(name in json.dumps(timers) for name in ["original", "alternate", "never-export-this"])
            # Both paths use the very same queue. A direct, non-timer invocation
            # never becomes scheduled work even if it runs in the same minute.
            def timer_case(case):
                marker=ipc/("mock-time-"+case)
                marker.touch()
                wait_for(lambda: mcp.call("status"),lambda _:not marker.exists())
                details=mcp.call("schedule",view="recent")
                assert details["online"] and details["view"]=="recent" and "slots" not in details
                return details["recent"]
            assert timer_case("other")["runs"] == []
            successful=timer_case("completed")
            record=successful["runs"][0]
            assert record["state"]=="completed" and record["profile"]=="test" and record["started_at"]<=record["ended_at"],record
            assert set(record["tasks"])=={"StartUp","Award","DepotMaintain"}
            assert not any(key in json.dumps(successful) for key in ["never-export-this","profile_key","account_name"])
            # The same executable, mailbox and registration now have a live
            # owner. Lookup must resume without caching the previous absence.
            active_day=json.loads(subprocess.check_output([str(exe),"--json","status","--game-day"],
                cwd=ipc,env=env,timeout=15))
            assert active_day["reference_client"]=="Official" and active_day["client_source"]=="active_profile"
            local=json.loads(subprocess.check_output([str(exe),"--json","status","--recent"],
                cwd=ipc,env=env,timeout=15))
            assert local["timer_confirmed"]==1 and local["items"][0]["profile"]=="test"
            assert json.loads(subprocess.check_output([str(exe),"--json","schedule","--recent"],
                cwd=ipc,env=env,timeout=15))["online"]
            print("Reopened host: verified client, saved profile label and live timer status restored.",flush=True)
            assert timer_case("skipped")["runs"][0]["state"]=="unverified"
            assert timer_case("failed")["runs"][0]["state"]=="failed"
            assert timer_case("stopped")["runs"][0]["state"]=="stopped"
            assert timer_case("active")["runs"][0]["state"]=="running"
            closed=timer_case("finish")
            assert closed["runs"][0]["state"]=="completed" and len(closed["runs"])==5
            assert not (ipc / "workflow.json").exists() and not (ipc / "mock-runs.jsonl").exists()
            print("Only proven native timer calls counted, with independent result checks.",flush=True)
            preview = mcp.call("plan", scope="profiles")
            assert preview["ok"] and preview["review"]["approval_count"] == 2, preview
            assert preview["review"]["native_run_tracking"]
            check_day=preview["review"]["today"]
            assert preview["review"]["game_day"]["includes_native_timers"]
            assert all(i["game_day"]["reference_client"]=="Official" for i in preview["review"]["items"])
            assert check_day["includes_native_timers"]
            if record["ended_at"].startswith(check_day["date"]):
                profiles={row["profile"]:row for row in preview["review"]["items"]}
                assert check_day["matching_profiles"]==1 and "today" not in profiles["夜班 / B"]
                match,=profiles["test"]["today"]
                assert match["source"]=="maa_native_timer" and match["count"]==2
                assert match["matching_tasks"]==["Award","DepotMaintain"]
                assert match["last_match_at"]==closed["runs"][0]["ended_at"]
            reminder = preview["review"]["native_timers"]
            assert reminder["enabled_count"] == 2 and reminder["state"] == "upcoming"
            assert reminder["first"]["slot"] == 1 and reminder["first"]["profile_relation"] == "in_review"
            assert "plan_timers" not in json.dumps(preview) and "target" not in reminder["first"]
            assert timers["first_action"]["profile_relation"] == "profile" and "target" not in timers["first_action"]
            assert preview["missing_allow"] == ["medicine", "stone"]
            assert "never-export-this" not in json.dumps(preview) and "start_request" not in preview
            request = dict(scope="profiles", profiles=["test", "夜班 / B"])
            assert mcp.call("start", **request)["code"] == "PLAN_REQUIRED"
            guarded=mcp.call("plan", **request)["start_request"]
            assert mcp.call("start", **guarded)["code"] == "RESOURCE_APPROVAL"
            native=ipc/"mock-native-cycle"
            native.touch()
            idle=mcp.call("status")
            assert idle["gui"]["idle"] and not native.exists() and idle["activity"]["state"]=="idle"
            stale=mcp.call("start",**guarded)
            assert stale.get("code")=="PLAN_CHANGED",stale.get("code")
            assert not (ipc/"workflow.json").exists()
            print("A native queue finishing between two idle samples invalidated the earlier preview",flush=True)
            safe = mcp.call("plan", preserve_inventory=True, **request)
            assert safe["review"]["state"] == "ready"
            assert all(row["skipped"] == ["DepotMaintain"] for row in safe["review"]["items"])
            assert not (ipc / "workflow.json").exists() and not (ipc / "mock-runs.jsonl").exists()
            print("MCP reported depot refills from two real bridge snapshots and blocked an unapproved submission")
            one=mcp.call("plan", scope="current", task="Award")["start_request"]
            (ipc/"mock-connection-cycle").touch()
            assert mcp.call("status")["gui"]["idle"] and not (ipc/"mock-connection-cycle").exists()
        # The preview belongs to the WPF host, even if the first client ended.
        with MCP(exe, ipc, env) as mcp:
            key = submit(mcp, **one)
            wait_for(runs, lambda entries: len(entries) == 1)
            row = wait_for(current, lambda j: j.get("id") == key and j.get("receipt"))
            active=mcp.call("status")["activity"]
            assert active["state"]=="running" and active["stop_request"]==dict(workflow_id=key),active
            brief=mcp.call("status",view="brief")
            assert brief["live"] and brief["activity"]==active
            assert set(brief)=={"ok","view","live","workflow","activity"}
            assert set(brief["workflow"])=={"id","scope","state","progress"}
            assert brief["workflow"]["id"]==key and brief["workflow"]["progress"]["items"][0]["state"]=="active"
            assert not mcp.call("status",view="today")["items"]
            assert row["worker_pid"] == proc.pid and row["target"][1] == proc.pid, row
            assert row["worker_pid"] != mcp.proc.pid
        # The client is gone, and the mock still cannot finish until released.
        assert proc.poll() is None and current()["state"] == "task"
        (ipc / "mock-hold-queue").unlink()
        done = finished(key)
        assert done["worker_pid"] == proc.pid and done["completed"] == [1], done
        assert [r["evidence"] for r in done["receipts"]] == [["Award:Completed"]], done
        first_received=done["receipts"][0]["confirmed_time"]
        assert runs() == [dict(pid=proc.pid, profile="test", tasks=["AwardTask"])]
        print("MAA owns the worker and completes a single submission after MCP EOF", flush=True)

        # Both profiles use inert tasks and synthetic authentication callbacks.
        # No MCP client remains to drive either handoff or initiate a retry.
        (ipc / "mock-hold-core-tail").touch()
        with MCP(exe, ipc, env) as mcp:
            host(mcp, proc.pid)
            assert mcp.call("status")["workflow"]["progress"]["items"][0]["completed_tasks"] == ["Award"]
            assert mcp.call("start", **one)["code"] == "PLAN_SUBMITTED"
            assert mcp.call("start", **safe["start_request"])["code"] == "PLAN_CHANGED"
            rotation = mcp.call("plan", **request, preserve_inventory=True)["start_request"]
            key = submit(mcp, **rotation)
            wait_for((ipc / "mock-core-polled-after-idle").is_file, bool)
            # The GUI reports idle and StartUp has its completion callback, but
            # MaaCore would reject (or pick up) the following queue prematurely.
            pending = mcp.call("status")
            assert pending["workflow"]["id"] == key and pending["workflow"]["state"] == "switch", pending
            assert pending["workflow"]["progress"]["items"][0]["state"] == "active", pending
            assert "completed_tasks" not in pending["workflow"]["progress"]["items"][0]
            assert not pending["workflow"]["progress"]["can_preview_remaining"]
            assert not pending["gui"]["idle"] and pending["gui"]["run"]["state"] == "running", pending
            assert not pending["workflow"].get("receipts") and len(runs()) == 2, pending
        (ipc / "mock-hold-core-tail").unlink()
        done = finished(key)
        assert done["completed"] == [1, 2] and done["target"][2] == "test", done
        assert [r["mode"] for r in done["receipts"]] == ["switch", "remaining"] * 2, done
        assert [r["account_verification"] for r in done["receipts"] if r["mode"] == "switch"] == ["selected_row"] * 2
        calls = runs()[1:]
        assert [r["profile"] for r in calls] == ["test", "test", "夜班 / B", "夜班 / B"], calls
        assert [r["tasks"] for r in calls] == [["StartUpTask"], ["AwardTask"]] * 2, calls
        pids = [r["pid"] for r in calls]
        final = done["worker_pid"]
        assert pids[0] == pids[1] == proc.pid and pids[2] == pids[3] and len({pids[0], pids[2], final}) == 3
        assert done["target"][1] == final and proc.wait(timeout=6) == 0
        with MCP(exe, ipc, env) as mcp:
            host(mcp, final)
            status = mcp.call("status")["workflow"]
            assert status["progress"]["profile_return"]==dict(state="confirmed",source="aa_workflow")
            assert "hosted_origin" not in status and "handoff" not in status["progress"]
            duplicate = mcp.call("start", **rotation)
            assert duplicate["code"] == "PLAN_SUBMITTED" and duplicate["workflow"]["id"] == key
            assert "plan_submission" not in status and rotation["plan_id"] not in json.dumps(current())
            assert status["progress"]["confirmed"] == 2 and not status["progress"]["can_preview_remaining"]
            assert status["progress"]["timeline"]["source"] == "aa_workflow"
            assert all("confirmed_at" in i for i in status["progress"]["items"])
            assert [i["completed_tasks"] for i in status["progress"]["items"]] == [["StartUp","Award"]]*2
            assert all("submitted_tasks" not in r for r in status["receipts"])
            assert "profile_host" not in status and "profile_phases" not in status
            daily=mcp.call("status",view="today")
            assert daily["ok"] and "prior_receipts" in current() and "prior_receipts" not in status
            assert not any(k in json.dumps(daily) for k in ("never-export-this","profile_pins","receipt","allow","setup","workflow_id"))
            expected=[i["profile"] for i in reversed(status["progress"]["items"]) if i["confirmed_at"].startswith(daily["date"])]
            assert [i["profile"] for i in daily["items"] if i["scope"]=="profiles"]==expected
            first=int(datetime.fromtimestamp(first_received).date().isoformat()==daily["date"])
            assert daily["confirmed"]==len(expected)+first and daily["runs"]==int(bool(expected))+first
            if first:
                assert daily["items"][-1]["scope"]=="current" and daily["items"][-1]["completed_tasks"]==["Award"]
                assert "profile" not in daily["items"][-1]
            past=mcp.call("schedule")["recent"]
            assert len(past["runs"])==5 and past["runs"][0]["state"]=="completed",past
            latest=mcp.call("status",view="recent")
            timers=[item for item in past["runs"] if item["state"]=="completed"]
            assert latest["view"]=="recent" and latest["aa_confirmed"]==3 and latest["runs"]==2
            assert latest["timer_confirmed"]==len(timers)>0 and latest["other_timer_runs"]==5-len(timers)
            assert latest["confirmed"]==3+len(timers)==len(latest["items"])
            assert sorted(r["confirmed_at"] for r in latest["items"] if r["source"]=="maa_native_timer")==sorted(
                r["ended_at"] for r in timers)
            assert not any(k in json.dumps(latest) for k in ("never-export-this","ProfileKey","profile_pins","workflow_id"))
            print("AA# handoffs and MAA timer completions matched the independent 24-hour view.",flush=True)
            assert "never-export-this" not in (ipc/"timer-history-v1.json").read_text(encoding="utf-8")
            again=mcp.call("plan",scope="profiles",preserve_inventory=True)
            summary=again["review"]
            if summary["today"]["date"]==daily["date"] and len(expected)==2:
                assert summary["today"]["matching_profiles"]==2
                for item in summary["items"]:
                    kinds={r["source"]:r["matching_tasks"] for r in item["today"]}
                    assert kinds["aa_workflow"]==["Award"] and item["skipped"]==["DepotMaintain"]
                    if item["profile"]=="test" and record["ended_at"].startswith(daily["date"]):
                        assert kinds["maa_native_timer"]==["Award"]
            assert "start_request" not in again and not any(k in json.dumps(again) for k in
                ("ProfileKey","prior_receipts","never-export-this","profile_pins",key))
        assert len(runs()) == 5
        print("Verified two profile queues exactly once, fresh MAA owners, daily receipts and profile restoration")

        # Stop in the window after the restart acknowledgement and before the
        # successor exists. It must consume the cancellation without running.
        (ipc / "mock-hold-restart").touch()
        with MCP(exe, ipc, env) as mcp:
            host(mcp, final)
            key = submit(mcp, scope="profiles", profiles=["夜班 / B"], preserve_inventory=True)
            wait_for((ipc / "mock-restart-ready").is_file, bool)
            checkpoint = current()
            assert checkpoint["id"] == key and checkpoint["next_profile"] == "夜班 / B"
            assert checkpoint["hosted_handoff"] and not checkpoint["completed"]
            held=mcp.call("status",view="brief")
            frame=held["workflow"]["progress"]["handoff"]
            assert frame["phase"]=="switch_profile" and frame["state"]=="waiting" and frame["index"]==1,held
            assert frame["source"]=="saved_checkpoint" and frame["next_action"]=="check_status"
            assert held["live"] and held["activity"]["state"]=="workflow" and "profile_restart_pending" not in json.dumps(held)
            full=mcp.call("status")
            assert not full["gui"]["idle"] and "profile_restart_pending" not in full["gui"]
            assert full["workflow"]["progress"]["handoff"]==frame
            assert not any(k in json.dumps(held) for k in ("hosted_handoff","hosted_origin","next_profile","mac","worker_pid"))
            assert current()==checkpoint and len(runs())==5
            wrong = mcp.call("stop",workflow_id="0"*32)
            assert wrong["code"] == "WORKFLOW_CHANGED" and not (ipc / ("cancel-" + key)).exists()
            stop = mcp.call("stop",workflow_id=key)
            assert stop["ok"] and stop["state"] == "stopping", stop
            assert (ipc / ("cancel-" + key)).exists()
        (ipc / "mock-hold-restart").unlink()
        stopped = wait_for(current, lambda row: row["id"] == key and row["state"] == "stopped")
        assert not stopped["completed"] and "hosted_handoff" not in stopped and len(runs()) == 5
        print("A stop during the acknowledged handoff prevented all successor tasks")

        # Now stop exactly after the first queue. Reconnect a new MCP client.
        # The remaining profile should be runnable once, without replaying A.
        (ipc / "mock-restart-ready").unlink()
        (ipc / "mock-hold-restart").touch()
        with MCP(exe, ipc, env) as mcp:
            owner = wait_for(lambda: mcp.call("desktop_status"),
                             lambda r: r.get("ok") and r.get("pid") != final)
            batch = submit(mcp, scope="profiles", profiles=["夜班 / B", "test"], preserve_inventory=True)
            wait_for((ipc / "mock-restart-ready").is_file, bool)
            assert current()["completed"] == [1] and len(runs()) == 7
            assert mcp.call("stop")["state"] == "stopping"
        (ipc / "mock-hold-restart").unlink()
        stopped = wait_for(current, lambda r: r["id"] == batch and r["state"] == "stopped")
        with MCP(exe, ipc, env) as mcp:
            wait_for(lambda: mcp.call("desktop_status"),
                     lambda r: r.get("ok") and r.get("pid") != owner["pid"])
            w = mcp.call("status")["workflow"]
            assert w["id"] == batch and w["progress"]["can_preview_remaining"], w
            assert [i["state"] for i in w["progress"]["items"]] == ["completed", "not_started"]
            short=mcp.call("status",view="brief")
            assert short["workflow"]["progress"]==w["progress"] and short["workflow"]["id"]==batch
            assert not any(s in json.dumps(short) for s in ("never-export-this","hosted_handoff","AccountName","receipts"))
            assert "stop_request" not in short["activity"]
            plan = mcp.call("plan", remaining_from=batch)
            request = plan["remaining_request"]
            assert request == dict(scope="profiles", profiles=["test"], preserve_inventory=True, remaining_from=batch)
            done,=plan["review"]["rotation"]["completed_items"]
            assert done["profile"]=="夜班 / B" and done["rotation_index"]==1
            assert plan["review"]["items"][0]["rotation_index"]==2 and len(plan["runs"])==1
            assert not any(k in json.dumps(done) for k in ("allow","AccountName","never-export-this",batch))
            assert len(runs()) == 7 and not mcp.call("start", remaining_from=batch)["ok"]
            assert plan["review"]["timer_history"]["state"] == "no_match"
            # The new host actually observes a native timer, independently
            # of the AA# rotation. It must invalidate the old review and be
            # visible in the fresh preview without editing the AA# receipt.
            native = timer_case("completed")["runs"][0]
            assert native["profile"] == "test" and native["state"] == "completed"
            assert mcp.call("start", **plan["start_request"])["code"] == "PLAN_CHANGED"
            plan = mcp.call("plan", remaining_from=batch)
            assert plan["remaining_request"] == request and len(runs()) == 7
            assert plan["review"]["timer_history"]["state"] == "review"
            assert not plan["review"]["today"]["includes_native_timers"]
            assert not plan["review"]["game_day"]["includes_native_timers"]
            assert "maa_native_timer" not in json.dumps(plan["review"]["items"][0]["game_day"])
            assert "maa_native_timer" not in json.dumps(plan["review"]["items"][0].get("today"))
            activity = plan["review"]["items"][0]["timer_activity"]
            assert activity["state"] == "completed" and activity["timing"] == "after"
            assert activity["count"] == 1 and "Award" in activity["matching_tasks"]
            assert activity["started_at"] == native["started_at"]
            assert "ProfileKey" not in json.dumps(plan) and "never-export-this" not in json.dumps(plan)
            assert current()["completed"] == [1] and current()["id"] == batch
            print("A simulated native timer invalidated the old preview and appeared in the next one without changing the AA# receipt.")
            selected = plan["start_request"]
            assert selected == dict(request, plan_id=selected["plan_id"])
            key = submit(mcp, **selected)
            result = finished(key)
            assert result["continued_from"] == batch and result["completed"] == [1]
            projected=mcp.call("status",view="brief")["workflow"]
            assert projected["progress"]["confirmed"]==projected["progress"]["total"]==1
            assert projected["progress"]["profile_return"]["state"]=="confirmed"
            rotation=projected["progress"]["rotation"]
            assert rotation["confirmed"]==rotation["total"]==rotation["runs"]==2
            assert "earlier" not in rotation
            detail=mcp.call("status")["workflow"]["progress"]
            previous,=detail["rotation"]["earlier"]
            assert previous["rotation_index"]==1 and previous["profile"]=="夜班 / B"
            assert previous["confirmed_at"]==w["progress"]["items"][0]["confirmed_at"]
            assert previous["completed_tasks"]==w["progress"]["items"][0]["completed_tasks"]
            assert not any(k in json.dumps(detail) for k in ("never-export-this","ProfileKey","checksum",batch))
            assert projected["progress"]["items"][0]["rotation_index"]==2
            assert not any(k in json.dumps(projected) for k in ("rotation_trace","prior_receipts","checksum",batch))
            assert mcp.call("start", **selected)["code"] == "PLAN_SUBMITTED"
            assert mcp.call("start", **request)["code"] == "PLAN_REQUIRED"
        assert [r["profile"] for r in runs()[5:]] == ["夜班 / B"] * 2 + ["test"] * 2
        print("New MCP after interrupted host handoff ran only the untouched profile, once")
    finally:
        (ipc / "mock-hold-core-tail").unlink(missing_ok=True)
        (ipc / "mock-hold-queue").unlink(missing_ok=True)
        (ipc / "mock-hold-restart").unlink(missing_ok=True)
        (ipc / "mock-profiles-end").touch()
        try:
            proc.wait(timeout=10)
        except subprocess.TimeoutExpired:
            proc.kill()
            proc.wait()
        # Successors are started by the mock Bootstrapper. Wait until the last
        # apphost releases its private image before TemporaryDirectory cleanup.
        def released():
            app.unlink()
            return True
        wait_for(released, bool, timeout=12)


if __name__ == "__main__":
    dotnet = Path(shutil.which(sys.argv[1]) or sys.argv[1]).resolve()
    with tempfile.TemporaryDirectory(prefix="AA# 宿主测试 ") as tmp:
        check(dotnet, *(Path(p).resolve() for p in sys.argv[2:5]), Path(tmp))
