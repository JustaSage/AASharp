"""Opt-in stdio E2E with a fake GUI and a real 30-second stall (no game/device).

Run: python -B tests/alerts_e2e.py [--from-core-log /path/to/asst.log] [--report report.json]
Only a whitelisted task name is retained from an optional local TaskChainError.
"""
import argparse
import json
import os
from pathlib import Path
import queue
import subprocess
import sys
import tempfile
import threading
import time


SERVER = Path(__file__).resolve().parents[1] / "maa-arknights-assistant/scripts/mcp_server.py"
KIND_NAMES = set("StartUp Fight Roguelike Mall Award Infrast Recruit UserDataUpdate".split())


def sample_task(path):
    if path is None:
        return "Fight"
    marker = b"Assistant::append_callback | TaskChainError "
    with path.open("rb") as f:
        for line in f:
            if marker in line:
                try:
                    task = json.loads(line.split(marker, 1)[1]).get("taskchain")
                except (ValueError, UnicodeError):
                    continue
                if isinstance(task, str) and task in KIND_NAMES:
                    return task
    raise ValueError("No supported TaskChainError in the sample log")


def log_append(folder, kind, task, task_id, **other):
    data = dict(taskchain=task, taskid=task_id, **other)
    with (folder / "debug/asst.log").open("a", encoding="utf-8") as f:
        f.write("[INF] Assistant::append_callback | " + kind + " " + json.dumps(data) + "\n")


def fake_gui(folder):
    (folder / "windows.lock").touch()
    seen = set()
    while not (folder / "quit").exists():
        for request in folder.glob("request-*.json"):
            if request.name in seen:
                continue
            try:
                packet = json.loads(request.read_bytes())
            except FileNotFoundError:
                continue
            assert packet["action"] == "status", "Monitor must only look up status"
            busy = (folder / "rogue-running").exists()
            ident = packet["id"]
            reply = dict(ok=True, id=ident, platform="windows", pid=os.getpid(), idle=not busy,
                         maa_dir=str(folder), run={"state": "idle"}, tasks=[
                             {"type": "Roguelike", "status": "Running" if busy else "Idle"}])
            target = folder / ("response-" + ident + ".json")
            tmp = target.with_suffix(".tmp")
            tmp.write_text(json.dumps(reply), encoding="utf-8")
            tmp.replace(target)
            seen.add(request.name)
            if len(seen) == 2:
                (folder / "observed-twice").touch()
        time.sleep(.01)


class Client:
    def __init__(self, folder):
        self.inbox = queue.Queue()
        # The simulated GUI must never acquire or depend on the user's real registration.
        (folder / "sitecustomize.py").write_text(
            "import sys, types\nm = types.ModuleType('maa_app_path')\n"
            "m.get_app_path = lambda: None\nsys.modules['maa_app_path'] = m\n", encoding="utf-8")
        self.proc = subprocess.Popen(
            [sys.executable, "-B", str(SERVER)], encoding="utf-8", stdin=subprocess.PIPE,
            stdout=subprocess.PIPE, env=dict(os.environ, MAA_BRIDGE_DIR=str(folder), MAA_GUI_EXE="",
                                            MAA_STALL_SECONDS="30", PYTHONPATH=str(folder), PYTHONUTF8="1"), bufsize=1)
        def read():
            for line in self.proc.stdout:
                self.inbox.put(json.loads(line))
            self.inbox.put(None)
        self.reader = threading.Thread(target=read, daemon=True)
        self.reader.start()

    def send(self, msg):
        self.proc.stdin.write(json.dumps(dict(jsonrpc="2.0", **msg)) + "\n")
        self.proc.stdin.flush()

    def get(self, timeout):
        msg = self.inbox.get(timeout=timeout)
        assert msg is not None, f"MCP closed early ({self.proc.poll()})"
        return msg

    def init(self):
        self.send({"id": 1, "method": "initialize", "params": {
            "protocolVersion": "2025-11-25", "clientInfo": {"name": "alerts-e2e", "version": "1"}, "capabilities": {}}})
        reply = self.get(10)
        assert reply.get("id") == 1 and "logging" in reply["result"]["capabilities"], reply
        self.send({"method": "notifications/initialized"})
        self.send({"id": 2, "method": "logging/setLevel", "params": {"level": "info"}})
        reply = self.get(10)
        assert reply.get("id") == 2 and reply.get("result") == {}, reply

    @staticmethod
    def alert(msg, kind, level, task):
        assert msg.get("method") == "notifications/message" and "id" not in msg, msg
        params = msg["params"]
        event = params["data"]
        assert params["level"] == level and params["logger"] == "maa.monitor", msg
        assert event["kind"] == kind and event["task"] == task, msg
        assert type(event["id"]) is int and event["id"] > 0 and event["actions"], msg
        return event

    def replay(self):
        self.send({"id": 3, "method": "tools/call", "params": {
            "name": "maa_wait_event", "arguments": {"after": 0, "timeout": 0}}})
        msg = self.get(10)
        assert msg.get("id") == 3 and not msg["result"]["isError"], msg
        page = msg["result"]["structuredContent"]
        assert page["ok"] and not page["cursor_lost"] and page["events"], page
        return [(e["id"], e["kind"]) for e in page["events"]]

    def __enter__(self):
        return self

    def __exit__(self, *exc):
        self.proc.stdin.close()
        try:
            self.proc.wait(timeout=10)
        except subprocess.TimeoutExpired:
            self.proc.kill()
            self.proc.wait(timeout=5)
            raise
        finally:
            self.reader.join(timeout=2)
            self.proc.stdout.close()
        if not exc[0]:
            assert self.proc.returncode == 0


