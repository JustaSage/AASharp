"""Exercise the compiled C# CLI and its detached workers in a private mailbox.

Run with Python 3.9+ and pass the dotnet.exe path, optionally followed by
--single-file to exercise the compressed self-contained Windows build.
Only the registration reader is replaced. No WPF, registry or Android access.
"""
import json
import os
from pathlib import Path
import shutil
import subprocess
import sys
import tempfile
import threading
import time


NAMES = ["123****1001", "123****1002"]
PROFILES = ["早班", "晚班"]
ADDRESS = "127.0.0.1:19999"
FIGHT = {"task": "Fight", "overrides": {
    "Fight.StagePlan": ["1-7"], "Fight.TimesLimit": 1, "Fight.EnableTimesLimit": True,
    "Fight.UseStone": False, "Fight.UseMedicine": False, "Fight.UseExpireMedicineForActivity": False}}
ALL = dict(FIGHT, scope="all", expected_accounts=NAMES[::-1])
ROTATE = {"scope": "profiles", "profiles": PROFILES}


class Mailbox:
    def __init__(self, root, exe):
        self.root, self.exe = root, exe
        (root / "fixture-only").touch()
        self.log = root / "gui/debug/asst.log"
        self.log.parent.mkdir(parents=True)
        self.pid, self.profile, self.run = 3400, "默认", {}
        self.requests = []
        self.mode = ""
        self.quit = threading.Event()
        self.error = None

    def snapshot(self, name):
        def task(kind, enabled=True, **fields):
            return dict(type=kind, enabled=enabled, settings=dict(IsEnable=enabled, **fields), status="Idle")
        account = NAMES[PROFILES.index(name)] if name in PROFILES else "private"
        if self.mode == "changed" and self.profile == name == PROFILES[0]:
            account = "123****9998"
        default = name == "默认"
        return dict(platform="windows", pid=self.pid, idle=self.run.get("state") != "running", profile=name,
                    client="Official", connection="adb", address=ADDRESS, maa_dir=str(self.log.parent.parent),
                    adb=str(self.exe.with_name("adb.exe")), auto_detect=False, detect_once=False, emulator="",
                    hazards=[], logs=[], run=self.run if name == self.profile else {},
                    tasks=[task("StartUp", AccountSwitchEnabled=True, AccountName=account),
                           task("Award", Award=True, FreeGacha=False),
                           task("Fight", not default, StagePlan=["CE-6"], TimesLimit=3, EnableTimesLimit=True,
                                UseStone=default or (self.mode == "cost" and name == PROFILES[1]),
                                UseMedicine=default, UseExpireMedicineForActivity=default)])

    def switch_log(self, account):
        prefix = f"[2026-01-02 12:00:00.123][INF][Px{self.pid}][Tx1] "
        lines = [prefix + "asst::Assistant::append_task StartUp " +
                 json.dumps(dict(account_name=account, client_type="Official"))]

        def emit(event, taskid=0, **fields):
            lines.append(prefix + "Assistant::append_callback | " + event + " " +
                         json.dumps(dict(taskchain="StartUp", taskid=taskid, **fields)))

        emit("TaskChainStart", 7)
        emit("SubTaskStart", subtask="AccountSwitchTask")
        if account == NAMES[0] and self.mode != "wrong":
            emit("SubTaskCompleted", subtask="ProcessTask", details={"task": "AccountManagerLoginButton"})
        else:
            observed = account if self.mode != "wrong" else "123****9999"
            emit("SubTaskExtraInfo", subtask="AccountSwitchTask", what="AccountSwitch", details={"account_name": observed})
        emit("SubTaskCompleted", subtask="AccountSwitchTask")
        emit("SubTaskCompleted", subtask="ProcessTask", details={"task": "Home"})
        emit("TaskChainCompleted", 7)
        # The second account rotates while its StartUp callback is in progress.
        if account == NAMES[1]:
            with self.log.open("a", encoding="utf-8") as f:
                f.write("\n".join(lines[:3]) + "\n")
            self.log.replace(self.log.with_name("asst.bak.log"))
            lines = lines[3:]
        with self.log.open("a", encoding="utf-8") as f:
            f.write("\n".join(lines) + "\n")

    def reply(self, request):
        action, key = request["action"], request["id"]
        reply = {"ok": True, "id": key}
        if action == "status":
            return dict(reply, **self.snapshot(self.profile))
        assert request["pid"] == self.pid
        if action == "profiles":
            return dict(reply, pid=self.pid, current=self.profile,
                        profiles=[dict(name=n, snapshot=self.snapshot(n)) for n in [*PROFILES, "默认"]])
        self.requests.append(request)
        if action == "stop":
            assert request["expected_receipt"] == self.run["id"]
            self.run["state"] = "stopped"
            return reply
        if action == "shutdown":
            assert self.pid == self.dummy.pid
            self.dummy.stdin.close()
            return dict(reply, state="close_requested", pid=self.pid)
        assert request["expected_profile"] == self.profile
        if action == "switch_profile":
            self.profile = request["profile"]
            self.pid += 1
            self.run = {}
            return dict(reply, state="restart_requested", pid=self.pid - 1, profile=self.profile)
        if action == "sync":
            assert self.mode == "daily" and request["accounts"] == NAMES
            return dict(reply, count=len(NAMES))
        assert action == "start" and request["client"] == "Official" and request["address"] == ADDRESS
        mode = request["mode"]
        if mode == "switch":
            assert "overrides" not in request
            if self.profile in PROFILES:
                assert request["account"] == NAMES[PROFILES.index(self.profile)]
            self.switch_log(request["account"])
        elif mode == "task":
            assert request["task"] == "Fight" and request["overrides"] == FIGHT["overrides"]
        else:
            assert mode == "remaining" and (self.mode == "daily" or self.profile in PROFILES)
        self.run = dict(id=key, state="running" if self.mode == "hold" else "completed", evidence=[mode])
        if self.mode == "stale":
            self.run["id"] = "stale-receipt"
        return reply

    def serve(self):
        seen = set()
        try:
            while not self.quit.wait(.01):
                for path in self.root.glob("request-*.json"):
                    if path.name in seen:
                        continue
                    try:
                        request = json.loads(path.read_text(encoding="utf-8"))
                    except (FileNotFoundError, PermissionError):
                        continue
                    seen.add(path.name)
                    key = request["id"]
                    assert path.name == f"request-{key}.json"
                    temp = self.root / f"{key}.part"
                    temp.write_text(json.dumps(self.reply(request)), encoding="utf-8")
                    temp.replace(self.root / f"response-{key}.json")
        except Exception as exc:
            self.error = exc

    def call(self, action, payload=None, success=True):
        proc = subprocess.run([str(self.exe), "--json", action, "-"], input=json.dumps(payload or {}), timeout=12,
                              cwd=self.root, capture_output=True, encoding="utf-8")
        if self.error:
            raise self.error
        assert proc.returncode == (0 if success else 1), (action, proc.stdout, proc.stderr)
        return json.loads(proc.stdout)

    def run_job(self, request, expected="completed"):
        self.requests.clear()
        submission = self.call("start", request)
        assert submission["state"] == "queued" and isinstance(submission["event_cursor"], int)
        deadline = time.monotonic() + 30
        stop = self.mode == "hold"
        while time.monotonic() < deadline:
            job = self.call("status")["workflow"]
            assert job["id"] == submission["id"]
            if stop and "receipt" in job:
                assert self.call("stop")["state"] == "stopping"
                stop = False
            if job["state"] in ("completed", "stopped", "failed", "needs_attention"):
                assert job["state"] == expected, job
                assert all(n not in json.dumps(job) for n in NAMES + ["123****9999"])
                return job
            time.sleep(.1)
        raise AssertionError(job)

    def desktop_handoff(self):
        self.requests.clear()
        self.mode = "hold"
        with subprocess.Popen([str(self.exe), "--test-desktop"], cwd=self.root, text=True,
                              stdin=subprocess.PIPE, stdout=subprocess.PIPE) as desktop:
            try:
                assert desktop.stdout.readline().strip() == "ready"
                assert self.call("desktop-status")["authorized"] is False
                denied = subprocess.run([str(self.exe), "--json", "--desktop", "start", "-"],
                                        input=json.dumps(FIGHT), capture_output=True, text=True, timeout=10)
                assert json.loads(denied.stdout)["code"] == "MCP_DISABLED" and not self.requests
                desktop.stdin.write("allow\n")
                desktop.stdin.flush()
                assert desktop.stdout.readline().strip() == "enabled"
                with subprocess.Popen([str(self.exe), "mcp"], cwd=self.root, encoding="utf-8",
                                      stdin=subprocess.PIPE, stdout=subprocess.PIPE) as client:
                    def rpc(i, method, **params):
                        client.stdin.write(json.dumps(dict(jsonrpc="2.0", id=i, method=method, params=params))+"\n")
                        client.stdin.flush()
                        while line := client.stdout.readline():
                            response = json.loads(line)
                            assert "error" not in response, response
                            if response.get("id") == i:
                                return response["result"]
                        raise AssertionError("unexpected EOF")
                    rpc(1, "initialize", protocolVersion="2025-11-25")
                    submitted = rpc(2, "tools/call", name="maa_start", arguments=FIGHT)["structuredContent"]
                    assert submitted["state"] == "queued", submitted
                    client.stdin.close()
                    assert client.wait(timeout=6) == 0
                for _ in range(40):
                    if self.run.get("state") == "running":
                        break
                    time.sleep(.1)
                assert self.run["state"] == "running"
                self.run["state"] = "completed"
                for _ in range(20):
                    job = self.call("status")["workflow"]
                    if job["state"] == "completed":
                        break
                    time.sleep(.2)
                assert job["worker_pid"] == desktop.pid and job["id"] == submitted["id"], job
                assert job["state"] == "completed" and len(self.requests) == 1
            finally:
                desktop.stdin.close()
                desktop.wait(timeout=10)
        self.mode = ""
        job.update(state="task", worker_pid=desktop.pid)
        (self.root / "workflow.json").write_text(json.dumps(job), encoding="utf-8")
        assert self.call("status")["workflow"]["state"] == "needs_attention"
        assert len(self.requests) == 1

    def exercise(self):
        assert self.call("plan", {"task": "Fight"})["missing_allow"] == ["medicine", "stone"]
        self.call("start", {"task": "Fight"}, success=False)
        self.call("start", {"task": "Fight", "overrides": {"Fight.TimesLimit": 0}}, success=False)
        assert not self.requests and not (self.root / "workflow.json").exists()
        assert self.call("plan", {})["tasks"][0]["settings"]["AccountSwitchEnabled"] is False
        assert self.run_job(FIGHT)["completed"] == [1]
        self.desktop_handoff()
        self.mode = "hold"
        self.run_job(FIGHT, "stopped")
        assert [r["action"] for r in self.requests] == ["start", "stop"]
        self.mode = ""
        job = self.run_job(ALL)
        assert [r["mode"] for r in self.requests] == ["switch", "task"] * 2
        assert [r["account_verification"] for r in job["receipts"][::2]] == ["current_ocr", "selected_row"]
        self.mode = "daily"
        assert self.run_job({"scope": "all"})["completed"] == [1, 2]
        assert [r.get("mode", r["action"]) for r in self.requests] == ["sync"] + ["switch", "remaining"] * 2
        self.mode = "stale"
        self.run_job(ALL, "failed")
        assert [r["mode"] for r in self.requests] == ["switch"]
        self.mode = ""
        self.run_job(dict(ALL, expected_accounts=[NAMES[0]]), "needs_attention")
        assert not self.requests
        self.mode = "wrong"
        failed = self.run_job(ALL, "failed")
        assert [r["mode"] for r in self.requests] == ["switch"]
        alerts = self.call("wait_event", {"workflow_id": failed["id"], "after": 0, "timeout": 2})
        assert [event["kind"] for event in alerts["events"]] == ["task_failed"], alerts
        self.mode = "cost"
        assert self.call("plan", ROTATE)["missing_allow"] == ["stone"]
        self.call("start", ROTATE, success=False)
        self.mode = ""
        assert not any(n in json.dumps(self.call("plan", ROTATE)) for n in NAMES)
        assert self.run_job(ROTATE)["completed"] == [1, 2]
        assert self.profile == "默认"
        assert [r.get("mode", r["action"]) for r in self.requests] == ["switch_profile", "switch", "remaining"] * 2 + ["switch_profile"]
        self.mode = "changed"
        self.run_job(ROTATE, "failed")
        assert [r["action"] for r in self.requests] == ["switch_profile"]
        # Pin and wait for a real, disposable process. EOF is the only shutdown signal.
        with subprocess.Popen([sys.executable, "-I", "-B", "-c", "import sys; sys.stdin.read()"],
                              stdin=subprocess.PIPE) as self.dummy:
            self.pid = self.dummy.pid
            self.call("shutdown", {"pid": self.pid + 1}, success=False)
            assert self.dummy.poll() is None
            assert self.call("shutdown", {"pid": self.pid})["state"] == "exited"
            assert self.dummy.wait(timeout=3) == 0


