import json
import sys
import tempfile
import unittest
from pathlib import Path
from unittest.mock import patch

sys.path.insert(0, str(Path(__file__).resolve().parents[1] / "maa-arknights-assistant/scripts"))
from maa_progress import Tracker


class ProgressTests(unittest.TestCase):
    def setUp(self):
        temp = tempfile.TemporaryDirectory()
        self.addCleanup(temp.cleanup)
        self.root = Path(temp.name)
        self.log = self.root / "debug/asst.log"
        self.log.parent.mkdir()
        self.log.touch()
        self.now = 0
        self.tracker = self.new()
        self.s = dict(platform="windows", pid=152, maa_dir=temp.name, idle=True, tasks=[], run={})

    def new(self):
        return Tracker(stall_after=60, clock=lambda: self.now)

    def observe(self):
        return self.tracker.observe(self.s)

    def append(self, kind, task="Roguelike", id=21, **fields):
        obj = dict(taskchain=task, taskid=id, uuid="secret-device", **fields)
        with self.log.open("ab") as f:
            f.write(b"[2026-01-01 00:00:00.000][INF][Px123][Tx234] Assistant::append_callback | "+
                    kind.encode()+b" "+json.dumps(obj).encode()+b"\r\n")

    def node(self, name, count):
        self.append("SubTaskCompleted", subtask="ProcessTask",
                    details=dict(task="Mizuki@Roguelike@"+name, exec_times=count))

    def busy(self, name="Roguelike"):
        self.s.update(idle=False, tasks=[dict(type=name, status="InProgress")])

    def kinds(self, events):
        return [e["kind"] for e in events]

    def test_short_manual_failure_between_idle_polls_and_opaque_keys(self):
        self.append("TaskChainError", id=1)  # historical
        self.assertEqual(self.observe(), [])
        other = self.new()
        other.observe(self.s)
        self.append("TaskChainStart", task="private-account", id=9)
        self.append("TaskChainError", task="private-account", id=9, details={"token": "secret-credential"})
        self.append("TaskChainError", task="private-account", id=9)
        events = self.observe()
        self.assertEqual(events, other.observe(self.s))
        self.assertEqual(self.kinds(events), ["task_failed"])
        self.assertEqual(events[0]["task"], "Unknown")
        self.assertEqual(set(events[0]), {"kind", "task", "source_key"})
        self.assertRegex(events[0]["source_key"], r"^[0-9a-f]{64}$")
        self.assertEqual(self.observe(), [])

    def test_repeated_roguelike_recognition_and_heartbeats_do_not_postpone_stall(self):
        self.busy()
        self.observe()
        self.append("TaskChainStart")
        self.node("NextLevel", 1)
        self.append("SubTaskExtraInfo", what="StageInfo", details={"name": "private stage", "size": 27})
        self.now = 2
        self.observe()
        for self.now in (25, 45, 65):
            self.append("SubTaskExtraInfo", what="StageInfo", details={"name": "private stage", "size": self.now})
            self.node("WaitForStartButtonClicked", self.now)
            self.append("SubTaskError", subtask="ReportToPenguinStats")
            self.s["logs"] = ["arbitrary clickable noisy text " + str(self.now)]
            events = self.observe()
        self.assertEqual(self.kinds(events), ["stalled"])
        self.assertEqual((events[0]["task"], events[0]["idle_seconds"]), ("Roguelike", 63))
        self.now += 60
        self.assertEqual(self.observe(), [])
        self.append("SubTaskExtraInfo", what="RoguelikeCombatEnd")
        resumed = self.observe()
        self.assertEqual(self.kinds(resumed), ["progress_resumed"])
        self.assertEqual(resumed[0]["idle_seconds"], 123)
        self.assertNotIn("private", json.dumps(events+resumed))

    def test_roguelike_node_transitions_reset_timer_but_repeat_counters_do_not(self):
        self.busy()
        self.observe()
        self.node("StageCombatOpsEnter", 1)
        self.now = 5
        self.observe()
        self.node("NextLevel", 1)
        self.now = 50
        self.assertEqual(self.observe(), [])
        self.node("NextLevel", 2)
        self.now = 109
        self.assertEqual(self.observe(), [])
        self.node("NextLevel", 3)
        self.now = 110
        self.assertEqual(self.kinds(self.observe()), ["stalled"])
        self.node("StageEncounterEnter", 1)
        self.assertEqual(self.kinds(self.observe()), ["progress_resumed"])

    def test_agent_error_merges_with_core_and_row_then_old_receipt_is_ignored(self):
        self.busy("Fight")
        rid = "a"*32
        self.s["run"] = dict(state="running", id=rid)
        self.observe()
        self.append("TaskChainError", task="Fight")
        self.s.update(idle=True, run=dict(id=rid, state="failed", evidence=["Fight:Error"]),
                      tasks=[dict(type="Fight",status="Error")])
        events = self.observe()
        self.assertEqual(self.kinds(events), ["task_failed"])
        self.assertEqual(events[0].get("receipt_id"), rid)
        self.assertEqual(self.observe(), [])
        self.append("TaskChainError", id=22, task="Roguelike")
        next_events = self.observe()
        self.assertEqual(self.kinds(next_events), ["task_failed"])
        self.assertNotIn("receipt_id", next_events[0])

    def test_row_first_then_core_error_once_but_separate_chains_still_report(self):
        self.busy("Fight")
        self.observe()
        self.s["tasks"][0]["status"] = "Error"
        self.assertEqual(self.kinds(self.observe()), ["task_failed"])
        self.append("TaskChainError", task="Fight", id=1)
        self.assertEqual(self.observe(), [])
        self.append("TaskChainError", task="Fight", id=2)
        self.assertEqual(self.kinds(self.observe()), ["task_failed"])

    def test_macos_log_location_and_native_row_fallback(self):
        self.s.update(platform="macos", idle=False, tasks=[dict(type="Fight", status="running")])
        self.log = self.root / "Library/Containers/com.hguandl.MeoAsstMac/Data/Library/Application Support/debug/asst.log"
        self.log.parent.mkdir(parents=True)
        with patch.object(Path, "home", return_value=self.root):
            self.observe()
            self.now = 61
            self.assertEqual(self.kinds(self.observe()), ["stalled"])
            self.s["tasks"][0]["status"] = "success"
            self.s["idle"] = True
            self.assertEqual(self.kinds(self.observe()), ["progress_resumed"])
            self.append("TaskChainError", task="Fight", id=10)
            self.assertEqual(self.kinds(self.observe()), ["task_failed"])

    def test_partial_line_and_rotation_drain_old_file_then_follow_new_one(self):
        self.observe()
        self.append("TaskChainError", task="Fight", id=5)
        self.log.rename(self.log.with_name("asst.bak.log"))
        self.append("TaskChainError", task="Mall", id=6)
        self.assertEqual([e["task"] for e in self.observe()], ["Fight", "Mall"])
        raw = b'Assistant::append_callback | TaskChainError {"taskchain":"Recruit","taskid":7}'
        with self.log.open("ab") as f:
            f.write(raw[:29])
        self.assertEqual(self.observe(), [])
        with self.log.open("ab") as f:
            f.write(raw[29:]+b"\n")
        self.assertEqual([e["task"] for e in self.observe()], ["Recruit"])

    def test_truncation_regrowth_restart_and_historical_errors(self):
        self.append("TaskChainError", id=9)
        self.s["tasks"] = [dict(type="Mall", status="Error")]
        self.s["run"] = dict(id="b"*32, state="failed")
        self.observe()
        self.log.write_bytes(b"[INF] Ordinary unrelated status\n"*15)
        self.append("TaskChainError", id=10)
        self.assertEqual(self.kinds(self.observe()), ["task_failed"])
        self.append("TaskChainError", id=11)
        self.s["pid"] += 1
        self.assertEqual(self.observe(), [])
        self.append("TaskChainError", id=12)
        self.assertEqual(self.kinds(self.observe()), ["task_failed"])

    def test_bad_log_data_user_stop_and_long_idle_do_not_report(self):
        self.busy()
        self.observe()
        self.log.write_bytes(b'[INF] OCR says Assistant::append_callback | TaskChainError {}\n'
                             b'Assistant::append_callback | TaskChainError {invalid}\n')
        self.append("TaskChainStopped")
        self.s["idle"] = True
        self.now += 300
        self.assertEqual(self.observe(), [])
        self.now += 300
        self.assertEqual(self.observe(), [])

    def test_temporarily_inaccessible_log_baselines_only_after_success(self):
        self.append("TaskChainError", id=1)
        with patch.object(Path, "open", side_effect=PermissionError):
            self.assertEqual(self.observe(), [])
        self.append("TaskChainError", id=2)
        self.assertEqual(self.observe(), [])  # both before the first successful read
        self.append("TaskChainError", id=3)
        self.assertEqual(self.kinds(self.observe()), ["task_failed"])

    def test_absent_log_created_after_attachment_contains_only_new_data(self):
        self.log.unlink()
        self.assertEqual(self.observe(), [])
        self.append("TaskChainError")
        self.assertEqual(self.kinds(self.observe()), ["task_failed"])

    def test_identical_row_can_stall_again_in_later_manual_runs_without_a_log(self):
        self.s.pop("maa_dir")
        self.observe()
        episodes = []
        for _ in range(2):
            self.busy("Fight")
            self.assertEqual(self.observe(), [])
            self.now += 65
            stalled = self.observe()
            self.assertEqual(self.kinds(stalled), ["stalled"])
            self.assertEqual(self.observe(), [])
            self.s["tasks"][0]["status"] = "Completed"
            self.s["idle"] = True
            resumed = self.observe()
            self.assertEqual(self.kinds(resumed), ["progress_resumed"])
            episodes.extend(x["source_key"] for x in stalled+resumed)
        self.assertEqual(len(set(episodes)), 4)

    def test_agent_receipts_are_scoped_to_their_own_run(self):
        self.busy("Fight")
        self.s["run"] = dict(id="a"*32, state="running")
        self.observe()
        self.now = 60
        old = self.observe()[0]
        self.s.update(idle=True, run=dict(id="a"*32,state="completed"))
        self.s["tasks"][0]["status"]="Completed"
        self.assertEqual(self.kinds(self.observe()), ["progress_resumed"])
        self.busy("Fight")
        self.s["run"]=dict(id="b"*32,state="running")
        self.observe()
        self.now += 60
        current = self.observe()[0]
        self.assertNotEqual(old["source_key"],current["source_key"])
        self.assertEqual((old["task"], current["task"]), ("Fight","Fight"))

    def test_unseen_idle_between_agent_runs_starts_a_new_timer(self):
        self.s.update(idle=False, tasks=[], run=dict(id="a"*32,state="running",tasks=["Fight"]))
        self.observe()
        self.now=65
        first=self.observe()[0]
        self.s["run"]=dict(id="b"*32,state="running",tasks=["Roguelike"])
        self.now=70
        self.assertEqual(self.observe(), [])
        self.now=130
        second=self.observe()[0]
        self.assertEqual((first["task"],second["task"],second["idle_seconds"]), ("Fight","Roguelike",60))
        self.assertNotEqual(first["source_key"],second["source_key"])
