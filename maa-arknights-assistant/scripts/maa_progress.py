"""Detect progress from desktop GUI snapshots and newly appended MaaCore callbacks."""
import hashlib
import json
import os
from pathlib import Path
import re
import time
from collections import deque


_TASKS = set("StartUp CloseDown Fight Mall Recruit Infrast Award Roguelike UserDataUpdate Copilot SSSCopilot ParadoxCopilot "
             "Depot OperBox Reclamation Custom SingleStep VideoRecognition Debug".split())
_CALLBACK = re.compile(rb"^(?:\[[^\[\]\r\n]{1,90}\]\s*){0,12}Assistant::append_callback\s*\|\s*"
                       rb"(TaskChainStart|TaskChainError|TaskChainCompleted|TaskChainStopped|"
                       rb"SubTaskCompleted|SubTaskExtraInfo)\s+(\{.*\})\s*$")
# v6.23.3 ProcessTask names from the callback schema and resource/tasks/Roguelike.
# Retry, recognition, timestamp, click coordinates and exec_times are not progress.
_ROGUE_NODES = set("StartExplore NextLevel StageTraderEnter StageSafeHouseEnter StageEncounterEnter "
                   "StageCombatOpsEnter StageEmergencyOps StageDreadfulFoe MissionCompletedFlag "
                   "MissionFailedFlag StageTraderInvestSystemFull ExitThenAbandon".split())
_OTHER_NODES = set("StartButton2 MedicineConfirm StoneConfirm RecruitConfirm RecruitNowConfirm "
                   "InfrastDormDoubleConfirmButton".split())
_ROWS = {"inprogress": "running", "running": "running", "completed": "done", "success": "done",
         "error": "failed", "failure": "failed"}
_MAX_LINE = 256 * 1024


def _key(*parts):
    return hashlib.sha256(json.dumps(parts, ensure_ascii=True, separators=(",", ":")).encode()).hexdigest()


def _task(value):
    return value if isinstance(value, str) and value in _TASKS else "Unknown"


def _logpath(snapshot):
    if snapshot.get("platform") == "macos":
        return Path.home() / "Library/Containers/com.hguandl.MeoAsstMac/Data/Library/Application Support/debug/asst.log"
    folder = snapshot.get("maa_dir")
    if snapshot.get("platform") == "windows" and isinstance(folder, str) and Path(folder).is_absolute():
        return Path(folder) / "debug/asst.log"
    return None


class _Tail:
    """Close the handle between polls so an upstream Windows logger can rotate it."""
    def __init__(self):
        self.first = True
        self.file = None
        self.pos = 0
        self.anchor = self.partial = b""
        self.drop = False

    def read(self, path):
        first = self.first
        if path is None:
            return
        try:
            if path.is_symlink():
                return
            with path.open("rb") as f:
                st = os.fstat(f.fileno())
                ident = (st.st_dev, st.st_ino)
                if self.file and self.file != ident and path.name == "asst.log":
                    # MaaCore renames the old file to this exact name. Drain only
                    # our previous file, never a historical backup on first attach.
                    backup = path.with_name("asst.bak.log")
                    try:
                        old = backup.stat()
                        if not backup.is_symlink() and (old.st_dev, old.st_ino) == self.file:
                            yield from self.read(backup)
                    except OSError:
                        pass
                changed = ident != self.file or st.st_size < self.pos
                if not changed and self.anchor:
                    f.seek(self.pos - len(self.anchor))
                    changed = f.read(len(self.anchor)) != self.anchor  # truncated and already regrown
                if changed or first:
                    self.file, self.pos = ident, st.st_size if first else 0
                    self.partial, self.drop = b"", False
                    if first and self.pos:
                        f.seek(self.pos-1)
                        self.drop = f.read(1) != b"\n"  # discard the old incomplete line
                f.seek(self.pos)
                self.first = False
                end = st.st_size  # never chase a file that is being written
                while self.pos < end:
                    data = f.readline(min(_MAX_LINE, end-self.pos))
                    if not data:
                        break
                    start = self.pos - len(self.partial)
                    self.pos += len(data)
                    if len(self.partial)+len(data) > _MAX_LINE:
                        self.drop = True
                    if not self.drop:
                        self.partial += data
                    if data.endswith(b"\n"):
                        line, self.partial = self.partial, b""
                        if not self.drop:
                            yield ident, start, line
                        self.drop = False
                f.seek(max(0, self.pos-64))
                self.anchor = f.read(min(self.pos, 64))
        except FileNotFoundError:
            # A file that demonstrably did not exist will have only new data
            # when created. Permission errors leave the initial EOF baseline pending.
            self.first = False
        except (OSError, ValueError):
            return


