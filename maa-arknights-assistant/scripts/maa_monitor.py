"""Observe the existing GUI without starting, stopping or retrying game tasks."""
import errno
import os
from pathlib import Path
import re
import sqlite3
import sys
import time

from maa_events import EventStore
from maa_progress import Tracker


def stall_seconds():
    """The default is intentionally longer than an ordinary battle."""
    try:
        seconds = int(os.environ.get("MAA_STALL_SECONDS", "600"))
    except ValueError:
        seconds = 600
    return min(21600, max(30, seconds))


def terminal_event(store, job):
    """The worker writes its own result even if the MCP host disconnected."""
    state, workflow = job.get("state"), job.get("id", "")
    if state not in ("failed", "needs_attention") or not re.fullmatch("[a-f0-9]{32}", workflow):
        return
    receipt = job.get("receipt", "")
    task = job.get("request", {}).get("task")
    kind = ("needs_attention" if state == "needs_attention" else
            "task_failed" if job.get("failed_receipt") == receipt and receipt else "workflow_failed")
    code = next((d.get("code") for d in job.get("diagnosis", {}).get("diagnoses", [])
                 if d.get("code") not in (None, "active")), None)
    event = dict(kind=kind, workflow_id=workflow, task=task, receipt_id=receipt, code=code)
    if kind == "task_failed" and store.receipt_failed(workflow, receipt):
        return
    key = f"receipt-failure:{receipt}:{workflow}:{task or 'Unknown'}" if kind == "task_failed" else "terminal:"+workflow
    store.publish(event, key)


class Monitor:
    """One observer per local mailbox; every MCP client reads its own cursor."""
    def __init__(self, root=None, *, tracker=None, rpc=None, clock=time.monotonic):
        import maa_agent as agent
        self.root = Path(root if root is not None else agent.DIR)
        self.store = EventStore(self.root)
        self.tracker = tracker if tracker is not None else Tracker(stall_after=stall_seconds())
        def registered_status(*args, **kwargs):
            return agent.verified_app(agent.rpc(*args, **kwargs), agent.get_app_path())
        self.rpc = rpc or registered_status
        self.clock = clock
        self.lease = self.disconnected = self.busy = None
        self.lost_reported = False
        self.next_poll = 0
        self.last_terminal = None
        self.pending = []

    def latest(self):
        return self.store.latest()

    def read(self, after=0, timeout=0, workflow_id=None):
        return self.store.read(after, timeout, workflow_id)

    def close(self):
        if self.lease is not None:
            self.lease.close()  # OS also releases this on an unclean process exit.
            self.lease = None

    def _leader(self):
        if self.lease is not None:
            return True
        f = (self.root/"monitor.lock").open("a+b")
        try:
            if os.name == "nt":
                import msvcrt
                f.seek(0)
                msvcrt.locking(f.fileno(), msvcrt.LK_NBLCK, 1)
            else:
                import fcntl
                fcntl.flock(f, fcntl.LOCK_EX | fcntl.LOCK_NB)
        except OSError as e:
            f.close()
            if e.errno in (errno.EACCES, errno.EAGAIN, errno.EDEADLK):
                return False
            raise
        self.lease = f
        return True

    def _flush(self):
        while self.pending:
            event, key = self.pending[0]
            self.store.publish(event, key)
            self.pending.pop(0)

    def observe(self, snapshot, job):
        """An active worker can reuse the status reply it already obtained."""
        if not self._leader():
            return
        self._flush()
        self.disconnected = None
        self.lost_reported = False
        run = snapshot.get("run") or {}
        same_gui = (job.get("target") or [])[:2] == [snapshot.get("platform"), snapshot.get("pid")]
        live_receipt = run.get("id") if run.get("state") in ("running", "pending", "starting") else None
        previous = self.busy
        self.busy = (snapshot.get("pid"), live_receipt, job.get("id") if same_gui and live_receipt
                     and job.get("receipt") == live_receipt else None) if snapshot.get("idle") is False else None
        for item in self.tracker.observe(snapshot):
            event = dict(item)
            key = event.pop("source_key")
            receipt = event.get("receipt_id")
            if not receipt and same_gui and job.get("receipt") and job.get("receipt")==run.get("id"):
                if live_receipt or (previous and previous[:2]==(snapshot.get("pid"),run.get("id"))):
                    receipt = event["receipt_id"] = job["receipt"]
            if same_gui and receipt and receipt == job.get("receipt"):
                event["workflow_id"] = job.get("id")
                if not event.get("task") or event.get("task") == "Unknown":
                    event["task"] = job.get("request", {}).get("task")
            if event["kind"] == "task_failed" and receipt:
                # One GUI receipt may cover several different failed queue items.
                key = f"receipt-failure:{receipt}:{event.get('workflow_id','')}:{event.get('task') or 'Unknown'}"
            self.pending.append((event, key))
        self._flush()

    def tick(self):
        import maa_agent as agent
        job = agent.read(self.root/"workflow.json", {}) or {}
        if job.get("state") in ("failed", "needs_attention") and self.last_terminal != job.get("id"):
            terminal_event(self.store, job)
            self.last_terminal = job.get("id")
        now = self.clock()
        if now < self.next_poll or not self.root.is_dir():
            return
        # Do not create a mailbox or launch the GUI on a machine with no bridge.
        if sys.platform != "darwin" and not (self.root/"windows.lock").exists() and self.lease is None:
            return
        self.next_poll = now + 2
        # The native Mac bridge has no startup lock marker. Probe it once
        # before creating any persistent observer file in an empty directory.
        probe = sys.platform == "darwin" and self.lease is None and not (self.root/"monitor.lock").exists()
        if not probe and not self._leader():
            return
        self._flush()
        try:
            snapshot = self.rpc("status", timeout=1.5)
        except (OSError, ValueError):
            if self.disconnected is None:
                self.disconnected = now
            if self.busy and not self.lost_reported and now - self.disconnected >= 15:
                pid, receipt, workflow = self.busy
                self.store.publish(dict(kind="bridge_unreachable", workflow_id=workflow, receipt_id=receipt,
                                        code="bridge"), f"lost:{pid}:{receipt}:{self.disconnected}")
                self.lost_reported = True
            if not self.busy:
                self.next_poll = now + 10
            return
        self.observe(snapshot, job)


def watch_session(pid=None):
    """CLI-only installations may run this alongside a manually started GUI."""
    monitor = Monitor()
    from contextlib import nullcontext
    import maa_agent as agent
    guard = agent.watch_windows_process(pid) if pid is not None else nullcontext(lambda ms: False)
    try:
        with guard as exited:
            if pid is not None and agent.rpc("status",timeout=2).get("pid") != pid:
                raise ValueError("指定 PID 与当前桥接版 MAA 不符")
            while not exited(0):
                try:
                    monitor.tick()
                except (OSError, ValueError, sqlite3.Error):
                    print("MAA 告警监视暂不可用，将重试", file=sys.stderr, flush=True)
                time.sleep(1)
    finally:
        monitor.close()


if __name__ == "__main__":
    import argparse
    parser=argparse.ArgumentParser(description="只读监视 MAA 并记录本地告警，Ctrl+C 结束")
    parser.add_argument("--pid",type=int,help="Windows 下随指定的 MAA 进程退出")
    args=parser.parse_args()
    if args.pid is not None and (sys.platform != "win32" or not 0 < args.pid <= 0xffffffff):
        parser.error("--pid 需要有效的 Windows 进程号")
    watch_session(args.pid)