def check(dotnet, single_file=False):
    project = Path(__file__).resolve().parent / "cli-flow" / "AAFlowFixture.csproj"
    with tempfile.TemporaryDirectory(prefix="AA# CLI 测试 ") as tmp:
        root = Path(tmp)
        os.environ.update(DOTNET_ROOT=str(dotnet.parent), MAA_BRIDGE_DIR=str(root), MAA_GUI_EXE="")
        command = [str(dotnet), "publish" if single_file else "build", str(project),
                   "--artifacts-path", str(root / "out"), "--nologo", "-c", "Release", "-v:q"]
        if single_file:
            command.extend(["--self-contained", "true", "-p:PublishSingleFile=true",
                            "-p:IncludeNativeLibrariesForSelfExtract=true", "-p:EnableCompressionInSingleFile=true",
                            "-p:DebugType=none", "-o", str(root / "bundle")])
        subprocess.run(command, check=True, timeout=180)
        if single_file:
            exe, = (root / "bundle").iterdir()
            assert exe.name == "AAFlowFixture.exe"
            os.environ["DOTNET_BUNDLE_EXTRACT_BASE_DIR"] = str(root / "extract")
            os.environ.pop("DOTNET_ROOT", None)
            os.environ["PATH"] = os.path.join(os.environ["SystemRoot"], "System32")
        else:
            exe, = (root / "out/bin").rglob("AAFlowFixture.exe")
        shutil.copy2(exe, exe.with_name("adb.exe"))
        box = Mailbox(root, exe)
        subprocess.run([str(exe), "--test-emulators"], check=True, timeout=30)
        thread = threading.Thread(target=box.serve, daemon=True)
        thread.start()
        try:
            box.exercise()
        finally:
            box.quit.set()
            thread.join(3)
    print("C# worker, expense checks, cancellation, roster, OCR evidence, profile restoration and shutdown passed")


if __name__ == "__main__":
    check(Path(sys.argv[1]).resolve(), "--single-file" in sys.argv[2:])