def _milestone(kind, task, value):
    details = value.get("details")
    details = details if isinstance(details, dict) else {}
    if kind == "SubTaskCompleted" and value.get("subtask") == "ProcessTask":
        node = details.get("task")
        if not isinstance(node, str):
            return None
        node = node.rsplit("@", 1)[-1].split("-", 1)[0]
        if node in (_ROGUE_NODES if task == "Roguelike" else _OTHER_NODES):
            return node
    if kind == "SubTaskExtraInfo":
        what = value.get("what")
        if task == "Roguelike" and what == "StageInfo":
            name = details.get("name")
            if isinstance(name, str) and 0 < len(name) <= 256:
                return _key("stage", name)  # never retain or return recognized text
        if task == "Roguelike" and what == "RoguelikeCombatEnd":
            return "battle-end"
        if task == "Infrast" and what == "EnterFacility":
            facility, index = details.get("facility"), details.get("index")
            if isinstance(facility, str) and len(facility)<=60 and type(index) is int:
                return _key(what, facility, index)
        if task == "Fight" and what == "StageDrops":
            stats = details.get("stats")
            counts = [(s["itemId"], s["quantity"]) for s in stats[:128] if isinstance(s, dict)
                      and isinstance(s.get("itemId"), str) and len(s["itemId"])<=64 and type(s.get("quantity")) is int
                      ] if isinstance(stats, list) else []
            return _key(what, sorted(counts), details.get("cur_times") if type(details.get("cur_times")) is int else 0)
        if task == "Recruit" and what in ("RecruitResult", "RecruitTagsSelected"):
            return _key(what, details.get("slot") if type(details.get("slot")) is int else 0)
    return None