def wait_for(path):
    deadline = time.monotonic() + 10
    while not path.exists():
        if time.monotonic() >= deadline:
            raise TimeoutError("Fake GUI did not receive its baseline polls")
        time.sleep(.05)


def run(path):
    start = time.monotonic()
    task = sample_task(path)
    with tempfile.TemporaryDirectory(prefix="maa-alerts-e2e-") as tmp:
        folder = Path(tmp)
        (folder / "debug").mkdir()
        # This historical entry is before the monitor's baseline and must not be delivered.
        log_append(folder, "TaskChainError", "StartUp", 8)
        gui = subprocess.Popen([sys.executable, "-B", __file__, "--fake-gui", str(folder)])
        try:
            wait_for(folder / "windows.lock")
            with Client(folder) as client:
                client.init()
                wait_for(folder / "observed-twice")
                # No tools/call is sent before the three unsolicited notifications.
                log_append(folder, "TaskChainError", task, 11)
                failed = client.alert(client.get(10), "task_failed", "error", task)
                (folder / "rogue-running").touch()
                log_append(folder, "TaskChainStart", "Roguelike", 12)
                deadline = time.monotonic() + 45
                while True:
                    try:
                        msg = client.get(3)
                        break
                    except queue.Empty:
                        if time.monotonic() >= deadline:
                            raise TimeoutError("No stall notification")
                        log_append(folder, "SubTaskExtraInfo", "Roguelike", 0, what="ScreencapCost",
                                   details={"min": 32, "avg": 42, "max": 58})
                stalled = client.alert(msg, "stalled", "warning", "Roguelike")
                assert stalled["idle_seconds"] >= 30
                log_append(folder, "SubTaskExtraInfo", "Roguelike", 0, what="RoguelikeCombatEnd")
                resumed = client.alert(client.get(10), "progress_resumed", "info", "Roguelike")
                log_append(folder, "TaskChainCompleted", "Roguelike", 12)
                (folder / "rogue-running").unlink()
                expected = [(e["id"], e["kind"]) for e in (failed, stalled, resumed)]
                assert expected[0][0] < expected[1][0] < expected[2][0], expected
                assert client.replay() == expected
            with Client(folder) as reconnected:
                reconnected.init()
                assert reconnected.replay() == expected
        finally:
            (folder / "quit").touch()
            try:
                gui.wait(timeout=4)
            except subprocess.TimeoutExpired:
                gui.kill()
                gui.wait(timeout=4)
                raise
        assert gui.returncode == 0
    return dict(failure_source="sanitized local TaskChainError" if path else "synthetic TaskChainError",
                transport="stdio / MCP 2025-11-25", pushes=[failed, stalled, resumed], replay_after_restart=True,
                seconds=round(time.monotonic()-start, 2))


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--from-core-log", type=Path)
    parser.add_argument("--report", type=Path)
    parser.add_argument("--fake-gui", type=Path, help=argparse.SUPPRESS)
    args = parser.parse_args()
    if args.fake_gui:
        fake_gui(args.fake_gui)
    else:
        summary = json.dumps(run(args.from_core_log), indent=2, ensure_ascii=False)
        if args.report:
            args.report.write_text(summary+"\n", encoding="utf-8")
        print(summary)
