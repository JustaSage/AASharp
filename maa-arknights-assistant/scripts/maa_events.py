"""Durable local MAA alerts. Each consumer keeps its own last-read integer ID."""

from contextlib import closing
import hashlib
from pathlib import Path
import re
import sqlite3
import time


_ACTIONS = {
    "task_failed": ("maa_status", "maa_diagnose"),
    "workflow_failed": ("maa_status", "maa_diagnose"),
    "needs_attention": ("maa_status", "maa_diagnose"),
    "stalled": ("maa_status", "maa_diagnose"),
    "progress_resumed": ("maa_status",),
    "bridge_unreachable": ("maa_doctor", "maa_status"),
}
_TASKS = {"StartUp", "Fight", "Mall", "Infrast", "Recruit", "Award", "Roguelike",
          "UserDataUpdate", "Copilot", "Reclamation", "Depot", "Custom"}
_CODES = {"bridge", "authorization", "verification", "account", "permission", "version",
          "resolution", "screenshot", "touch", "stage", "sanity", "maintenance", "config",
          "connection", "incomplete", "hazards", "active", "playcover"}
_ID = re.compile(r"[0-9a-f]{32}")
_MAX_ID = 2**63 - 1


def _valid_id(value):
    return isinstance(value, str) and _ID.fullmatch(value) is not None


def _columns(event):
    if not isinstance(event, dict) or not isinstance(event.get("kind"), str) or event["kind"] not in _ACTIONS:
        raise ValueError("未知告警类型")
    task = event.get("task")
    code = event.get("code")
    idle = event.get("idle_seconds")
    return (event["kind"], task if isinstance(task, str) and task in _TASKS else "Unknown",
            event.get("workflow_id") if _valid_id(event.get("workflow_id")) else None,
            event.get("receipt_id") if _valid_id(event.get("receipt_id")) else None,
            idle if type(idle) is int and 0 <= idle <= _MAX_ID else None,
            code if isinstance(code, str) and code in _CODES else None)


class EventStore:
    KEEP = 512
    PAGE = 64

    def __init__(self, root):
        self.path = Path(root).absolute() / "alerts.sqlite3"

    def publish(self, event, dedup_key):
        values = _columns(event)
        if not isinstance(dedup_key, str) or not 0 < len(dedup_key) <= 4096:
            raise ValueError("需要有效的告警去重键")
        key = hashlib.sha256(dedup_key.encode("utf-8")).digest()
        self.path.parent.mkdir(mode=0o700, parents=True, exist_ok=True)
        with closing(sqlite3.connect(self.path, timeout=3)) as conn, conn:
            conn.execute("BEGIN IMMEDIATE")
            conn.execute("""CREATE TABLE IF NOT EXISTS events (
                id INTEGER PRIMARY KEY AUTOINCREMENT, dedup BLOB NOT NULL UNIQUE,
                created REAL NOT NULL, kind TEXT NOT NULL, task TEXT NOT NULL,
                workflow_id TEXT, receipt_id TEXT, idle_seconds INTEGER, code TEXT
            )""")
            if conn.execute("SELECT 1 FROM events WHERE dedup=?", (key,)).fetchone():
                return False
            row = conn.execute("""INSERT INTO events
                (dedup,created,kind,task,workflow_id,receipt_id,idle_seconds,code)
                VALUES (?,?,?,?,?,?,?,?)""", (key, time.time(), *values))
            conn.execute("DELETE FROM events WHERE id<=?", (row.lastrowid - self.KEEP,))
        return True

    def _snapshot(self, after, workflow_id, latest_only=False):
        low = high = 0
        rows = []
        if self.path.is_file():
            # A missing store is left missing. No database or journal is created on read.
            uri = self.path.as_uri() + "?mode=ro"
            with closing(sqlite3.connect(uri, uri=True, timeout=3)) as conn:
                conn.execute("BEGIN")
                if conn.execute("SELECT 1 FROM sqlite_master WHERE type='table' AND name='events'").fetchone():
                    low, high = conn.execute("SELECT coalesce(min(id),0),coalesce(max(id),0) FROM events").fetchone()
                    if not latest_only:
                        start = 0 if after > high else after  # Store was reset by the operator.
                        where = " AND workflow_id=?" if workflow_id else ""
                        args = (start, workflow_id) if workflow_id else (start,)
                        rows = conn.execute("SELECT id,created,kind,task,workflow_id,receipt_id,idle_seconds,code "
                                            "FROM events WHERE id>?" + where + " ORDER BY id LIMIT ?",
                                            (*args, self.PAGE + 1)).fetchall()
        if latest_only:
            return high
        events = []
        for row in rows[:self.PAGE]:
            event_id, created, kind, task, workflow, receipt, idle, code = row
            event = {"id": event_id, "created": created, "kind": kind, "task": task, "actions": list(_ACTIONS[kind])}
            event.update({k: v for k, v in (("workflow_id", workflow), ("receipt_id", receipt),
                                            ("idle_seconds", idle), ("code", code)) if v is not None})
            events.append(event)
        # A filtered reader may safely skip other workflows, but never skip the next
        # matching page. min/max and the returned rows came from one read transaction.
        return {"ok": True, "events": events, "next_cursor": events[-1]["id"] if len(rows) > self.PAGE else high,
                "cursor_lost": after > high or after < low - 1}

    def latest(self):
        return self._snapshot(0, None, latest_only=True)

    def receipt_failed(self, workflow, receipt):
        if not _valid_id(workflow) or not _valid_id(receipt) or not self.path.is_file():
            return False
        with closing(sqlite3.connect(self.path.as_uri()+"?mode=ro",uri=True,timeout=3)) as conn:
            conn.execute("BEGIN")
            if not conn.execute("SELECT 1 FROM sqlite_master WHERE type='table' AND name='events'").fetchone():
                return False
            return conn.execute("SELECT 1 FROM events WHERE kind='task_failed' AND workflow_id=? "
                                "AND receipt_id=? LIMIT 1",(workflow,receipt)).fetchone() is not None

    def read(self, after=0, timeout=0, workflow_id=None):
        if type(after) is not int or not 0 <= after <= _MAX_ID:
            raise ValueError("after 必须是非负整数游标")
        if type(timeout) is not int or not 0 <= timeout <= 25:
            raise ValueError("timeout 必须是 0 到 25 之间的整数秒")
        if workflow_id is not None and not _valid_id(workflow_id):
            raise ValueError("workflow_id 必须是有效的工作流 ID")
        deadline = time.monotonic() + timeout
        while True:
            result = self._snapshot(after, workflow_id)
            remaining = deadline - time.monotonic()
            if result["events"] or result["cursor_lost"] or remaining <= 0:
                return result
            after = result["next_cursor"]
            time.sleep(min(0.2, remaining))