class Tracker:
    """One read-only observer per GUI. source_key is opaque and only for deduplication."""
    def __init__(self, stall_after=600, clock=time.monotonic):
        self.stall_after, self.clock = stall_after, clock
        self.target = None

    def _reset(self, target, now):
        self.target, self.tail = target, _Tail()
        self.task, self.chain, self.signal = "Unknown", None, None
        self.last, self.anchor, self.stall = now, None, None
        self.rows, self.busy, self.receipt, self.run_state = {}, False, None, None
        self.sent = deque(maxlen=256)
        self.changes = deque(maxlen=256)
        self.failures = {}
        self.terminal = False
        self.cycle = 0

    def _event(self, events, kind, task, source, **extra):
        key = _key(self.target, kind, source)
        if key not in self.sent:
            events.append(dict(kind=kind, task=task, source_key=key, **extra))
            self.sent.append(key)

    def _advance(self, now, task, anchor, events):
        if self.stall is not None:
            self._event(events, "progress_resumed", self.task, self.stall, idle_seconds=int(now-self.last))
        self.last, self.anchor, self.stall, self.task, self.terminal = now, _key(anchor), None, task, False

    def _failure(self, events, now, task, origin, key, receipt=None):
        # A row or receipt can arrive a poll before or after the core callback.
        # Distinct core task IDs are distinct failures even within the same poll.
        prev = self.failures.get(task)
        if not prev or origin == "core" or prev[1] != "core" or now-prev[0] > 30:
            self.failures[task] = (now, origin)
        if not prev or prev[1] == origin or now-prev[0] > 30:
            self._event(events, "task_failed", task, key, **({"receipt_id": receipt} if receipt else {}))
        self.stall, self.terminal = None, True

    def observe(self, snapshot):
        """Return only whitelisted events. The first observation never replays old logs or failures."""
        if not isinstance(snapshot, dict) or type(snapshot.get("pid")) is not int or type(snapshot.get("idle")) is not bool:
            return []
        target = (snapshot.get("platform"), snapshot["pid"])
        if target[0] not in ("windows", "macos"):
            return []
        now = self.clock()
        first = target != self.target
        if first:
            self._reset(target, now)
        events, failures, advanced = [], set(), set()
        rows = {}
        for index, row in enumerate(snapshot.get("tasks") or []):
            if isinstance(row, dict):
                name = _task(row.get("type"))
                status = row.get("status")
                rows[index, name] = _ROWS.get(status.lower()) if isinstance(status, str) else None
        run = snapshot.get("run") or {}
        run = run if isinstance(run, dict) else {}
        rid = run.get("id")
        rid = rid if isinstance(rid, str) and re.fullmatch("[0-9a-f]{32}", rid) else None
        state = run.get("state")
        fresh_failure = bool(not first and rid and state == "failed" and (rid, state) != (self.receipt, self.run_state))
        running = next((name for (_, name), status in rows.items() if status == "running"), "Unknown")
        busy = not snapshot["idle"]
        new_receipt = bool(rid and state=="running" and rid != self.receipt)
        if busy and (not self.busy or new_receipt):
            self.cycle += 1
            self.chain, self.signal = None, None
            active_tasks = run.get("tasks")
            if running=="Unknown" and state=="running" and isinstance(active_tasks, list) and len(active_tasks)==1:
                running = _task(active_tasks[0])
            # The GUI can run the same row again without an agent receipt or a
            # readable core log. Do not reuse the previous run's stall key.
            episode = ("receipt", rid) if rid and state=="running" else ("manual", self.cycle)
            self.last, self.task, self.stall, self.anchor = now, running, None, ("gui", episode, running)
            self.terminal = False
        for ident, offset, line in self.tail.read(_logpath(snapshot)):
            if b"Assistant::append_callback" not in line:
                continue
            match = _CALLBACK.match(line)
            if not match:
                continue
            try:
                data = json.loads(match[2])
            except (ValueError, UnicodeError, RecursionError):
                continue
            if not isinstance(data, dict):
                continue
            kind, task = match[1].decode(), _task(data.get("taskchain"))
            taskid = data.get("taskid")
            chain = (task, taskid) if type(taskid) is int and 0 < taskid <= 2147483647 else (task, None)
            evidence = ("log", ident, offset, chain)
            if kind.startswith("TaskChain") and chain[1] is not None:
                if (kind, chain) in self.changes:
                    continue
                self.changes.append((kind, chain))
            if kind == "TaskChainError":
                self._failure(events, now, task, "core", ("chain", chain) if chain[1] else evidence)
                failures.add(task)
                self.chain, self.signal = None, None
            elif kind == "TaskChainStopped":
                self.chain, self.signal, self.stall, self.terminal = None, None, None, True
            elif kind == "TaskChainStart":
                if chain != self.chain:
                    self._advance(now, task, evidence, events)
                    advanced.add(task)
                    self.chain, self.signal = chain, None
            elif kind == "TaskChainCompleted":
                self._advance(now, task, evidence, events)
                advanced.add(task)
                self.chain, self.signal = None, None
            else:
                sig = _milestone(kind, task, data)
                if sig is not None and (chain, sig) != self.signal:
                    self._advance(now, task, evidence, events)
                    advanced.add(task)
                    self.chain, self.signal = chain, (chain, sig)

        errored = [row[1] for row, status in rows.items()
                   if status == "failed" and self.rows.get(row) != status and not first]
        # Agent receipts can report verification failures even with no TaskChainError.
        if fresh_failure:
            kinds = [_task(k) for k in (run.get("tasks") or []) if isinstance(k, str)]
            evidence = [_task(e.split(":", 1)[0]) for e in (run.get("evidence") or [])
                        if isinstance(e, str) and e.endswith((":Error", ":failure"))]
            previous = self.task if rid==self.receipt and self.run_state=="running" else "Unknown"
            task = next(iter(evidence or (kinds if len(kinds)==1 else []) or errored or [previous]))
            if not failures:
                self._failure(events, now, task, "receipt", ("receipt", rid), rid)
                failures.add(task)
            elif task in failures and task != "Unknown" and (evidence or len(kinds)==1):
                matches = [e for e in events if e["kind"]=="task_failed" and e["task"]==task]
                if len(matches)==1:
                    matches[0]["receipt_id"] = rid
        for task in errored:
            if task not in failures:
                self._failure(events, now, task, "row", ("row-error", task, self.anchor))
                failures.add(task)
        for row, status in sorted(rows.items(), key=lambda item: item[1]=="running"):
            if not first and (busy or self.busy) and status in ("running", "done") and self.rows.get(row) != status:
                if not failures and row[1] not in advanced and (not self.chain or self.chain[0]!=row[1]):
                    self._advance(now, row[1], ("row", row, status, self.anchor), events)
        if not busy:
            self.chain, self.signal, self.stall = None, None, None
        elif self.stall is None and not self.terminal and now-self.last >= self.stall_after:
            self.stall = self.anchor or ("gui", running)
            self._event(events, "stalled", self.task, self.stall, idle_seconds=int(now-self.last))
        self.busy, self.rows, self.receipt, self.run_state = busy, rows, rid, state
        return events
