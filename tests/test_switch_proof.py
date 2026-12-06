"""Replay v6.23.3 callback shapes without connecting to any real GUI."""
import json
from pathlib import Path
import sys
import tempfile
import unittest

sys.path.insert(0, str(Path(__file__).resolve().parents[1] / "maa-arknights-assistant/scripts"))
from maa_switch import SwitchProof


class SwitchProofTest(unittest.TestCase):
    target = "123****1001"
    other = "123****1002"

    def setUp(self):
        directory = tempfile.TemporaryDirectory()
        self.addCleanup(directory.cleanup)
        self.gui = dict(platform="windows", client="Official", pid=1234, maa_dir=directory.name)
        self.log = Path(directory.name)/"debug"/"asst.log"
        self.log.parent.mkdir()

    def lines(self, *, pid=1234, account=target, row=None, listed=False, home=True, end=7):
        prefix = f"[2026-01-02 12:00:00.123][INF][Px{pid}][Tx42] "
        def event(name, taskid=0, **fields):
            data = dict(taskchain="StartUp", taskid=taskid, **fields)
            return prefix+"Assistant::append_callback | "+name+" "+json.dumps(data)+"\n"
        def node(name):
            return event("SubTaskCompleted", subtask="ProcessTask", details={"task":name})
        yield prefix+"asst::Assistant::append_task StartUp "+json.dumps(dict(client_type="Official",account_name=account))+"\n"
        yield event("TaskChainStart",7)
        yield event("SubTaskStart",subtask="AccountSwitchTask")
        if listed:
            yield node("AccountManagerListAccount")
        yield node("AccountManagerLoginButton")
        if row is not None:
            yield event("SubTaskExtraInfo",subtask="AccountSwitchTask",what="AccountSwitch",details={"account_name":row})
        yield event("SubTaskCompleted",subtask="AccountSwitchTask")
        if home:
            yield node("StartUp")
        yield event("TaskChainCompleted",end)

    def append(self, lines):
        with self.log.open("a", encoding="utf-8") as f:
            f.writelines(lines)

    def test_old_and_foreign_lines_never_prove_a_new_switch(self):
        self.append(self.lines())
        proof = SwitchProof(self.gui,self.target)
        self.append(self.lines(pid=12345))
        self.assertIsNone(proof.read())
        lines = list(self.lines())
        self.append(lines[:-1])
        self.assertIsNone(proof.read())
        self.append(lines[-1:])
        self.assertEqual(proof.read(),"current_ocr")

    def test_selected_row_across_log_rotation(self):
        self.log.touch()
        proof = SwitchProof(self.gui,self.target)
        lines = list(self.lines(listed=True,row=self.target+" 最近"))
        self.append(lines[:4])
        self.log.rename(self.log.with_name("asst.bak.log"))
        self.append(lines[4:])
        self.assertEqual(proof.read(),"selected_row")

    def test_incomplete_contradictory_or_mixed_evidence_fails_closed(self):
        for options in (dict(account=self.other),dict(listed=True),dict(row=self.other),dict(home=False),
                        dict(end=8),dict(row=self.target+" "+self.other),dict(row="1"+self.target)):
            with self.subTest(options=options):
                proof = SwitchProof(self.gui,self.target)
                self.append(self.lines(**options))
                with self.assertRaises(ValueError) as error:
                    proof.read()
                self.assertNotIn(self.target,str(error.exception))
                self.assertNotIn(self.other,str(error.exception))

    def test_disabled_switch_or_params_only_is_insufficient(self):
        lines = list(self.lines())
        proof = SwitchProof(self.gui,self.target)
        self.append(lines[:2]+lines[-2:])
        with self.assertRaises(ValueError):
            proof.read()
